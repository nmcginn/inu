using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M13b in the window (decision 153): Import… beside Open collection brings a Postman export in
/// as a new Bruno collection, opens it in the sidebar, and shows what isn't as it was in Postman.
/// </summary>
public sealed class ImportCollectionTests
{
    private static readonly string Exports = Path.Combine(AppContext.BaseDirectory, "fixtures", "postman");

    /// <summary>Answers the open dialog with a fixed file, or as if cancelled; remembers what it offered.</summary>
    private sealed class FakeOpenFilePicker(string? answer) : IOpenFilePicker
    {
        public IReadOnlyList<string>? Patterns { get; private set; }

        public Task<string?> PickAsync(string title, string filterName, IReadOnlyList<string> patterns)
        {
            Patterns = patterns;
            return Task.FromResult(answer);
        }
    }

    private static (AppServices Services, string Location) WithPickers(string? export)
    {
        var location = NewDirectory();
        Directory.CreateDirectory(location);
        return (Services() with { OpenFiles = new FakeOpenFilePicker(export), Folders = new CollectionTests.FakeFolderPicker(location) }, location);
    }

    /// <summary>What a click does, on a button that can be clicked: seen, enabled, and its command able to run.</summary>
    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, $"{button.Name} can't be clicked");
        Assert.True(button.Command!.CanExecute(button.CommandParameter), $"{button.Name}'s command can't run");
        button.Command.Execute(button.CommandParameter);
    }

    [AvaloniaFact]
    public async Task An_Insomnia_export_is_imported_in_the_window_and_its_report_says_Insomnia()
    {
        var insomnia = Path.Combine(AppContext.BaseDirectory, "fixtures", "insomnia");
        var (services, location) = WithPickers(Path.Combine(insomnia, "reported.insomnia.json"));
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        window.Named<TabItem>("CollectionsTab").IsSelected = true;

        window.UpdateLayout();
        Click(window.Named<Button>("ImportCollectionButton"));
        var import = Assert.IsType<ImportCollectionViewModel>(vm.ImportCollection);
        window.UpdateLayout();
        Click(window.Named<Button>("ImportBrowseExport"));
        await WaitUntilAsync(() => import.ExportPath.Length > 0, because: "the chosen export");
        Assert.Equal(["*.json"], ((FakeOpenFilePicker)services.OpenFiles!).Patterns);
        Click(window.Named<Button>("ImportBrowseLocation"));
        await WaitUntilAsync(() => import.Location == location, because: "the chosen folder");

        Click(window.Named<Button>("ImportButton"));
        await WaitUntilAsync(() => import.IsDone || import.HasError, because: "the import");

        Assert.Null(import.Error);
        var directory = Path.Combine(location, "Reported");
        Assert.True(File.Exists(Path.Combine(directory, "opencollection.yml")));
        Assert.StartsWith($"Imported 1 request into {directory}, and opened it in the sidebar. Not everything is as it was in Insomnia: ", import.Summary, StringComparison.Ordinal);
        Assert.Contains(import.Notes, n => n.Message.Contains("cookie", StringComparison.Ordinal));
        await WaitUntilAsync(() => vm.Collections.Open.Count == 1, because: "the collection in the sidebar");
        Assert.Equal(directory, vm.Collections.Open.Single().Directory);
    }

    [AvaloniaFact]
    public async Task Import_brings_an_export_in_as_a_collection_opens_it_and_lists_what_isnt_as_it_was()
    {
        var (services, location) = WithPickers(Path.Combine(Exports, "reported.postman_collection.json"));
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        window.Named<TabItem>("CollectionsTab").IsSelected = true;

        window.UpdateLayout();
        Click(window.Named<Button>("ImportCollectionButton"));
        var import = Assert.IsType<ImportCollectionViewModel>(vm.ImportCollection);
        window.UpdateLayout();
        Assert.True(vm.IsPanelOpen);
        Assert.False(import.ImportCommand.CanExecute(null));

        Click(window.Named<Button>("ImportBrowseExport"));
        await WaitUntilAsync(() => import.ExportPath.Length > 0, because: "the chosen export");
        Assert.Equal(["*.json"], ((FakeOpenFilePicker)services.OpenFiles!).Patterns);

        // The folder starts beside the export; Browse… picks another.
        Assert.Equal(Exports, import.Location);
        Click(window.Named<Button>("ImportBrowseLocation"));
        await WaitUntilAsync(() => import.Location == location, because: "the chosen folder");
        import.SelectedFormat = ImportCollectionViewModel.Formats.Single(f => f.Format == Core.Import.CollectionImportFormat.Bru);

        Click(window.Named<Button>("ImportButton"));
        await WaitUntilAsync(() => import.IsDone || import.HasError, because: "the import");
        Assert.Null(import.Error);

        var directory = Path.Combine(location, "Payments (legacy)");
        Assert.True(File.Exists(Path.Combine(directory, "bruno.json")));
        await WaitUntilAsync(() => vm.Collections.Open.Count == 1, because: "the collection in the sidebar");
        var collection = vm.Collections.Open.Single();
        Assert.Equal(directory, collection.Directory);
        Assert.Equal(7, collection.RequestCount);
        Assert.Contains(vm.Collections.Rows, r => r.Name == "Payments (legacy)");

        Assert.Equal($"Imported 7 requests into {directory}, and opened it in the sidebar. Not everything is as it was in Postman: 18 things below.", import.Summary);
        Assert.Equal(18, import.Notes.Count);
        Assert.Equal(new ImportNoteRow("Charges / Refund", "NTLM's workstation has no Bruno equivalent, so it was left out, as Bruno leaves it out."), import.Notes[11]);
        var notes = window.Named<ListBox>("ImportNotes");
        Assert.True(notes.IsEffectivelyVisible);
        Assert.False(window.Named<Button>("ImportButton").IsVisible);
        Assert.Equal("Close", window.Named<Button>("ImportClose").Content);
        Assert.False(window.Named<TextBox>("ImportExportPath").IsEffectivelyEnabled);
        window.UpdateLayout();
        Frames.Keep(window.CaptureRenderedFrame(), "import-report");

        // Escape closes the report; the next import starts in the same folder.
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await WaitUntilAsync(() => vm.ImportCollection is null, because: "the panel to close");
        vm.OpenImportCollectionCommand.Execute(null);
        Assert.Equal(location, vm.ImportCollection!.Location);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_Enter_imports_and_an_export_with_nothing_to_report_says_so()
    {
        var (services, location) = WithPickers(null);
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        vm.OpenImportCollectionCommand.Execute(null);
        var import = vm.ImportCollection!;
        window.UpdateLayout();
        await WaitUntilAsync(() => window.Named<Button>("ImportBrowseExport").IsFocused, because: "the keyboard on Browse…");

        // A cancelled dialog changes nothing.
        await import.BrowseExportCommand.ExecuteAsync(null);
        Assert.Equal("", import.ExportPath);

        var export = Path.Combine(location, "small.json");
        await File.WriteAllTextAsync(export, """{"info": {"name": "Small", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json"}, "item": [{"name": "Ping", "request": {"method": "GET", "url": "http://localhost/ping"}}]}""", Token);
        window.Named<TextBox>("ImportExportPath").Text = export;
        window.Named<TextBox>("ImportLocation").Text = location;
        window.Named<TextBox>("ImportExportPath").Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        await WaitUntilAsync(() => import.IsDone || import.HasError, because: "the import");

        Assert.Null(import.Error);
        Assert.Equal($"Imported 1 request into {Path.Combine(location, "Small")}, and opened it in the sidebar. Everything in the export was imported.", import.Summary);
        Assert.False(import.HasNotes);
        Assert.False(window.Named<ListBox>("ImportNotes").IsVisible);
        Assert.True(File.Exists(Path.Combine(location, "Small", "opencollection.yml")));
        await WaitUntilAsync(() => window.Named<Button>("ImportClose").IsFocused, because: "the keyboard on Close");
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_export_that_isnt_a_Postman_collection_keeps_the_panel_open_saying_why_and_writes_nothing()
    {
        var (services, location) = WithPickers(null);
        var export = Path.Combine(location, "insomnia.json");
        await File.WriteAllTextAsync(export, """{"_type": "export", "__export_format": 4}""", Token);
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        vm.OpenImportCollectionCommand.Execute(null);
        var import = vm.ImportCollection!;
        import.ExportPath = export;
        import.Location = location;

        await import.ImportCommand.ExecuteAsync(null);

        Assert.StartsWith("Couldn't import insomnia.json: it isn't a Postman collection", import.Error, StringComparison.Ordinal);
        Assert.True(window.Named<TextBlock>("ImportError").IsEffectivelyVisible);
        Assert.False(import.IsDone);
        Assert.True(import.ImportCommand.CanExecute(null));
        Assert.Empty(vm.Collections.Open);
        Assert.Equal([export], Directory.GetFileSystemEntries(location));

        // A path that isn't a full one is refused before anything is read.
        import.ExportPath = "insomnia.json";
        await import.ImportCommand.ExecuteAsync(null);
        Assert.Equal("Give the export and the folder as full paths, or choose them with Browse….", import.Error);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_panel_is_one_of_the_windows_panels_so_shortcuts_wait_and_another_panel_cant_open_over_it()
    {
        await using var vm = new MainWindowViewModel(Services());
        await vm.StartAsync();
        vm.OpenImportCollectionCommand.Execute(null);
        Assert.True(vm.IsImportCollectionOpen);

        vm.OpenPasteCurlCommand.Execute(null);
        Assert.Null(vm.PasteCurl);

        vm.ImportCollection!.CloseCommand.Execute(null);
        Assert.False(vm.IsPanelOpen);
        vm.OpenPasteCurlCommand.Execute(null);
        vm.OpenImportCollectionCommand.Execute(null);
        Assert.Null(vm.ImportCollection);
    }

    [AvaloniaFact]
    public async Task An_imported_request_opens_in_a_tab_and_sends_what_the_export_said()
    {
        var (services, location) = WithPickers(null);
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        vm.OpenImportCollectionCommand.Execute(null);
        var import = vm.ImportCollection!;
        import.ExportPath = Path.Combine(Exports, "orders-api.postman_collection.json");
        import.Location = location;
        await import.ImportCommand.ExecuteAsync(null);
        import.CloseCommand.Execute(null);
        await WaitUntilAsync(() => vm.Collections.Open.Count == 1, because: "the collection in the sidebar");

        var users = vm.Collections.Rows.Single(r => r.Name == "Users" && r.Kind == CollectionRowKind.Folder);
        vm.Collections.SetExpanded(users, true);
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Get user"));
        var tab = vm.SelectedTab!;

        Assert.Equal("GET", tab.Method);
        Assert.Equal("{{baseUrl}}/users/:id?include=orders&page=2", tab.Url);
        Assert.Equal(
            ["Accept", "X-Trace-ID", "x-forwarded-for", "x-forwarded-for", "X-Debug"],
            tab.Headers.Where(h => !h.IsAuto).Select(h => h.Name));
        Assert.Equal([true, true, true, true, false], tab.Headers.Where(h => !h.IsAuto).Select(h => h.IsEnabled));
    }
}
