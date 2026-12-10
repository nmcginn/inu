using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using Inu.Core.Http;
using Inu.Core.Settings;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M26 (decision 127): a collection's environment chosen in the window for all of its tabs and kept
/// for the next start; INU's global variables and environments' secrets' values typed in the
/// Variables panel and kept in INU's database; and a collection tab sending exactly what
/// <c>inu run</c> sends for the same file and environment.
/// </summary>
public sealed class EnvironmentTests(ServerFixture fixture)
{
    /// <summary>
    /// A collection that reaches the test server only through its environments: 'local' has the
    /// server's address and a secret token, 'prod' a host that never resolves.
    /// </summary>
    private async Task<string> WriteCollectionAsync()
    {
        var directory = NewDirectory();
        async Task Write(string path, string text)
        {
            var full = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        await Write("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n\nrequest:\n  variables:\n    - name: region\n      value: from-collection\n");
        await Write("environments/local.yml", $"name: local\nvariables:\n  - name: baseUrl\n    value: \"{fixture.Server.Url("/echo")}\"\n  - secret: true\n    name: token\n  - secret: true\n    name: unused\n");
        await Write("environments/prod.yml", "name: prod\nvariables:\n  - name: baseUrl\n    value: https://shop.invalid\n");
        await Write(".env", "FROM_FILE=file\nBOTH=file\n");
        await Write("users/get.yml", "info:\n  name: Get user\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: \"{{baseUrl}}/users/{{region}}/{{team}}?env={{process.env.FROM_FILE}}-{{process.env.BOTH}}-{{process.env.FROM_SHELL}}\"\n  headers:\n    - name: Authorization\n      value: \"Bearer {{token}}\"\n    - name: X-Api-Key\n      value: \"{{apiKey}}\"\n");
        await Write("users/list.yml", "info:\n  name: List users\n  type: http\n  seq: 2\n\nhttp:\n  method: GET\n  url: \"{{baseUrl}}/users\"\n");
        return directory;
    }

    /// <summary>Services whose process environment has <c>FROM_SHELL</c> and <c>BOTH</c>, as a shell INU was started from would.</summary>
    private static AppServices ServicesWithShell(string? directory = null) => Services(directory) with
    {
        Environment = name => name switch
        {
            "FROM_SHELL" => "shell",
            "BOTH" => "shell",
            _ => null,
        },
    };

    private static async Task<RequestTabViewModel> OpenAsync(MainWindowViewModel vm, string name)
    {
        if (vm.Collections.Rows.FirstOrDefault(r => r.Name == "users") is { IsExpandable: true } users && !vm.Collections.Rows.Any(r => r.Name == name))
        {
            vm.Collections.Toggle(users);
        }

        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == name));
        var tab = vm.SelectedTab!;
        await WaitUntilAsync(() => tab.Environments.Count > 1, because: "the collection's environments to be listed");
        return tab;
    }

    private static string Sent(RequestTabViewModel tab) => Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);

    /// <summary>Types into the Variables panel as a person would: the chosen environment's secrets, then INU's globals, then Save.</summary>
    private static async Task SetVariablesAsync(MainWindowViewModel vm, RequestTabViewModel tab, string token, params (string Name, string Value, bool Secret)[] globals)
    {
        tab.OpenVariablesCommand.Execute(null);
        var panel = vm.Variables!;
        await panel.Loading;
        panel.Secrets.Single(s => s.Name == "token").Value = token;
        foreach (var (name, value, secret) in globals)
        {
            panel.AddGlobalCommand.Execute(null);
            panel.Globals[^1].Name = name;
            panel.Globals[^1].Value = value;
            panel.Globals[^1].IsSecret = secret;
        }

        panel.SaveCommand.Execute(null);
        Assert.Null(vm.Variables);
        await vm.Settings.Saving;
    }

    [AvaloniaFact]
    public async Task An_environment_chosen_in_one_tab_fills_in_every_tab_of_its_collection_and_is_chosen_again_after_a_restart()
    {
        var collection = await WriteCollectionAsync();
        var services = ServicesWithShell();
        await using (var vm = new MainWindowViewModel(services))
        {
            await vm.StartAsync();
            await vm.Collections.OpenAsync(collection);
            var get = await OpenAsync(vm, "Get user");
            var list = await OpenAsync(vm, "List users");

            Assert.Equal(["No environment", "local", "prod"], get.Environments.Select(e => e.Label));
            Assert.Null(get.SelectedEnvironment!.Name);
            Assert.Contains("{{baseUrl}}", list.Notes, StringComparison.Ordinal);
            Assert.Contains("and no environment is chosen", list.Notes, StringComparison.Ordinal);

            get.SelectedEnvironment = get.Environments.Single(e => e.Name == "local");

            // The other tab of the collection follows, and says what it's filled in with now.
            await WaitUntilAsync(() => list.SelectedEnvironment?.Name == "local" && list.Notes is null, because: "the other tab to follow the environment");
            await list.SendAsync();
            Assert.Null(list.RequestError);
            Assert.StartsWith("GET /echo/users HTTP/1.1\r\n", Sent(list), StringComparison.Ordinal);
            await vm.Settings.Saving;
        }

        // The choice is kept with INU's settings, by the collection's folder.
        await using (var again = new MainWindowViewModel(ServicesWithShell(services.History!.Directory)))
        {
            await again.StartAsync();
            await again.RestoringCollections;
            var list = await OpenAsync(again, "List users");
            await WaitUntilAsync(() => list.SelectedEnvironment?.Name == "local", because: "the kept environment to be shown");
            await list.SendAsync();
            Assert.StartsWith("GET /echo/users HTTP/1.1\r\n", Sent(list), StringComparison.Ordinal);

            // "No environment" goes back to none, for every tab, and is kept too.
            list.SelectedEnvironment = list.Environments[0];
            await again.Settings.Saving;
            Assert.Empty((await services.Settings!.LoadAsync(Token)).Settings.ChosenEnvironments);
        }
    }

    [AvaloniaFact]
    public async Task A_collection_tab_sends_byte_for_byte_what_inu_run_sends_for_the_same_file_and_environment_secrets_and_globals_included()
    {
        var collection = await WriteCollectionAsync();
        var services = ServicesWithShell();
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await vm.Collections.OpenAsync(collection);
        var tab = await OpenAsync(vm, "Get user");
        tab.SelectedEnvironment = tab.Environments.Single(e => e.Name == "local");
        await SetVariablesAsync(vm, tab, "s3cr3t-t0ken", ("team", "platform", false), ("region", "global-loses", false), ("apiKey", "k3y-犬", true));

        await tab.SendAsync();

        Assert.Null(tab.RequestError);
        var sent = Sent(tab);
        // The region is the collection's: a global is below it. process.env takes .env first, then the shell.
        Assert.StartsWith("GET /echo/users/from-collection/platform?env=file-file-shell HTTP/1.1\r\n", sent, StringComparison.Ordinal);
        Assert.Contains("\r\nAuthorization: Bearer s3cr3t-t0ken\r\nX-Api-Key: k3y-犬\r\n", sent, StringComparison.Ordinal);
        Assert.Null(tab.Notes);

        // inu run's path, exactly (RunCommand): the settings as the CLI reads them from the same
        // database, the request prepared by CollectionRun with --env local, sent by the engine.
        var read = await services.Settings!.ReadAsync(Token);
        Assert.Null(read.Error);
        var run = await CollectionRun.PrepareAsync(
            Path.Combine(collection, "users", "get.yml"),
            "local",
            new VariableSources { Stored = read.Settings.Variables, ProcessEnvironment = services.Environment },
            services.CollectionFiles,
            Token);
        Assert.Null(run.Error);
        using var direct = await services.Engine.SendAsync(run.Request!.ToRequestSpec(), run.Request.Options, Token);
        Assert.Equal(direct.Response!.Body.ReadAll().ToArray(), tab.Response!.Snapshot.Body.ReadAll().ToArray());

        // History keeps the request as it was sent, secrets and all (decision 51).
        var entry = (await Store(services).GetAsync(tab.EntryId!, Token)).Entry!;
        Assert.Contains(new HttpHeader("Authorization", "Bearer s3cr3t-t0ken"), entry.Request.Headers);
        Assert.Contains(new HttpHeader("X-Api-Key", "k3y-犬"), entry.Request.Headers);
    }

    [AvaloniaFact]
    public async Task The_Variables_panel_lists_the_chosen_environment_s_secrets_changes_nothing_until_Save_and_says_what_it_can_t_take()
    {
        var collection = await WriteCollectionAsync();
        var services = ServicesWithShell();
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await vm.Collections.OpenAsync(collection);
        var tab = await OpenAsync(vm, "Get user");

        // No environment chosen: no secrets to give values, and the panel says where to choose one.
        tab.OpenVariablesCommand.Execute(null);
        await vm.Variables!.Loading;
        Assert.False(vm.Variables.HasSecrets);
        Assert.Equal("No environment is chosen for Shop. Choose one in a tab of it to give its secrets values.", vm.Variables.SecretsHint);
        vm.Variables.CloseCommand.Execute(null);

        tab.SelectedEnvironment = tab.Environments.Single(e => e.Name == "local");
        tab.OpenVariablesCommand.Execute(null);
        var panel = vm.Variables!;
        await panel.Loading;
        Assert.Equal("Secrets of 'local' in Shop", panel.SecretsHeading);
        Assert.Equal(["token", "unused"], panel.Secrets.Select(s => s.Name));
        Assert.All(panel.Secrets, s => Assert.False(s.Reveals));
        panel.ShowValues = true;
        Assert.All(panel.Secrets, s => Assert.True(s.Reveals));

        // Escape (Close) keeps nothing typed.
        panel.Secrets[0].Value = "not kept";
        panel.AddGlobalCommand.Execute(null);
        panel.Globals[0].Name = "x";
        panel.CloseCommand.Execute(null);
        await vm.Settings.Saving;
        Assert.Equal(StoredVariables.None, vm.Settings.Variables);

        // A value without a name isn't saved, and isn't repeated back: it may be a secret.
        tab.OpenVariablesCommand.Execute(null);
        panel = vm.Variables!;
        await panel.Loading;
        Assert.Equal("", panel.Secrets[0].Value);
        panel.AddGlobalCommand.Execute(null);
        panel.Globals[0].Value = "hunter2";
        panel.SaveCommand.Execute(null);
        Assert.Same(panel, vm.Variables);
        Assert.Equal("A global variable has a value but no name. Give it a name, or remove the row.", panel.Error);
        panel.Globals[0].Name = "a}b";
        panel.SaveCommand.Execute(null);
        Assert.Contains("can't be a variable's name", panel.Error, StringComparison.Ordinal);
        panel.RemoveGlobalCommand.Execute(panel.Globals[0]);
        panel.SaveCommand.Execute(null);
        Assert.Null(vm.Variables);

        // The tab's notes say a secret with no value is sent empty, and where to give it one.
        await WaitUntilAsync(() => tab.Notes?.Contains("{{token}} is a secret of the environment 'local' with no value in INU", StringComparison.Ordinal) == true, because: "the tab's notes to name the empty secret");
        Assert.Contains("Give it a value under Variables in INU's window.", tab.Notes, StringComparison.Ordinal);

        await SetVariablesAsync(vm, tab, "now-kept");
        await WaitUntilAsync(() => tab.Notes?.Contains("{{token}}", StringComparison.Ordinal) == false, because: "the notes to follow the saved secret");
        Assert.Equal(new Dictionary<string, string> { ["token"] = "now-kept" }, (await services.Settings!.LoadAsync(Token)).Settings.Variables.SecretsFor(collection, "local"));
    }

    [AvaloniaFact]
    public async Task After_another_environment_is_chosen_a_change_outside_INU_that_doesn_t_change_the_request_says_nothing()
    {
        var collection = await WriteCollectionAsync();
        await using var vm = new MainWindowViewModel(ServicesWithShell());
        await vm.StartAsync();
        await vm.Collections.OpenAsync(collection);
        var tab = await OpenAsync(vm, "List users");
        tab.SelectedEnvironment = tab.Environments.Single(e => e.Name == "local");
        await WaitUntilAsync(() => tab.Notes is null, because: "the notes to follow the environment");

        // Decision 96 compares what the file sends now with what the tab was up to date with: with
        // the environment chosen, not the one before, or this would read as a change to the request.
        await File.AppendAllTextAsync(Path.Combine(collection, "opencollection.yml"), "    - name: unrelated\n      value: x\n", Token);
        await vm.Collections.CheckForChangesAsync();

        Assert.Same(tab, vm.SelectedTab);
        Assert.Null(tab.FileChange);
    }

    [AvaloniaFact]
    public async Task An_environment_whose_file_has_gone_is_shown_as_not_found_and_the_request_goes_without_it_saying_so()
    {
        var collection = await WriteCollectionAsync();
        var services = ServicesWithShell();
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await vm.Collections.OpenAsync(collection);
        var tab = await OpenAsync(vm, "List users");
        tab.SelectedEnvironment = tab.Environments.Single(e => e.Name == "prod");
        await vm.Settings.Saving;

        File.Delete(Path.Combine(collection, "environments", "prod.yml"));
        await tab.RefreshEnvironmentsAsync();
        await tab.SendAsync();

        Assert.Equal(["No environment", "local", "prod (not found)"], tab.Environments.Select(e => e.Label));
        Assert.Equal("prod", tab.SelectedEnvironment!.Name);
        Assert.StartsWith("The environment 'prod' chosen for Shop can't be used, so the request is filled in without one.", tab.Notes, StringComparison.Ordinal);
        Assert.Contains("{{baseUrl}}", tab.RequestError ?? tab.Notes, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task The_environment_list_and_the_Variables_panel_are_drawn_over_the_window_and_take_the_keyboard()
    {
        var collection = await WriteCollectionAsync();
        await using var vm = new MainWindowViewModel(ServicesWithShell());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await vm.StartAsync();
        await vm.Collections.OpenAsync(collection);
        var tab = await OpenAsync(vm, "Get user");
        tab.SelectedEnvironment = tab.Environments.Single(e => e.Name == "local");
        window.UpdateLayout();

        var box = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "EnvironmentBox" && c.IsEffectivelyVisible);
        Assert.Equal("local", ((EnvironmentChoice)box.SelectedItem!).Label);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "environment-switcher");
        }

        window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TabVariablesButton" && b.IsEffectivelyVisible).Command!.Execute(null);
        await vm.Variables!.Loading;
        vm.Variables.AddGlobalCommand.Execute(null);
        vm.Variables.Globals[0].Name = "apiKey";
        vm.Variables.Globals[0].Value = "k3y";
        vm.Variables.Globals[0].IsSecret = true;
        vm.Variables.AddGlobalCommand.Execute(null);
        vm.Variables.Globals[1].Name = "team";
        vm.Variables.Globals[1].Value = "platform";
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.Named<Panel>("VariablesOverlay").IsVisible);
        // The secrets' values, and a secret global's, are dots until Show values; a plain global's isn't.
        var values = window.GetVisualDescendants().OfType<TextBox>().Where(t => t.PasswordChar == '●' && t.IsEffectivelyVisible).ToList();
        Assert.Equal(4, values.Count);
        Assert.Equal([false, false, false, true], values.Select(t => t.RevealPassword));
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "variables-panel");
        }

        // Ctrl+Enter is the panel's while it's open: the tab under it doesn't send.
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.False(tab.IsSending);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(vm.Variables);
        window.Close();
    }
}
