using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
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
using Inu.Core.Settings;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// Decision 119: light and dark, following the system by default or always one of them, chosen in
/// Settings and kept with the other settings; every colour INU sets comes from the palette, follows
/// a change at once, and reads at WCAG AA contrast on the surfaces it is drawn on.
/// </summary>
public sealed class ThemeTests(ServerFixture fixture)
{
    private static readonly string[] StatusNames = ["Success", "Redirect", "ClientError", "Failure"];

    /// <summary>Where the palette's colours are drawn behind ordinary text, and Fluent's own.</summary>
    private static readonly string[] PlainTextSurfaces =
        ["InuWarningBackground", "InuErrorBackground", "TextControlSelectionHighlightColor", "TextAreaSelectionBrush", "InuRowSelected", "InuRowSelectedPointerOver", "InuUndefinedVariableBackground"];

    private static readonly string[] Methods = ["GET", "POST", "PUT", "PATCH", "DELETE", "OTHER"];

    public static TheoryData<ThemePreference> Themes() => [ThemePreference.System, ThemePreference.Light, ThemePreference.Dark];

    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public async Task Each_theme_choice_sets_the_windows_look_and_the_next_window_opens_in_it(ThemePreference theme)
    {
        var services = Services();
        await using (var first = new MainWindowViewModel(services))
        {
            var window = new MainWindow { DataContext = first };
            window.Show();
            await first.StartAsync();
            Assert.Equal(ThemePreference.System, first.Settings.Theme);
            Assert.Equal(ThemeVariant.Default, window.RequestedThemeVariant);

            first.Settings.Theme = theme;
            await first.Settings.Saving;

            Assert.Null(first.Settings.Error);
            Assert.Equal(ThemeVariantConverter.For(theme), window.RequestedThemeVariant);
            window.Close();
        }

        await using var second = new MainWindowViewModel(services);
        var next = new MainWindow { DataContext = second };
        next.Show();
        await second.StartAsync();

        Assert.Equal(theme, second.Settings.Theme);
        Assert.Equal(theme, (await services.Settings!.LoadAsync(Token)).Settings.Theme);
        // Following the system is following the application, which follows the OS.
        var expected = theme == ThemePreference.System ? Application.Current!.ActualThemeVariant : ThemeVariantConverter.For(theme);
        Assert.Equal(expected, next.ActualThemeVariant);
        next.Close();
    }

    [AvaloniaFact]
    public async Task A_theme_read_before_the_window_is_made_is_in_place_before_the_window_shows()
    {
        var services = Services();
        Assert.Null(await services.Settings!.SaveAsync(new AppSettings { Theme = ThemePreference.Dark }, Token));
        // What Program.Main does: the read starts before Avalonia, and has long finished by now.
        services = services.StartLoadingSettings();
        await services.SettingsLoading!;
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm };

        // What App does once the window is made, with nothing on the dispatcher run in between.
        var loading = vm.Settings.LoadAsync();

        Assert.True(loading.IsCompleted);
        Assert.Equal(ThemePreference.Dark, vm.Settings.Theme);
        Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
        Assert.Same(loading, vm.Settings.LoadAsync());
        window.Show();
        await vm.StartAsync();
        Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Choosing_a_theme_in_the_settings_flyout_applies_at_once_to_the_window_and_the_flyout()
    {
        var services = Services();
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await vm.StartAsync();
        var button = window.Named<Button>("SettingsButton");
        var flyout = (Flyout)button.Flyout!;
        flyout.ShowAt(button);
        var panel = (Panel)flyout.Content!;
        await WaitUntilAsync(() => panel.IsVisible && panel.IsArrangeValid, because: "the flyout to open");
        Assert.True(panel.Named<RadioButton>("ThemeSystem").IsChecked);

        panel.Named<RadioButton>("ThemeDark").IsChecked = true;
        await WaitUntilAsync(() => window.ActualThemeVariant == ThemeVariant.Dark, because: "the window to turn dark");
        await vm.Settings.Saving;

        Assert.Equal(ThemeVariant.Dark, panel.ActualThemeVariant);
        Assert.False(panel.Named<RadioButton>("ThemeSystem").IsChecked);
        Assert.Equal(ThemePreference.Dark, (await services.Settings!.LoadAsync(Token)).Settings.Theme);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "theme-settings-dark");
        }

        panel.Named<RadioButton>("ThemeLight").IsChecked = true;
        await WaitUntilAsync(() => window.ActualThemeVariant == ThemeVariant.Light, because: "the window to turn light");
        await vm.Settings.Saving;
        Assert.Equal(ThemeVariant.Light, panel.ActualThemeVariant);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "theme-settings-light");
        }

        panel.Named<RadioButton>("ThemeSystem").IsChecked = true;
        await vm.Settings.Saving;
        Assert.Equal(ThemeVariant.Default, window.RequestedThemeVariant);
        Assert.Equal(ThemePreference.System, (await services.Settings.LoadAsync(Token)).Settings.Theme);
        flyout.Hide();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Surfaces_methods_statuses_and_JSON_take_the_new_themes_colours_without_reopening_anything()
    {
        var json = """{"id":42,"name":"Ada Lovelace","admin":true,"manager":null,"score":98.5,"tags":["math","engines"]}""";
        fixture.Server.RouteBytes("/theme-json", Encoding.UTF8.GetBytes(json), ("Content-Type", "application/json"));
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        vm.Settings.Theme = ThemePreference.Light;
        await vm.Collections.OpenAsync(Path.Combine(CollectionTests.Fixtures, "orders-api"));
        var tab = vm.SelectedTab!;
        tab.Method = "DELETE";
        tab.Url = fixture.Server.Url("/theme-nowhere");
        await tab.SendAsync();
        tab.Method = "GET";
        tab.Url = fixture.Server.Url("/theme-json");
        await tab.SendAsync();
        tab.AllowInvalidCertificates = true;
        await WaitUntilAsync(() => vm.History.Items.Count == 2, because: "both sends in history");
        Dispatcher.UIThread.RunJobs();

        foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark, ThemeVariant.Light })
        {
            vm.Settings.Theme = variant == ThemeVariant.Dark ? ThemePreference.Dark : ThemePreference.Light;
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame()!;

            // The history rows: DELETE's 404 and GET's 200, each in its method's and status's colour.
            var methods = window.Named<ListBox>("HistoryList").GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("method")).ToList();
            Assert.Equal(Colour("InuMethodGet", variant), ForegroundOf(methods.Single(t => t.Text == "GET")));
            Assert.Equal(Colour("InuMethodDelete", variant), ForegroundOf(methods.Single(t => t.Text == "DELETE")));
            var statuses = window.Named<ListBox>("HistoryList").GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text is "200" or "404").ToList();
            Assert.Equal(Colour("InuStatusSuccess", variant), ForegroundOf(statuses.Single(t => t.Text == "200")));
            Assert.Equal(Colour("InuStatusClientError", variant), ForegroundOf(statuses.Single(t => t.Text == "404")));

            // The response's status pill, and the JSON in its body.
            var pill = window.Named<Border>("StatusPill");
            Assert.Equal(Colour("InuStatusSuccessBackground", variant), ((ISolidColorBrush)pill.Background!).Color);
            Assert.Equal(Colour("InuStatusSuccess", variant), ForegroundOf(window.Named<TextBlock>("StatusText")));
            var colorizer = window.Named<TextEditor>("ResponseBody").TextArea.TextView.LineTransformers.OfType<JsonColorizer>().Single();
            for (var token = JsonToken.PropertyName; token <= JsonToken.Null; token++)
            {
                Assert.Equal(Colour(JsonColorizer.Keys[(int)token], variant), ((ISolidColorBrush)colorizer.BrushFor(token)!).Color);
            }

            // The request line's method, a collection request's method, and the warning banner.
            Assert.Equal(Colour("InuMethodGet", variant), ForegroundOf(window.Named<MethodBox>("MethodBox").GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("methodChoice"))));
            window.Named<TabItem>("CollectionsTab").IsSelected = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Colour("InuMethodGet", variant), CollectionMethodColour(window, "GET "));
            window.Named<TabItem>("HistoryTab").IsSelected = true;
            Dispatcher.UIThread.RunJobs();
            var warning = window.Named<TextBlock>("InsecureWarning").FindAncestorOfType<Border>()!;
            Assert.Equal(Colour("InuWarningBackground", variant), ((ISolidColorBrush)warning.Background!).Color);

            // What is drawn: the window and the sidebar in the theme's own surfaces.
            Assert.Equal(Colour("InuWindowBackground", variant), Pixel(frame, 700, 12));
            Assert.Equal(Colour("InuSidebarBackground", variant), Pixel(frame, 150, 740));
            Frames.Keep(frame, $"theme-window-{(variant == ThemeVariant.Dark ? "dark" : "light")}");
        }

        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Every_colour_INU_draws_text_in_reads_at_AA_contrast_on_the_surfaces_it_is_drawn_on(string name)
    {
        var variant = name == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        string[] surfaces = ["InuWindowBackground", "InuSidebarBackground", "InuEditorBackground"];
        string[] texts =
        [
            "InuMethodGet", "InuMethodPost", "InuMethodPut", "InuMethodPatch", "InuMethodDelete", "InuMethodOther",
            "InuStatusSuccess", "InuStatusRedirect", "InuStatusClientError", "InuStatusFailure", "InuErrorText",
            .. JsonColorizer.Keys,
            .. GraphQLColorizer.Keys,
            .. GraphQLDocsRowView.Keys,
        ];
        var pairs = new List<(string Text, string Surface)>();
        pairs.AddRange(texts.SelectMany(text => surfaces.Select(surface => (text, surface))));
        // Each status on its own pill.
        pairs.AddRange(StatusNames.Select(kind => ($"InuStatus{kind}", $"InuStatus{kind}Background")));
        // Ordinary text on the banners, on selected text, and on a selected row; the Send button's text on the accent.
        pairs.AddRange(PlainTextSurfaces.Select(surface => ("SystemControlForegroundBaseHighBrush", surface)));
        pairs.Add(("AccentButtonForeground", "AccentButtonBackground"));
        // The docs pane's colours on its selected and hovered rows (M32), and ordinary text there.
        pairs.AddRange(GraphQLDocsRowView.Keys.Append("SystemControlForegroundBaseHighBrush").SelectMany(text => new[] { (text, "InuRowSelected"), (text, "InuRowPointerOver") }));
        // A marked reference keeps its text's colour (decision 128): in a JSON body, a string's; in a query, a string's.
        pairs.AddRange(JsonColorizer.Keys.Concat(GraphQLColorizer.Keys).Select(text => (text, "InuUndefinedVariableBackground")));

        var failures = pairs
            .Select(p => (p.Text, p.Surface, Ratio: Contrast(Colour(p.Text, variant), Colour(p.Surface, variant))))
            .Where(p => p.Ratio < 4.5)
            .Select(p => $"{p.Text} on {p.Surface}: {p.Ratio:0.00}")
            .ToList();

        Assert.True(failures.Count == 0, $"Under 4.5:1 in {name}: {string.Join("; ", failures)}");
    }

    [Theory]
    [InlineData("GET", "InuMethodGet")]
    [InlineData("get", "InuMethodGet")]
    [InlineData("POST", "InuMethodPost")]
    [InlineData("PUT", "InuMethodPut")]
    [InlineData("PATCH", "InuMethodPatch")]
    [InlineData("DELETE", "InuMethodDelete")]
    [InlineData("HEAD", "InuMethodOther")]
    [InlineData("OPTIONS", "InuMethodOther")]
    [InlineData("PROPFIND", "InuMethodOther")]
    [InlineData("graphql", "InuMethodOther")]
    public void A_method_takes_its_own_colour_and_any_other_method_one_shared_colour(string method, string key)
    {
        Assert.Equal(key, Tint.MethodKey(method));
    }

    [AvaloniaFact]
    public void Every_colour_the_views_ask_the_palette_for_is_in_both_themes()
    {
        var keys = new List<string>(JsonColorizer.Keys);
        keys.AddRange(GraphQLColorizer.Keys);
        keys.AddRange(ReferenceMarks.Keys);
        keys.AddRange(Enum.GetValues<StatusKind>().SelectMany(kind => new[] { Tint.StatusKey(kind), Tint.StatusKey(kind) + "Background" }));
        keys.AddRange(Methods.Select(Tint.MethodKey));

        foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            foreach (var key in keys)
            {
                Assert.True(Application.Current!.TryGetResource(key, variant, out var value) && value is ISolidColorBrush, $"{key} is missing from {variant}");
            }

            Assert.NotEqual(Colour("InuWindowBackground", ThemeVariant.Light), Colour("InuWindowBackground", ThemeVariant.Dark));
        }
    }

    private static Color Colour(string key, ThemeVariant variant)
    {
        Assert.True(Application.Current!.TryGetResource(key, variant, out var value), $"no {key} in {variant}");
        return value switch
        {
            ISolidColorBrush brush => brush.Color,
            Color color => color,
            _ => throw new Xunit.Sdk.XunitException($"{key} in {variant} is {value?.GetType().Name}, not a colour"),
        };
    }

    private static Color ForegroundOf(TextBlock text) => ((ISolidColorBrush)text.Foreground!).Color;

    private static Color CollectionMethodColour(MainWindow window, string prefix)
    {
        var run = window.Named<ListBox>("CollectionList").GetVisualDescendants().OfType<TextBlock>()
            .SelectMany(t => t.Inlines ?? []).OfType<Run>().First(r => r.Text == prefix);
        return ((ISolidColorBrush)run.Foreground!).Color;
    }

    /// <summary>A pixel of a captured frame, as drawn.</summary>
    private static Color Pixel(WriteableBitmap frame, int x, int y)
    {
        using var buffer = frame.Lock();
        var value = Marshal.ReadInt32(buffer.Address, (y * buffer.RowBytes) + (x * 4));
        byte Byte(int shift) => (byte)((value >> shift) & 0xFF);
        return buffer.Format == PixelFormat.Rgba8888
            ? Color.FromArgb(Byte(24), Byte(0), Byte(8), Byte(16))
            : Color.FromArgb(Byte(24), Byte(16), Byte(8), Byte(0));
    }

    /// <summary>WCAG 2's contrast ratio, with translucent text laid over its surface first.</summary>
    private static double Contrast(Color text, Color surface)
    {
        var alpha = text.A / 255.0;
        static double Blend(byte over, byte under, double a) => (over * a) + (under * (1 - a));
        var blended = Color.FromRgb(
            (byte)Math.Round(Blend(text.R, surface.R, alpha)),
            (byte)Math.Round(Blend(text.G, surface.G, alpha)),
            (byte)Math.Round(Blend(text.B, surface.B, alpha)));
        var (lighter, darker) = (Luminance(blended), Luminance(surface)) is var (a, b) && a > b ? (a, b) : (b, a);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
    }
}
