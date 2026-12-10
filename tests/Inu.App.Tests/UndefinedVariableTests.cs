using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M28 (PLAN §4.6, decision 128): a collection tab marks each <c>{{reference}}</c> nothing sets
/// where it's written (the URL, the header rows, the read-only ones above them, the parameters, a
/// form's values, and the body editors) with the chosen environment and INU's global variables,
/// and the marks follow the edits, the environment, and the Variables panel.
/// </summary>
public sealed class UndefinedVariableTests(ServerFixture fixture)
{
    private async Task<string> WriteCollectionAsync()
    {
        var directory = NewDirectory();
        async Task Write(string path, string text)
        {
            var full = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        await Write("opencollection.yml", """
            opencollection: 1.0.0

            info:
              name: Shop

            request:
              headers:
                - name: X-Team
                  value: "{{team}}"
              variables:
                - name: region
                  value: eu
            """);
        await Write("environments/local.yml", $"name: local\nvariables:\n  - name: baseUrl\n    value: \"{fixture.Server.Url("/echo")}\"\n  - secret: true\n    name: token\n");
        await Write("users/get.yml", """
            info:
              name: Get user
              type: http
              seq: 1

            http:
              method: POST
              url: "{{baseUrl}}/users/:id/{{region}}?team={{team}}"
              params:
                - name: team
                  value: "{{team}}"
                  type: query
                - name: id
                  value: "{{userId}}"
                  type: path
              headers:
                - name: Authorization
                  value: "Bearer {{token}}"
                - name: "X-{{headerName}}"
                  value: "{{apiKey}}"
                - name: X-Off
                  value: "{{off}}"
                  disabled: true
              body:
                type: json
                data: |-
                  {
                    "user": "{{bodyVar}}",
                    "region": "{{region}}"
                  }
            """);
        await Write("users/login.yml", """
            info:
              name: Log in
              type: http
              seq: 2

            http:
              method: POST
              url: "http://h.test/login"
              body:
                type: form-urlencoded
                data:
                  - name: "{{fieldName}}"
                    value: "{{password}}"
                  - name: remember
                    value: "{{remember}}"
                    disabled: true
            """);
        await Write("users/me.yml", """
            info:
              name: Me
              type: graphql
              seq: 3

            graphql:
              method: POST
              url: "http://h.test/graphql"
              body:
                query: |-
                  query Me {
                    me(region: "{{region}}", team: "{{team}}") { id }
                  }
                variables: |-
                  { "first": {{first}} }
            """);
        return directory;
    }

    private static async Task<(MainWindowViewModel Vm, MainWindow Window, RequestTabViewModel Tab)> OpenAsync(string collection, string name)
    {
        var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        await vm.StartAsync();
        await vm.Collections.OpenAsync(collection);
        vm.Collections.Toggle(vm.Collections.Rows.Single(r => r.Name == "users"));
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == name));
        var tab = vm.SelectedTab!;
        await WaitUntilAsync(() => tab.Environments.Count > 1, because: "the collection's environments to be listed");
        Settle(window);
        return (vm, window, tab);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static TextBox Shown(Window window, string name) =>
        window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == name && t.IsEffectivelyVisible);

    /// <summary>Each marked text box on screen whose text is <paramref name="text"/>: what it marks, as written.</summary>
    private static string[] MarksIn(Window window, string text) =>
        [.. window.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible && t.Text == text)
            .SelectMany(t => ReferenceMarks.MarksOf(t).Select(m => t.Text!.Substring(m.Start, m.Length)))];

    private static string[] Marked(TextBox box) => [.. ReferenceMarks.MarksOf(box).Select(m => box.Text!.Substring(m.Start, m.Length))];

    /// <summary>What the editor draws with the mark's tint, as written, line by line: read from AvaloniaEdit's own visual lines.</summary>
    private static string[] MarkedInEditor(TextEditor editor)
    {
        var view = editor.TextArea.TextView;
        view.EnsureVisualLines();
        var tint = Brush(editor, "InuUndefinedVariableBackground");
        var marked = new List<string>();
        foreach (var line in view.VisualLines)
        {
            var start = line.FirstDocumentLine.Offset;
            foreach (var element in line.Elements.Where(e => ReferenceEquals(e.BackgroundBrush, tint)))
            {
                var text = editor.Document.GetText(start + element.RelativeTextOffset, element.DocumentLength);
                // Another colouring may split one mark into neighbouring parts.
                if (marked.Count > 0 && !marked[^1].EndsWith("}}", StringComparison.Ordinal))
                {
                    marked[^1] += text;
                }
                else
                {
                    marked.Add(text);
                }
            }
        }

        return [.. marked];
    }

    private static IBrush Brush(StyledElement control, string key)
    {
        Assert.True(control.TryFindResource(key, control.ActualThemeVariant, out var value) && value is IBrush);
        return (IBrush)value!;
    }

    /// <summary>How many of <paramref name="control"/>'s pixels, as drawn, are the mark's tint.</summary>
    private static int TintedPixels(Window window, Control control)
    {
        var tint = ((ISolidColorBrush)Brush(control, "InuUndefinedVariableBackground")).Color;
        using var frame = window.CaptureRenderedFrame()!;
        var at = control.TranslatePoint(default, window)!.Value;
        using var buffer = frame.Lock();
        var count = 0;
        for (var y = (int)at.Y; y < (int)(at.Y + control.Bounds.Height); y++)
        {
            for (var x = (int)at.X; x < (int)(at.X + control.Bounds.Width); x++)
            {
                var value = Marshal.ReadInt32(buffer.Address, (y * buffer.RowBytes) + (x * 4));
                byte Byte(int shift) => (byte)((value >> shift) & 0xFF);
                var pixel = buffer.Format == PixelFormat.Rgba8888
                    ? Color.FromRgb(Byte(0), Byte(8), Byte(16))
                    : Color.FromRgb(Byte(16), Byte(8), Byte(0));
                if (pixel == Color.FromRgb(tint.R, tint.G, tint.B))
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static async Task SetGlobalAsync(MainWindowViewModel vm, RequestTabViewModel tab, string name, string value)
    {
        tab.OpenVariablesCommand.Execute(null);
        var panel = vm.Variables!;
        await panel.Loading;
        panel.AddGlobalCommand.Execute(null);
        panel.Globals[^1].Name = name;
        panel.Globals[^1].Value = value;
        panel.SaveCommand.Execute(null);
        await vm.Settings.Saving;
    }

    [AvaloniaFact]
    public async Task The_URL_header_rows_parameters_and_body_mark_exactly_the_references_the_tab_s_notes_name()
    {
        var (vm, window, tab) = await OpenAsync(await WriteCollectionAsync(), "Get user");
        await using var _ = vm;

        Assert.Equal(["{{baseUrl}}", "{{team}}"], Marked(Shown(window, "UrlBox")));
        Assert.Equal(["{{token}}"], MarksIn(window, "Bearer {{token}}"));
        Assert.Equal(["{{headerName}}"], MarksIn(window, "X-{{headerName}}"));
        Assert.Equal(["{{apiKey}}"], MarksIn(window, "{{apiKey}}"));
        // A row that isn't sent isn't filled in, and the notes don't name it.
        Assert.Empty(MarksIn(window, "{{off}}"));
        // The collection's header, read-only above the request's own.
        window.Named<Expander>("InheritedExpander").IsExpanded = true;
        Settle(window);
        var inherited = window.GetVisualDescendants().OfType<MarkedTextBlock>().Single(t => t.Text == "{{team}}");
        Assert.Equal([(0, 8)], inherited.Marks.Select(m => (m.Start, m.Length)));
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "undefined-variables-headers");
        }

        window.Named<TabItem>("ParamsTab").IsSelected = true;
        Settle(window);
        Assert.Equal(["{{userId}}"], MarksIn(window, "{{userId}}"));
        Assert.Equal(["{{team}}"], MarksIn(window, "{{team}}"));
        Assert.Empty(MarksIn(window, "team"));
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "undefined-variables-params");
        }

        window.Named<TabItem>("BodyTab").IsSelected = true;
        Settle(window);
        var body = window.Named<TextEditor>("BodyEditor");
        Assert.Equal(["{{bodyVar}}"], MarkedInEditor(body));
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "undefined-variables-body");
        }

        // Every name marked, and nothing else, is one the tab's notes say isn't set.
        string[] all = ["baseUrl", "team", "token", "headerName", "apiKey", "userId", "bodyVar"];
        Assert.Equal(all.Order(StringComparer.Ordinal), tab.OpenedFrom!.UndefinedVariables.Order(StringComparer.Ordinal));
        Assert.All(all, name => Assert.Contains("{{" + name + "}}", tab.Notes, StringComparison.Ordinal));
        Assert.True(TintedPixels(window, body) > 0, "the body's mark isn't drawn");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_marks_follow_the_edits_the_chosen_environment_and_INU_s_global_variables()
    {
        var (vm, window, tab) = await OpenAsync(await WriteCollectionAsync(), "Get user");
        await using var _ = vm;
        var url = Shown(window, "UrlBox");
        Assert.True(TintedPixels(window, url) > 0, "the URL's marks aren't drawn");

        // Typed: marked as it's written, with no wait for anything off the UI thread.
        tab.Url += "&🐕ünï={{fresh}}";
        Assert.Equal(["{{baseUrl}}", "{{team}}", "{{fresh}}"], Marked(url));
        tab.Headers.Single(h => h.Name == "X-Off").IsEnabled = true;
        Settle(window);
        Assert.Equal(["{{off}}"], MarksIn(window, "{{off}}"));

        // The environment sets baseUrl, and has token as a secret with no value: the note says it's
        // sent empty, so it isn't marked as unset.
        tab.SelectedEnvironment = tab.Environments.Single(e => e.Name == "local");
        await WaitUntilAsync(() => Marked(url).Length == 2, because: "the marks to follow the environment");
        Assert.Equal(["{{team}}", "{{fresh}}"], Marked(url));
        Assert.Empty(MarksIn(window, "Bearer {{token}}"));
        Assert.Contains("{{token}} is a secret of the environment 'local'", tab.Notes, StringComparison.Ordinal);

        // A global variable, typed in the Variables panel, sets team everywhere it's written.
        await SetGlobalAsync(vm, tab, "team", "platform");
        await WaitUntilAsync(() => Marked(url).Length == 1, because: "the marks to follow the global variables");
        Assert.Equal(["{{fresh}}"], Marked(url));
        window.Named<Expander>("InheritedExpander").IsExpanded = true;
        Settle(window);
        Assert.Empty(window.GetVisualDescendants().OfType<MarkedTextBlock>().Single(t => t.Text == "{{team}}").Marks);

        // Taken back out: nothing is left marked, and nothing is drawn.
        tab.Url = tab.Url.Replace("&🐕ünï={{fresh}}", "", StringComparison.Ordinal);
        Settle(window);
        Assert.Empty(Marked(url));
        Assert.Equal(0, TintedPixels(window, url));

        window.Close();
    }

    [AvaloniaFact]
    public async Task A_form_s_values_are_marked_and_its_names_aren_t_because_Bruno_fills_in_only_its_values()
    {
        var (vm, window, _) = await OpenAsync(await WriteCollectionAsync(), "Log in");
        await using var _ = vm;
        window.Named<TabItem>("BodyTab").IsSelected = true;
        Settle(window);

        Assert.Equal(["{{password}}"], MarksIn(window, "{{password}}"));
        Assert.Empty(MarksIn(window, "{{fieldName}}"));
        Assert.Empty(MarksIn(window, "{{remember}}"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_GraphQL_query_and_its_variables_are_marked_in_their_editors()
    {
        var (vm, window, _) = await OpenAsync(await WriteCollectionAsync(), "Me");
        await using var _ = vm;
        window.Named<TabItem>("BodyTab").IsSelected = true;
        Settle(window);

        Assert.Equal(["{{team}}"], MarkedInEditor(window.Named<TextEditor>("GraphQLQueryEditor")));
        Assert.Equal(["{{first}}"], MarkedInEditor(window.Named<TextEditor>("GraphQLVariablesEditor")));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_history_tab_marks_nothing_because_inu_send_and_its_tabs_take_values_as_written()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        await vm.StartAsync();
        vm.NewTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Url = "http://h.test/{{anything}}";
        tab.Headers[0].Value = "{{anything}}";
        tab.Body.Text = "{\"a\": \"{{anything}}\"}";
        Settle(window);

        Assert.Same(UndefinedReferences.None, tab.VariableMarks);
        Assert.Empty(Marked(Shown(window, "UrlBox")));
        Assert.Empty(MarksIn(window, "{{anything}}"));
        window.Named<TabItem>("BodyTab").IsSelected = true;
        Settle(window);
        Assert.Empty(MarkedInEditor(window.Named<TextEditor>("BodyEditor")));
        Assert.Equal(0, TintedPixels(window, Shown(window, "UrlBox")));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_marks_are_drawn_in_the_palette_s_colours_for_the_theme_shown()
    {
        var (vm, window, _) = await OpenAsync(await WriteCollectionAsync(), "Get user");
        await using var _ = vm;
        var url = Shown(window, "UrlBox");
        var light = TintedPixels(window, url);

        window.RequestedThemeVariant = ThemeVariant.Dark;
        Settle(window);
        var dark = TintedPixels(window, url);

        Assert.True(light > 0 && dark > 0, $"{light} tinted pixels in light, {dark} in dark");
        Assert.NotEqual(Brush(url, "InuUndefinedVariableBackground"), Application.Current!.TryGetResource("InuUndefinedVariableBackground", ThemeVariant.Light, out var lightTint) ? lightTint : null);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "undefined-variables-dark");
        }

        window.Close();
    }
}
