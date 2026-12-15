using System.Text;
using Inu.Core.Auth;
using Inu.Core.Collections;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Settings;
using Inu.Core.Storage;
using Microsoft.Data.Sqlite;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Settings;

/// <summary>
/// Settings in the history database (decision 100): defaults when there are none, never a crash
/// when something is damaged, nothing of a newer INU's lost on save, and history's retention never
/// touching them.
/// </summary>
public sealed class SettingsStoreTests
{
    private static SettingsStore Settings(string directory, IFileSystem? fileSystem = null) =>
        new(new HistoryStoreOptions { Directory = directory, FileSystem = fileSystem ?? new PhysicalFileSystem() });

    private static async Task<Dictionary<string, string>> RowsAsync(string directory)
    {
        await using var connection = new SqliteConnection($"Data Source={Path.Join(directory, HistoryLocation.DatabaseFileName)};Pooling=False");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, value FROM settings";
        await using var reader = await command.ExecuteReaderAsync(Token);
        var rows = new Dictionary<string, string>();
        while (await reader.ReadAsync(Token))
        {
            rows[reader.GetString(0)] = reader.GetString(1);
        }

        return rows;
    }

    private static async Task SetRowAsync(string directory, string name, string value)
    {
        await using var connection = new SqliteConnection($"Data Source={Path.Join(directory, HistoryLocation.DatabaseFileName)};Pooling=False");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO settings (name, value) VALUES ($n, $v) ON CONFLICT (name) DO UPDATE SET value = excluded.value";
        command.Parameters.AddWithValue("$n", name);
        command.Parameters.AddWithValue("$v", value);
        await command.ExecuteNonQueryAsync(Token);
    }

    private static async Task<string> LegacyFileAsync(string content)
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Join(directory, SettingsStore.LegacyFileName), Encoding.UTF8.GetBytes(content), Token);
        return directory;
    }

    [Fact]
    public async Task With_no_settings_anywhere_the_defaults_are_used_nothing_is_reported_and_nothing_is_created()
    {
        var directory = NewDirectory();

        var loaded = await Settings(directory).LoadAsync(Token);

        Assert.Null(loaded.Error);
        Assert.Null(loaded.Notice);
        Assert.Equal(AppSettings.Default, loaded.Settings);
        Assert.False(loaded.Settings.KeepFullHistoryBodies);
        Assert.Equal(ProxyMode.Environment, loaded.Settings.ProxyMode);
        Assert.Equal(ThemePreference.System, loaded.Settings.Theme);
        Assert.Equal(DensityPreference.Compact, loaded.Settings.Density);
        Assert.Empty(AllFiles(directory));
    }

    [Fact]
    public async Task A_history_with_no_settings_saved_yet_gives_the_defaults_quietly()
    {
        var directory = NewDirectory();
        await Store(directory).SaveAsync(Record());

        var loaded = await Settings(directory).LoadAsync(Token);
        var read = await Settings(directory).ReadAsync(Token);

        Assert.Equal((AppSettings.Default, (string?)null, (string?)null), (loaded.Settings, loaded.Error, loaded.Notice));
        Assert.Equal((AppSettings.Default, (string?)null), (read.Settings, read.Error));
    }

    [Fact]
    public async Task A_saved_setting_reads_back_from_the_history_database_and_no_settings_file_is_written()
    {
        var directory = NewDirectory();

        Assert.Null(await Settings(directory).SaveAsync(new AppSettings { KeepFullHistoryBodies = true }, Token));
        var loaded = await Settings(directory).LoadAsync(Token);

        Assert.Null(loaded.Error);
        Assert.True(loaded.Settings.KeepFullHistoryBodies);
        Assert.False(File.Exists(Path.Join(directory, SettingsStore.LegacyFileName)));
        Assert.Equal("true", (await RowsAsync(directory))["keepFullHistoryBodies"]);

        // The same database history uses: the settings didn't stop it being a history.
        var id = await Store(directory).SaveAsync(Record());
        Assert.Equal(id, Assert.Single(await Store(directory).ListAsync()).Id);
    }

    [Fact]
    public async Task Every_setting_reads_back_exactly_as_saved_the_proxy_with_its_credentials_and_spaces()
    {
        var directory = NewDirectory();
        var saved = new AppSettings
        {
            KeepFullHistoryBodies = true,
            OpenCollections = ["/work/orders-api", "C:\\Users\\shiba\\コレクション", "/work/orders-api 2"],
            ProxyMode = ProxyMode.Always,
            Proxy = " http://alice:p@ss w0rd@proxy.corp.test:3128 ",
            Theme = ThemePreference.Dark,
            Density = DensityPreference.Comfortable,
        };

        Assert.Null(await Settings(directory).SaveAsync(saved, Token));
        var loaded = await Settings(directory).LoadAsync(Token);
        var read = await Settings(directory).ReadAsync(Token);

        Assert.Null(loaded.Error);
        Assert.Equal(saved, loaded.Settings);
        Assert.Equal(saved, read.Settings);
        Assert.Equal(saved.OpenCollections, loaded.Settings.OpenCollections);
        Assert.Equal("\"always\"", (await RowsAsync(directory))["proxyMode"]);
    }

    [Theory]
    [InlineData(ProxyMode.Environment)]
    [InlineData(ProxyMode.Always)]
    [InlineData(ProxyMode.Never)]
    public async Task Each_proxy_mode_reads_back_and_keeps_the_address_typed_for_always(ProxyMode mode)
    {
        var directory = NewDirectory();

        Assert.Null(await Settings(directory).SaveAsync(new AppSettings { ProxyMode = mode, Proxy = "http://proxy.test:3128" }, Token));
        var loaded = await Settings(directory).LoadAsync(Token);

        Assert.Equal(mode, loaded.Settings.ProxyMode);
        Assert.Equal("http://proxy.test:3128", loaded.Settings.Proxy);
    }

    [Theory]
    [InlineData(ThemePreference.System, "\"system\"")]
    [InlineData(ThemePreference.Light, "\"light\"")]
    [InlineData(ThemePreference.Dark, "\"dark\"")]
    public async Task Each_theme_reads_back_and_is_stored_as_a_word(ThemePreference theme, string stored)
    {
        var directory = NewDirectory();

        Assert.Null(await Settings(directory).SaveAsync(new AppSettings { Theme = theme }, Token));
        var loaded = await Settings(directory).LoadAsync(Token);
        var read = await Settings(directory).ReadAsync(Token);

        Assert.Null(loaded.Error);
        Assert.Equal(theme, loaded.Settings.Theme);
        Assert.Equal(theme, read.Settings.Theme);
        Assert.Equal(stored, (await RowsAsync(directory))["theme"]);
    }

    [Theory]
    [InlineData(DensityPreference.Compact, "\"compact\"")]
    [InlineData(DensityPreference.Comfortable, "\"comfortable\"")]
    public async Task Each_density_reads_back_and_is_stored_as_a_word(DensityPreference density, string stored)
    {
        var directory = NewDirectory();

        Assert.Null(await Settings(directory).SaveAsync(new AppSettings { Density = density }, Token));
        var loaded = await Settings(directory).LoadAsync(Token);
        var read = await Settings(directory).ReadAsync(Token);

        Assert.Null(loaded.Error);
        Assert.Equal(density, loaded.Settings.Density);
        Assert.Equal(density, read.Settings.Density);
        Assert.Equal(stored, (await RowsAsync(directory))["density"]);
    }

    [Fact]
    public async Task Saving_leaves_settings_this_version_does_not_know_exactly_as_they_were()
    {
        var directory = NewDirectory();
        Assert.Null(await Settings(directory).SaveAsync(AppSettings.Default, Token));
        const string Window = """{"size":"1100x750","panes":["a","b"]}""";
        await SetRowAsync(directory, "window", Window);
        await SetRowAsync(directory, "fontScale", "1.25");

        Assert.Null(await Settings(directory).SaveAsync(new AppSettings { KeepFullHistoryBodies = true, ProxyMode = ProxyMode.Never }, Token));
        var loaded = await Settings(directory).LoadAsync(Token);

        Assert.Null(loaded.Error);
        Assert.True(loaded.Settings.KeepFullHistoryBodies);
        var rows = await RowsAsync(directory);
        Assert.Equal(Window, rows["window"]);
        Assert.Equal("1.25", rows["fontScale"]);
    }

    [Fact]
    public async Task History_retention_never_prunes_settings()
    {
        var directory = NewDirectory();
        var settings = new AppSettings { KeepFullHistoryBodies = true, OpenCollections = ["/work/a"], ProxyMode = ProxyMode.Always, Proxy = "http://p.test:1", Theme = ThemePreference.Light };
        Assert.Null(await Settings(directory).SaveAsync(settings, Token));
        var tight = new HistoryStore(new HistoryStoreOptions { Directory = directory, MaxEntries = 2, MaxTotalBytes = 1 });

        for (var i = 0; i < 6; i++)
        {
            await tight.SaveAsync(Record(url: $"http://api.test/{i}", startedAt: DateTimeOffset.UnixEpoch.AddMinutes(i)));
        }

        Assert.Single(await Store(directory).ListAsync());
        Assert.Equal(settings, (await Settings(directory).LoadAsync(Token)).Settings);
    }

    /// <summary>Global variables and secrets' values as the Variables panel saves them, awkward text included.</summary>
    private static readonly StoredVariables Variables = new StoredVariables
    {
        Globals =
        [
            new CollectionVariable("host", "http://[::1]:8080", true),
            new CollectionVariable("犬", "柴 \"quoted\" {{nested}}", true),
            new CollectionVariable("off", "", false),
            new CollectionVariable("apiKey", "k3y</script>", true, Secret: true),
        ],
    }.WithSecrets("/work/a", "local", [new("token", "s3cr3t"), new("empty", "")]).WithSecrets("/work/a", "prod", [new("token", "p")]);

    [Fact]
    public async Task Global_variables_secrets_values_and_chosen_environments_are_kept_exactly_as_typed()
    {
        var directory = NewDirectory();
        var saved = new AppSettings
        {
            ChosenEnvironments = new Dictionary<string, string> { ["/work/a"] = "local", ["C:\\Work\\B"] = "prod" },
            Variables = Variables,
        };

        Assert.Null(await Settings(directory).SaveAsync(saved, Token));
        var loaded = await Settings(directory).LoadAsync(Token);
        var read = await Settings(directory).ReadAsync(Token);

        Assert.Null(loaded.Error);
        Assert.Equal(saved, loaded.Settings);
        Assert.Equal(saved, read.Settings);
        Assert.Equal(["host", "犬", "off", "apiKey"], loaded.Settings.Variables.Globals.Select(g => g.Name));
        Assert.True(loaded.Settings.Variables.Globals[3].Secret);
        Assert.False(loaded.Settings.Variables.Globals[2].Enabled);
        // An empty value isn't kept: the secret goes empty either way, and nothing is stored for it.
        Assert.Equal(new Dictionary<string, string> { ["token"] = "s3cr3t" }, loaded.Settings.Variables.SecretsFor("/work/a", "local"));
        Assert.Equal("p", loaded.Settings.Variables.SecretsFor("/work/a", "prod")["token"]);

        // One row each, beside the others, so a newer INU's settings and these never overwrite each other.
        var rows = await RowsAsync(directory);
        Assert.Contains("globalVariables", rows.Keys);
        Assert.Contains("environmentSecrets", rows.Keys);
        Assert.Equal("{\"/work/a\":\"local\",\"C:\\\\Work\\\\B\":\"prod\"}", rows["chosenEnvironments"]);
    }

    private static readonly OAuth2Profile[] Profiles =
    [
        new() { Name = "staging", TokenUrl = "https://auth.example.test/oauth/token", ClientId = "shop", ClientSecret = "s3cr3t \"quoted\" 犬", Scope = "orders:read orders:write" },
        new() { Name = "dev box", TokenUrl = "http://[::1]:8080/token?realm=dev", ClientId = "柴", CredentialsInHeader = true },
    ];

    [Fact]
    public async Task OAuth2_profiles_are_kept_in_order_exactly_as_typed_in_one_row_of_their_own()
    {
        var directory = NewDirectory();
        var saved = new AppSettings { Proxy = "http://p.test:1", OAuth2Profiles = Profiles };

        Assert.Null(await Settings(directory).SaveAsync(saved, Token));
        var loaded = await Settings(directory).LoadAsync(Token);
        var read = await Settings(directory).ReadAsync(Token);

        Assert.Null(loaded.Error);
        Assert.Equal(saved, loaded.Settings);
        Assert.Equal(saved, read.Settings);
        Assert.Equal(Profiles, loaded.Settings.OAuth2Profiles);
        Assert.Equal(
            "[{\"name\":\"staging\",\"tokenUrl\":\"https://auth.example.test/oauth/token\",\"clientId\":\"shop\",\"clientSecret\":\"s3cr3t \\u0022quoted\\u0022 \\u72AC\",\"scope\":\"orders:read orders:write\",\"credentialsPlacement\":\"body\"},"
            + "{\"name\":\"dev box\",\"tokenUrl\":\"http://[::1]:8080/token?realm=dev\",\"clientId\":\"\\u67F4\",\"clientSecret\":\"\",\"scope\":\"\",\"credentialsPlacement\":\"basic_auth_header\"}]",
            (await RowsAsync(directory))["oauth2Profiles"]);

        // Saving none keeps the row, empty, so an older INU's defaults never come back.
        Assert.Null(await Settings(directory).SaveAsync(saved with { OAuth2Profiles = [] }, Token));
        Assert.Empty((await Settings(directory).LoadAsync(Token)).Settings.OAuth2Profiles);
        Assert.Equal("[]", (await RowsAsync(directory))["oauth2Profiles"]);
    }

    public static TheoryData<string, string> DamagedRows() => new()
    {
        { "keepFullHistoryBodies", "\"yes\"" },
        { "keepFullHistoryBodies", "{oops" },
        { "openCollections", "\"/one/path\"" },
        { "openCollections", "[\"/a\", 2]" },
        { "proxyMode", "\"system\"" },
        { "proxyMode", "2" },
        { "proxy", "{\"url\":\"http://p:3128\"}" },
        { "proxy", "null" },
        { "proxy", "" },
        { "theme", "\"sepia\"" },
        { "theme", "\"Dark\"" },
        { "theme", "true" },
        { "density", "\"cozy\"" },
        { "density", "\"Comfortable\"" },
        { "density", "1" },
        { "chosenEnvironments", "[\"local\"]" },
        { "chosenEnvironments", "{\"/work/a\": 1}" },
        { "globalVariables", "{\"name\": \"a\"}" },
        { "globalVariables", "[{\"name\": \"a\", \"value\": \"1\", \"enabled\": true}]" },
        { "globalVariables", "[{\"name\": \"a\", \"value\": 1, \"enabled\": true, \"secret\": false}]" },
        { "environmentSecrets", "[{\"collection\": \"/work/a\", \"environment\": \"local\"}]" },
        { "environmentSecrets", "[{\"collection\": \"/work/a\", \"environment\": \"local\", \"values\": {\"token\": null}}]" },
        { "oauth2Profiles", "{\"name\": \"staging\"}" },
        { "oauth2Profiles", "[{\"name\": \"staging\", \"tokenUrl\": \"http://a/t\", \"clientId\": \"c\", \"clientSecret\": \"\", \"scope\": \"\"}]" },
        { "oauth2Profiles", "[{\"name\": \"staging\", \"tokenUrl\": \"http://a/t\", \"clientId\": \"c\", \"clientSecret\": null, \"scope\": \"\", \"credentialsPlacement\": \"body\"}]" },
        { "oauth2Profiles", "[{\"name\": \"staging\", \"tokenUrl\": \"http://a/t\", \"clientId\": \"c\", \"clientSecret\": \"\", \"scope\": \"\", \"credentialsPlacement\": \"header\"}]" },
    };

    [Theory]
    [MemberData(nameof(DamagedRows))]
    public async Task A_setting_that_cant_be_read_is_its_default_named_in_one_message_and_the_rest_still_apply(string name, string value)
    {
        var directory = NewDirectory();
        var saved = new AppSettings
        {
            KeepFullHistoryBodies = true,
            OpenCollections = ["/work/a"],
            ProxyMode = ProxyMode.Never,
            Proxy = "http://p.test:1",
            Theme = ThemePreference.Dark,
            Density = DensityPreference.Comfortable,
            ChosenEnvironments = new Dictionary<string, string> { ["/work/a"] = "local" },
            Variables = Variables,
            OAuth2Profiles = Profiles,
        };
        Assert.Null(await Settings(directory).SaveAsync(saved, Token));
        await SetRowAsync(directory, name, value);

        var loaded = await Settings(directory).LoadAsync(Token);

        var expected = name switch
        {
            "keepFullHistoryBodies" => saved with { KeepFullHistoryBodies = false },
            "openCollections" => saved with { OpenCollections = [] },
            "proxyMode" => saved with { ProxyMode = ProxyMode.Environment },
            "theme" => saved with { Theme = ThemePreference.System },
            "density" => saved with { Density = DensityPreference.Compact },
            "chosenEnvironments" => saved with { ChosenEnvironments = new Dictionary<string, string>() },
            "globalVariables" => saved with { Variables = saved.Variables with { Globals = [] } },
            "environmentSecrets" => saved with { Variables = saved.Variables with { Secrets = [] } },
            "oauth2Profiles" => saved with { OAuth2Profiles = [] },
            _ => saved with { Proxy = "" },
        };
        Assert.Equal(expected, loaded.Settings);
        Assert.Equal([name], loaded.Unread);
        Assert.Equal(
            $"INU's database, '{Path.Join(directory, HistoryLocation.DatabaseFileName)}', has a setting it can't read ({name}), so that one is at the default. Changing a setting will replace it.",
            loaded.Error);

        // Saving replaces it, and the message goes: saving all, or saving only what changed.
        Assert.Null((await Settings(directory).SaveAsync(loaded.Settings, loaded.Baseline, Token)).Error);
        Assert.Null((await Settings(directory).LoadAsync(Token)).Error);
        await SetRowAsync(directory, name, value);
        Assert.Null(await Settings(directory).SaveAsync(loaded.Settings, Token));
        Assert.Null((await Settings(directory).LoadAsync(Token)).Error);
    }

    [Fact]
    public async Task An_earlier_INUs_settings_file_is_moved_in_once_with_a_message_and_deleted()
    {
        var directory = await LegacyFileAsync("""
            {
              "keepFullHistoryBodies": true,
              "openCollections": ["/work/orders-api", "/work/コレクション"],
              "proxy": "http://alice:pw@proxy.corp.test:3128",
              "window": {"name": "main", "sizes": [1, 2]}
            }
            """);
        var legacy = Path.Join(directory, SettingsStore.LegacyFileName);

        var first = await Settings(directory).LoadAsync(Token);
        var second = await Settings(directory).LoadAsync(Token);

        var expected = new AppSettings
        {
            KeepFullHistoryBodies = true,
            OpenCollections = ["/work/orders-api", "/work/コレクション"],
            ProxyMode = ProxyMode.Always,
            Proxy = "http://alice:pw@proxy.corp.test:3128",
        };
        Assert.Equal(expected, first.Settings);
        Assert.Null(first.Error);
        Assert.Empty(first.Unread);
        Assert.Equal(
            $"Settings from '{legacy}' are now kept in INU's database, '{Path.Join(directory, HistoryLocation.DatabaseFileName)}', and the file has been deleted.",
            first.Notice);
        Assert.False(File.Exists(legacy));
        Assert.Equal(expected, second.Settings);
        Assert.Null(second.Notice);
        Assert.Null(second.Error);

        // A property this version doesn't know moved in too, as its JSON.
        Assert.Equal("""{"name": "main", "sizes": [1, 2]}""", (await RowsAsync(directory))["window"]);
    }

    [Theory]
    [InlineData("""{"proxy":""}""")]
    [InlineData("""{"proxy":"   "}""")]
    [InlineData("""{"keepFullHistoryBodies":false}""")]
    public async Task An_earlier_blank_proxy_setting_becomes_use_the_environment(string content)
    {
        var directory = await LegacyFileAsync(content);

        var loaded = await Settings(directory).LoadAsync(Token);

        Assert.Equal(ProxyMode.Environment, loaded.Settings.ProxyMode);
        Assert.NotNull(loaded.Notice);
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
    public async Task A_damaged_settings_file_gives_the_defaults_and_one_message_once_and_is_deleted(string content)
    {
        var directory = await LegacyFileAsync(content);
        var legacy = Path.Join(directory, SettingsStore.LegacyFileName);

        var first = await Settings(directory).LoadAsync(Token);
        var second = await Settings(directory).LoadAsync(Token);

        Assert.Equal(AppSettings.Default, first.Settings);
        Assert.Equal($"'{legacy}' isn't a settings file INU can read, so the defaults are in use. It has been deleted.", first.Error);
        Assert.Equal(SettingNames.All, first.Unread);
        Assert.Null(first.Notice);
        Assert.False(File.Exists(legacy));
        Assert.Equal((AppSettings.Default, (string?)null, (string?)null), (second.Settings, second.Error, second.Notice));
    }

    [Fact]
    public async Task A_settings_file_beside_a_database_that_has_settings_is_never_read()
    {
        var directory = NewDirectory();
        Assert.Null(await Settings(directory).SaveAsync(new AppSettings { ProxyMode = ProxyMode.Never }, Token));
        var legacy = Path.Join(directory, SettingsStore.LegacyFileName);
        await File.WriteAllTextAsync(legacy, """{"keepFullHistoryBodies":true,"proxy":"http://old.test:1"}""", Token);

        var loaded = await Settings(directory).LoadAsync(Token);

        Assert.Equal(new AppSettings { ProxyMode = ProxyMode.Never }, loaded.Settings);
        Assert.Null(loaded.Notice);
        Assert.Null(loaded.Error);
        Assert.True(File.Exists(legacy));
    }

    [Fact]
    public async Task Two_INUs_starting_at_once_move_the_file_in_once_and_both_get_its_settings()
    {
        for (var round = 0; round < 10; round++)
        {
            var directory = await LegacyFileAsync("""{"keepFullHistoryBodies":true,"proxy":"http://p.test:3128","openCollections":["/a"]}""");

            var loads = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Settings(directory).LoadAsync(Token), Token)));

            Assert.All(loads, l => Assert.Null(l.Error));
            Assert.All(loads, l => Assert.Equal(new AppSettings { KeepFullHistoryBodies = true, ProxyMode = ProxyMode.Always, Proxy = "http://p.test:3128", OpenCollections = ["/a"] }, l.Settings));
            Assert.Single(loads, l => l.Notice is not null);
            Assert.False(File.Exists(Path.Join(directory, SettingsStore.LegacyFileName)));
        }
    }

    public static TheoryData<string, string> MovedInMidway() => new()
    {
        // The other INU moves the file in after the database was found to have no settings and
        // before this one looks for the file.
        { "the GUI's load", "looked for" },
        { "the CLI's read", "looked for" },

        // The CLI's read found the file, and it is moved in and deleted before it is read.
        { "the CLI's read", "read" },
    };

    [Theory]
    [MemberData(nameof(MovedInMidway))]
    public async Task Settings_another_INU_moves_in_midway_are_the_ones_used(string reader, string whenSettingsFileIs)
    {
        const string Content = """{"keepFullHistoryBodies":true,"proxy":"http://p.test:3128","openCollections":["/a"]}""";
        var directory = await LegacyFileAsync(Content);
        var legacy = Path.Join(directory, SettingsStore.LegacyFileName);
        using var disk = new HeldAtSettingsFile(legacy, onRead: whenSettingsFileIs == "read");
        var store = Settings(directory, disk);

        var reading = Task.Run(() => reader == "the GUI's load" ? store.LoadAsync(Token) : store.ReadAsync(Token), Token);
        Assert.Same(disk.Reached, await Task.WhenAny(disk.Reached, reading).WaitAsync(Token));
        Assert.NotNull((await Settings(directory).LoadAsync(Token)).Notice);
        disk.Release();
        var result = await reading;

        Assert.Null(result.Error);
        Assert.Empty(result.Unread);
        Assert.Equal(new AppSettings { KeepFullHistoryBodies = true, ProxyMode = ProxyMode.Always, Proxy = "http://p.test:3128", OpenCollections = ["/a"] }, result.Settings);
        Assert.False(File.Exists(legacy));
    }

    [Fact]
    public async Task The_CLIs_read_takes_an_earlier_settings_file_where_it_is_and_writes_nothing()
    {
        var directory = await LegacyFileAsync("""{"keepFullHistoryBodies":true,"proxy":"http://p.test:3128"}""");
        var legacy = Path.Join(directory, SettingsStore.LegacyFileName);
        var before = await File.ReadAllBytesAsync(legacy, Token);

        var read = await Settings(directory).ReadAsync(Token);

        Assert.Equal(new AppSettings { KeepFullHistoryBodies = true, ProxyMode = ProxyMode.Always, Proxy = "http://p.test:3128" }, read.Settings);
        Assert.Null(read.Error);
        Assert.Null(read.Notice);
        Assert.Equal([legacy], AllFiles(directory));
        Assert.Equal(before, await File.ReadAllBytesAsync(legacy, Token));
    }

    [Fact]
    public async Task The_CLIs_read_of_a_damaged_settings_file_is_the_defaults_and_a_message_and_leaves_the_file()
    {
        var directory = await LegacyFileAsync("{oops");
        var legacy = Path.Join(directory, SettingsStore.LegacyFileName);

        var read = await Settings(directory).ReadAsync(Token);

        Assert.Equal(AppSettings.Default, read.Settings);
        Assert.Equal($"'{legacy}' isn't a settings file INU can read, so the defaults are in use.", read.Error);
        Assert.True(File.Exists(legacy));
    }

    [Fact]
    public async Task A_settings_file_that_cant_be_moved_in_is_used_where_it_is_kept_and_tried_again_next_start()
    {
        var directory = await LegacyFileAsync("""{"keepFullHistoryBodies":true}""");
        var database = Path.Join(directory, HistoryLocation.DatabaseFileName);
        await File.WriteAllTextAsync(database, new string('x', 4096), Token);

        var loaded = await Settings(directory).LoadAsync(Token);

        Assert.True(loaded.Settings.KeepFullHistoryBodies);
        Assert.StartsWith($"couldn't read settings from '{database}': '{database}' isn't a readable history database.", loaded.Error, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Join(directory, SettingsStore.LegacyFileName)));

        // Once the database is moved aside, as the message says, the next start moves the file in.
        File.Delete(database);
        var next = await Settings(directory).LoadAsync(Token);
        Assert.True(next.Settings.KeepFullHistoryBodies);
        Assert.NotNull(next.Notice);
    }

    [Fact]
    public async Task Two_INUs_saving_different_settings_keep_each_others_changes()
    {
        var directory = NewDirectory();
        Assert.Null(await Settings(directory).SaveAsync(new AppSettings { Proxy = "http://p.test:1" }, Token));
        var first = await Settings(directory).LoadAsync(Token);
        var second = await Settings(directory).LoadAsync(Token);

        // One window adds variables and a profile; the other, still holding what it read at start, changes the theme.
        var added = first.Settings with { Variables = Variables, OAuth2Profiles = Profiles };
        var saved = await Settings(directory).SaveAsync(added, first.Baseline, Token);
        Assert.Null(saved.Error);
        Assert.Null((await Settings(directory).SaveAsync(second.Settings with { Theme = ThemePreference.Dark }, second.Baseline, Token)).Error);

        var now = (await Settings(directory).LoadAsync(Token)).Settings;
        Assert.Equal(added with { Theme = ThemePreference.Dark }, now);

        // Saving what's unchanged since writes nothing, so the second window's theme stays.
        Assert.Null((await Settings(directory).SaveAsync(added, saved.Baseline, Token)).Error);
        Assert.Equal(ThemePreference.Dark, (await Settings(directory).LoadAsync(Token)).Settings.Theme);
    }

    [Fact]
    public async Task A_start_that_couldnt_read_the_database_saves_only_the_setting_changed_not_the_defaults_over_the_rest()
    {
        var directory = NewDirectory();
        var stored = new AppSettings { Proxy = "http://p.test:1", ProxyMode = ProxyMode.Always, Variables = Variables, OAuth2Profiles = Profiles };
        Assert.Null(await Settings(directory).SaveAsync(stored, Token));
        var impatient = new SettingsStore(new HistoryStoreOptions { Directory = directory, BusyTimeoutMs = 200 });

        SettingsLoadResult loaded;
        await using (var holder = new SqliteConnection($"Data Source={Path.Join(directory, HistoryLocation.DatabaseFileName)};Pooling=False"))
        {
            // Exclusive locking mode keeps even WAL's readers out while the holder is open.
            await holder.OpenAsync(Token);
            await using var exclusive = holder.CreateCommand();
            exclusive.CommandText = "PRAGMA locking_mode = EXCLUSIVE; BEGIN EXCLUSIVE; SELECT count(*) FROM settings;";
            await exclusive.ExecuteScalarAsync(Token);
            loaded = await impatient.LoadAsync(Token);
        }

        Assert.Equal(AppSettings.Default, loaded.Settings);
        Assert.NotNull(loaded.Error);

        // The lock is gone; the window changes one setting.
        var result = await impatient.SaveAsync(loaded.Settings with { Theme = ThemePreference.Dark }, loaded.Baseline, Token);

        Assert.Null(result.Error);
        Assert.Equal(stored with { Theme = ThemePreference.Dark }, (await Settings(directory).LoadAsync(Token)).Settings);
    }

    [Fact]
    public async Task A_database_locked_past_the_timeout_fails_the_save_with_a_message_and_the_load_with_the_defaults()
    {
        var directory = NewDirectory();
        Assert.Null(await Settings(directory).SaveAsync(new AppSettings { KeepFullHistoryBodies = true }, Token));
        var impatient = new SettingsStore(new HistoryStoreOptions { Directory = directory, BusyTimeoutMs = 200 });

        await using var holder = new SqliteConnection($"Data Source={Path.Join(directory, HistoryLocation.DatabaseFileName)};Pooling=False");
        await holder.OpenAsync(Token);
        await using var hold = holder.BeginTransaction(deferred: false);
        var error = await impatient.SaveAsync(AppSettings.Default, Token);

        Assert.StartsWith($"couldn't save settings to '{Path.Join(directory, HistoryLocation.DatabaseFileName)}': the database stayed locked by another process", error, StringComparison.Ordinal);

        // Readers never wait for a writer (WAL), so the load still sees what was saved.
        Assert.True((await impatient.LoadAsync(Token)).Settings.KeepFullHistoryBodies);
    }

    [Fact]
    public async Task A_database_that_isnt_one_is_the_defaults_and_a_message_on_load_and_a_failure_value_on_save()
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        var database = Path.Join(directory, HistoryLocation.DatabaseFileName);
        await File.WriteAllTextAsync(database, new string('x', 4096), Token);

        var loaded = await Settings(directory).LoadAsync(Token);
        var error = await Settings(directory).SaveAsync(AppSettings.Default, Token);

        Assert.Equal(AppSettings.Default, loaded.Settings);
        Assert.Equal(SettingNames.All, loaded.Unread);
        Assert.Equal($"couldn't read settings from '{database}': '{database}' isn't a readable history database. It may be damaged; move it aside to start a new history. The defaults are in use.", loaded.Error);
        Assert.StartsWith($"couldn't save settings to '{database}': '{database}' isn't a readable history database.", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_database_written_by_a_newer_INU_is_left_alone()
    {
        var directory = NewDirectory();
        Assert.Null(await Settings(directory).SaveAsync(new AppSettings { KeepFullHistoryBodies = true }, Token));
        await using (var connection = new SqliteConnection($"Data Source={Path.Join(directory, HistoryLocation.DatabaseFileName)};Pooling=False"))
        {
            await connection.OpenAsync(Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 99";
            await command.ExecuteNonQueryAsync(Token);
        }

        var loaded = await Settings(directory).LoadAsync(Token);
        var error = await Settings(directory).SaveAsync(AppSettings.Default, Token);

        Assert.Contains("written by a newer version of INU", loaded.Error, StringComparison.Ordinal);
        Assert.Contains("written by a newer version of INU", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_directory_that_cannot_be_created_is_a_failure_value()
    {
        // A regular file where the directory should be, so creating it fails without needing root.
        var parent = NewDirectory();
        Directory.CreateDirectory(parent);
        var blocker = Path.Combine(parent, "file");
        await File.WriteAllTextAsync(blocker, "x", Token);

        var error = await Settings(Path.Combine(blocker, "inu")).SaveAsync(AppSettings.Default, Token);

        Assert.NotNull(error);
        Assert.StartsWith("couldn't save settings", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_saved_while_history_is_written_all_land_and_lose_no_entry()
    {
        var directory = NewDirectory();

        var history = Task.Run(
            async () =>
            {
                for (var i = 0; i < 100; i++)
                {
                    await Store(directory).SaveAsync(Record(url: $"http://api.test/{i}"));
                }
            },
            Token);
        var settings = Task.Run(
            async () =>
            {
                for (var i = 0; i < 100; i++)
                {
                    Assert.Null(await Settings(directory).SaveAsync(new AppSettings { KeepFullHistoryBodies = i % 2 == 0, OpenCollections = [$"/work/{i}"] }, Token));
                }
            },
            Token);
        await Task.WhenAll(history, settings);

        Assert.Equal(100, (await Store(directory).ListAsync()).Count);
        Assert.Equal(new AppSettings { KeepFullHistoryBodies = false, OpenCollections = ["/work/99"] }, (await Settings(directory).LoadAsync(Token)).Settings);
    }

    /// <summary>
    /// The real disk, except that the first time <c>settings.json</c> is looked for (or, with
    /// <paramref name="onRead"/>, read) it holds there until the test releases it, so the test can
    /// have another INU move the file in at exactly that point.
    /// </summary>
    private sealed class HeldAtSettingsFile(string legacy, bool onRead) : IFileSystem, IDisposable
    {
        private readonly PhysicalFileSystem _disk = new();
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _released = new();

        public Task Reached => _reached.Task;

        public void Release() => _released.Set();

        public void Dispose() => _released.Dispose();

        private void HoldOnce(string path, bool reading)
        {
            if (path == legacy && reading == onRead && _reached.TrySetResult())
            {
                // The load runs on the thread pool, so blocking here holds only that load.
                _released.Wait(TimeSpan.FromSeconds(30));
            }
        }

        public void CreateDirectory(string path) => _disk.CreateDirectory(path);

        public bool FileExists(string path)
        {
            HoldOnce(path, reading: false);
            return _disk.FileExists(path);
        }

        public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) =>
            _disk.WriteAllBytesAsync(path, bytes, cancellationToken);

        public Stream CreateFile(string path) => _disk.CreateFile(path);

        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken)
        {
            HoldOnce(path, reading: true);
            return _disk.ReadAllBytesAsync(path, cancellationToken);
        }

        public IReadableFile OpenRead(string path) => _disk.OpenRead(path);

        public ITemporaryFile CreateTemporaryFile(string directory) => _disk.CreateTemporaryFile(directory);

        public IReadOnlyList<string> ListFiles(string directory) => _disk.ListFiles(directory);

        public IReadOnlyList<FileStamp> ListFileStamps(string directory) => _disk.ListFileStamps(directory);

        public IReadOnlyList<string> ListDirectories(string directory) => _disk.ListDirectories(directory);

        public void Move(string source, string destination) => _disk.Move(source, destination);

        public void Replace(string source, string destination) => _disk.Replace(source, destination);

        public void DeleteFile(string path) => _disk.DeleteFile(path);

        public void DeleteEmptyDirectory(string path) => _disk.DeleteEmptyDirectory(path);
    }
}
