using System.Diagnostics;

namespace Inu.Cli.Tests;

// TEMPORARY diagnostic for CI on Windows; removed before review.
public sealed class DiagCancelTimingTests(ServerFixture fixture)
{
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 2)]
    [InlineData(true, 3)]
    [InlineData(false, 3)]
    public async Task Diag_cancel_timing(bool saves, int round)
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var path = "/diag/hang/" + Guid.NewGuid().ToString("N");
        fixture.Server.Route(path, async context =>
        {
            arrived.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        });
        using var ctrlC = new CancellationTokenSource();
        var cli = saves ? new Cli() : new Cli { Environment = new Dictionary<string, string> { ["INU_NO_HISTORY"] = "1" } };
        var running = cli.RunAsync(ctrlC.Token, "send", fixture.Server.Url(path));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var clock = Stopwatch.StartNew();
        await ctrlC.CancelAsync();
        var run = await running;
        Assert.Skip($"DIAG round={round} saves={saves} exit={run.ExitCode} ms={clock.ElapsedMilliseconds}");
    }
}
