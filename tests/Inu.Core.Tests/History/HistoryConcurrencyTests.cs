using System.Diagnostics;
using System.Globalization;
using Inu.Core.History;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.History;

/// <summary>
/// The CLI writing while the GUI reads, and two CLIs writing at once (PLAN, Testing strategy):
/// no lost entries, no busy error reaching the user, and the reader sees rows as they arrive.
/// </summary>
public sealed class HistoryConcurrencyTests
{
    private const int WritesPerProcess = 300;

    [Fact]
    public async Task Two_writer_processes_and_a_reader_process_lose_nothing_and_never_see_a_busy_error()
    {
        // A fresh directory, so the processes also race to create the database.
        var directory = NewDirectory();

        using var reader = Probe("read", directory, (2 * WritesPerProcess).ToString(CultureInfo.InvariantCulture), "60000");
        using var first = Probe("write", directory, "first", WritesPerProcess.ToString(CultureInfo.InvariantCulture));
        using var second = Probe("write", directory, "second", WritesPerProcess.ToString(CultureInfo.InvariantCulture));

        var results = await Task.WhenAll(OutcomeAsync(first), OutcomeAsync(second), OutcomeAsync(reader));

        Assert.All(results, r => Assert.True(r.ExitCode == 0 && r.Stderr.Length == 0, $"exit {r.ExitCode}: {r.Stderr}"));
        var entries = await Store(directory).ListAsync();
        Assert.Equal(2 * WritesPerProcess, entries.Count);
        Assert.Equal(2 * WritesPerProcess, entries.Select(e => e.Id).Distinct().Count());
        foreach (var tag in new[] { "first", "second" })
        {
            var urls = entries.Where(e => e.Url.Contains($"/{tag}/", StringComparison.Ordinal)).Select(e => e.Url).ToHashSet();
            Assert.Equal(Enumerable.Range(0, WritesPerProcess).Select(i => $"http://probe.test/{tag}/{i}").ToHashSet(), urls);
        }

        // The reader watched the count climb while the writers ran, not only the end state.
        var seen = results[2].Stdout.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
        Assert.Contains(seen, count => count > 0 && count < 2 * WritesPerProcess);
    }

    [Fact]
    public async Task Concurrent_saves_from_one_process_all_land()
    {
        var directory = NewDirectory();

        var saves = await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(async () =>
        {
            var store = Store(directory);
            var ids = new List<string>();
            for (var i = 0; i < 25; i++)
            {
                ids.Add(await store.SaveAsync(Record(url: $"http://api.test/{worker}/{i}")));
            }

            return ids;
        })));

        Assert.Equal(200, saves.SelectMany(ids => ids).Distinct().Count());
        Assert.Equal(200, (await Store(directory).ListAsync()).Count);
    }

    [Fact]
    public async Task Pruning_in_another_process_deletes_a_body_file_this_one_holds_open_and_the_open_entry_still_reads()
    {
        // On Windows a file held open can't be deleted unless it was opened sharing delete
        // (decision 69): this is the GUI showing a large entry while an `inu send` prunes it.
        var directory = NewDirectory();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, KeepFullBodies = true });
        var bytes = new byte[9 * 1024 * 1024];
        new Random(69).NextBytes(bytes);
        var id = await store.SaveAsync(Record(responseBody: bytes));
        using var entry = await store.GetAsync(id);
        Assert.Single(BodyFiles(directory));

        using var pruner = Probe("write", directory, "pruner", "1", "1");
        var (exitCode, _, stderr) = await OutcomeAsync(pruner);

        Assert.True(exitCode == 0 && stderr.Length == 0, $"exit {exitCode}: {stderr}");
        Assert.Empty(BodyFiles(directory));
        Assert.True(bytes.AsSpan().SequenceEqual(entry.Exchanges[0].Response!.Body.Content.ReadAll().Span));
    }

    [Fact]
    public async Task Two_INU_processes_starting_at_once_move_an_earlier_settings_file_in_once()
    {
        for (var round = 0; round < 3; round++)
        {
            var directory = NewDirectory();
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                Path.Join(directory, Inu.Core.Settings.SettingsStore.LegacyFileName),
                """{"keepFullHistoryBodies":true,"proxy":"http://p.test:3128","openCollections":["/a","/b"]}""",
                Token);

            using var first = Probe("load-settings", directory);
            using var second = Probe("load-settings", directory);
            var results = await Task.WhenAll(OutcomeAsync(first), OutcomeAsync(second));

            Assert.All(results, r => Assert.True(r.ExitCode == 0 && r.Stderr.Length == 0, $"exit {r.ExitCode}: {r.Stderr}"));
            Assert.Equal(["notice True Always http://p.test:3128 /a|/b", "quiet True Always http://p.test:3128 /a|/b"], results.Select(r => r.Stdout.Trim()).Order(StringComparer.Ordinal));
            Assert.False(File.Exists(Path.Join(directory, Inu.Core.Settings.SettingsStore.LegacyFileName)));
        }
    }

    [Fact]
    public async Task A_CLI_process_writing_history_while_the_GUI_saves_settings_loses_nothing_and_sees_no_busy_error()
    {
        var directory = NewDirectory();

        using var cli = Probe("write", directory, "cli", WritesPerProcess.ToString(CultureInfo.InvariantCulture));
        using var gui = Probe("save-settings", directory, "200");
        var results = await Task.WhenAll(OutcomeAsync(cli), OutcomeAsync(gui));

        Assert.All(results, r => Assert.True(r.ExitCode == 0 && r.Stderr.Length == 0, $"exit {r.ExitCode}: {r.Stderr}"));
        Assert.Equal(WritesPerProcess, (await Store(directory).ListAsync()).Count);
        var settings = await new Inu.Core.Settings.SettingsStore(new HistoryStoreOptions { Directory = directory }).LoadAsync(Token);
        Assert.Null(settings.Error);
        Assert.Equal(["/work/199"], settings.Settings.OpenCollections);
        Assert.False(settings.Settings.KeepFullHistoryBodies);
    }

    /// <summary>M33: a schema the GUI keeps goes into the database <c>inu send</c> writes history to.</summary>
    [Fact]
    public async Task A_CLI_process_writing_history_while_the_GUI_keeps_schemas_loses_neither_and_sees_no_busy_error()
    {
        var directory = NewDirectory();

        using var cli = Probe("write", directory, "cli", WritesPerProcess.ToString(CultureInfo.InvariantCulture));
        using var gui = Probe("keep-schemas", directory, "200");
        var results = await Task.WhenAll(OutcomeAsync(cli), OutcomeAsync(gui));

        Assert.All(results, r => Assert.True(r.ExitCode == 0 && r.Stderr.Length == 0, $"exit {r.ExitCode}: {r.Stderr}"));
        Assert.Equal(WritesPerProcess, (await Store(directory).ListAsync()).Count);
        var schemas = new Inu.Core.GraphQL.GraphQLSchemaStore(new HistoryStoreOptions { Directory = directory });
        for (var i = 0; i < 200; i++)
        {
            var kept = await schemas.GetAsync(Inu.Core.GraphQL.GraphQLSchemaKey.Unscoped($"http://probe.test/graphql/{i}"), Token);
            Assert.True(kept.Schema is not null, $"schema {i}: {kept.Note}");
        }
    }

    private static Process Probe(params string[] args)
    {
        var probe = Path.Combine(AppContext.BaseDirectory, "Inu.HistoryProbe.dll");
        Assert.True(File.Exists(probe), $"Expected the history probe at {probe}.");
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath ? hostPath : "dotnet";
        var start = new ProcessStartInfo(dotnet)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(probe);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        return Process.Start(start)!;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> OutcomeAsync(Process process)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await stdout, await stderr);
    }
}
