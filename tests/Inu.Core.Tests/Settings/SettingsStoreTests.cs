using System.Text;
using Inu.Core.Settings;
using Inu.Core.Storage;
using Inu.Testing;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Settings;

/// <summary><c>settings.json</c> (decision 58): defaults when absent, never a crash when damaged, and nothing of a newer INU's lost on save.</summary>
public sealed class SettingsStoreTests
{
    [Fact]
    public async Task With_no_settings_file_the_defaults_are_used_and_nothing_is_reported()
    {
        var loaded = await new SettingsStore(NewDirectory(), new PhysicalFileSystem()).LoadAsync(Token);

        Assert.Null(loaded.Error);
        Assert.Equal(AppSettings.Default, loaded.Settings);
        Assert.False(loaded.Settings.KeepFullHistoryBodies);
    }

    [Fact]
    public async Task A_saved_setting_reads_back_and_the_directory_is_created_for_it()
    {
        var directory = NewDirectory();
        var store = new SettingsStore(directory, new PhysicalFileSystem());

        Assert.Null(await store.SaveAsync(new AppSettings { KeepFullHistoryBodies = true }, Token));
        var loaded = await new SettingsStore(directory, new PhysicalFileSystem()).LoadAsync(Token);

        Assert.Null(loaded.Error);
        Assert.True(loaded.Settings.KeepFullHistoryBodies);
        Assert.Equal([store.FilePath], AllFiles(directory));
    }

    [Fact]
    public async Task Saving_keeps_properties_this_version_does_not_know_with_their_values_intact()
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, SettingsStore.FileName);
        await File.WriteAllTextAsync(path, """{"theme":"dark","keepFullHistoryBodies":false,"window":{"size":"1100x750","panes":["a","b"]}}""", Token);
        var store = new SettingsStore(directory, new PhysicalFileSystem());

        Assert.Null(await store.SaveAsync(new AppSettings { KeepFullHistoryBodies = true }, Token));

        using var written = System.Text.Json.JsonDocument.Parse(await File.ReadAllBytesAsync(path, Token));
        Assert.True(written.RootElement.GetProperty("keepFullHistoryBodies").GetBoolean());
        Assert.Equal("dark", written.RootElement.GetProperty("theme").GetString());
        using var window = System.Text.Json.JsonDocument.Parse("""{"size":"1100x750","panes":["a","b"]}""");
        Assert.True(System.Text.Json.JsonElement.DeepEquals(window.RootElement, written.RootElement.GetProperty("window")));
    }

    [Fact]
    public async Task Open_collections_read_back_in_order_beside_the_other_settings()
    {
        var directory = NewDirectory();
        var store = new SettingsStore(directory, new PhysicalFileSystem());
        string[] paths = ["/work/orders-api", "C:\\Users\\shiba\\コレクション", "/work/orders-api 2"];

        Assert.Null(await store.SaveAsync(new AppSettings { KeepFullHistoryBodies = true, OpenCollections = paths }, Token));
        var loaded = await store.LoadAsync(Token);
        Assert.Null(await store.SaveAsync(loaded.Settings with { OpenCollections = [] }, Token));
        var emptied = await store.LoadAsync(Token);

        Assert.Equal(paths, loaded.Settings.OpenCollections);
        Assert.True(loaded.Settings.KeepFullHistoryBodies);
        Assert.Empty(emptied.Settings.OpenCollections);
        Assert.True(emptied.Settings.KeepFullHistoryBodies);
    }

    [Fact]
    public async Task The_proxy_reads_back_exactly_as_typed_credentials_and_spaces_included_and_is_empty_by_default()
    {
        var directory = NewDirectory();
        var store = new SettingsStore(directory, new PhysicalFileSystem());
        const string Typed = " http://alice:p@ss w0rd@proxy.corp.test:3128 ";

        Assert.Equal("", AppSettings.Default.Proxy);
        Assert.Null(await store.SaveAsync(new AppSettings { Proxy = Typed, KeepFullHistoryBodies = true }, Token));
        var loaded = await store.LoadAsync(Token);

        Assert.Null(loaded.Error);
        Assert.Equal(Typed, loaded.Settings.Proxy);
        Assert.True(loaded.Settings.KeepFullHistoryBodies);
        using var written = System.Text.Json.JsonDocument.Parse(await File.ReadAllBytesAsync(store.FilePath, Token));
        Assert.Equal(Typed, written.RootElement.GetProperty("proxy").GetString());
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[]")]
    [InlineData("""{"keepFullHistoryBodies":"yes"}""")]
    [InlineData("""{"openCollections":"/one/path"}""")]
    [InlineData("""{"openCollections":["/a", 2]}""")]
    [InlineData("""{"proxy":{"url":"http://p:3128"}}""")]
    [InlineData("""{"proxy":null}""")]
    [InlineData("")]
    public async Task A_damaged_settings_file_gives_the_defaults_and_a_message_naming_the_file(string content)
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, SettingsStore.FileName);
        await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(content), Token);

        var loaded = await new SettingsStore(directory, new PhysicalFileSystem()).LoadAsync(Token);

        Assert.Equal(AppSettings.Default, loaded.Settings);
        Assert.NotNull(loaded.Error);
        Assert.Contains(path, loaded.Error, StringComparison.Ordinal);
        Assert.Contains("defaults", loaded.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_full_disk_is_a_failure_value_and_the_old_file_survives_untouched()
    {
        var directory = NewDirectory();
        var disk = new SettingsStore(directory, new PhysicalFileSystem());
        Assert.Null(await disk.SaveAsync(new AppSettings { KeepFullHistoryBodies = true }, Token));
        var before = await File.ReadAllBytesAsync(disk.FilePath, Token);

        var error = await new SettingsStore(directory, new FullDiskFileSystem()).SaveAsync(AppSettings.Default, Token);

        Assert.NotNull(error);
        Assert.Contains(disk.FilePath, error, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllBytesAsync(disk.FilePath, Token));
        Assert.Equal([disk.FilePath], AllFiles(directory));
    }

    [Fact]
    public async Task A_directory_that_cannot_be_created_is_a_failure_value()
    {
        // A regular file where the directory should be, so creating it fails without needing root.
        var parent = NewDirectory();
        Directory.CreateDirectory(parent);
        var blocker = Path.Combine(parent, "file");
        await File.WriteAllTextAsync(blocker, "x", Token);

        var error = await new SettingsStore(Path.Combine(blocker, "inu"), new PhysicalFileSystem()).SaveAsync(AppSettings.Default, Token);

        Assert.NotNull(error);
        Assert.Contains("couldn't save settings", error, StringComparison.Ordinal);
    }
}
