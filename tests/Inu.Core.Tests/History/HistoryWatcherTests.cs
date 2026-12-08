using Inu.Core.History;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.History;

/// <summary>The GUI's change check (decision 11): reload when another connection committed, and only then.</summary>
public sealed class HistoryWatcherTests
{
    [Fact]
    public async Task The_first_poll_reports_a_change_so_the_caller_loads_once_even_with_no_history_yet()
    {
        await using var watcher = Store(NewDirectory()).Watch();

        var first = await watcher.PollAsync(Token);
        var second = await watcher.PollAsync(Token);

        Assert.True(first.Succeeded, first.Error);
        Assert.True(first.Changed);
        Assert.False(second.Changed);
    }

    [Fact]
    public async Task A_save_through_another_store_is_seen_once_and_quiet_polls_report_nothing()
    {
        var directory = NewDirectory();
        await Store(directory).SaveAsync(Record());
        await using var watcher = Store(directory).Watch();
        Assert.True((await watcher.PollAsync(Token)).Changed);
        Assert.False((await watcher.PollAsync(Token)).Changed);

        await Store(directory).SaveAsync(Record(url: "http://api.test/second"));

        Assert.True((await watcher.PollAsync(Token)).Changed);
        Assert.False((await watcher.PollAsync(Token)).Changed);
    }

    [Fact]
    public async Task A_store_created_after_the_watcher_started_is_reported_when_it_appears()
    {
        var directory = NewDirectory();
        await using var watcher = Store(directory).Watch();
        Assert.True((await watcher.PollAsync(Token)).Changed);
        Assert.False((await watcher.PollAsync(Token)).Changed);

        await Store(directory).SaveAsync(Record());

        Assert.True((await watcher.PollAsync(Token)).Changed);
        Assert.False((await watcher.PollAsync(Token)).Changed);
    }

    [Fact]
    public async Task A_database_that_isnt_one_is_a_failure_value_and_the_watcher_tries_again_next_time()
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        var database = Path.Combine(directory, HistoryLocation.DatabaseFileName);
        await File.WriteAllTextAsync(database, "not a database, just text that is long enough to be read as a header", Token);
        await using var watcher = Store(directory).Watch();

        var broken = await watcher.PollAsync(Token);

        Assert.False(broken.Succeeded);
        Assert.False(broken.Changed);
        Assert.Contains(directory, broken.Error, StringComparison.Ordinal);

        File.Delete(database);
        await Store(directory).SaveAsync(Record());
        var mended = await watcher.PollAsync(Token);
        Assert.True(mended.Succeeded, mended.Error);
        Assert.True(mended.Changed);
    }

    [Fact]
    public async Task A_disposed_watcher_releases_the_database_file()
    {
        var directory = NewDirectory();
        await Store(directory).SaveAsync(Record());
        var watcher = Store(directory).Watch();
        await watcher.PollAsync(Token);

        await watcher.DisposeAsync();

        // Windows can't delete a file another handle has open; everywhere else this checks the
        // watcher doesn't throw on use after dispose instead of silently reopening.
        Directory.Delete(directory, recursive: true);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => watcher.PollAsync(Token));
    }
}
