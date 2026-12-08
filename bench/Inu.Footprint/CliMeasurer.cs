using System.Diagnostics;

namespace Inu.Footprint;

/// <summary>
/// PLAN §4.9's CLI numbers: the executable's size, and the wall time of a whole `inu send` to a
/// loopback server (start, send, history write, exit), measured from the moment the process is
/// started until it has exited, the way a shell would see it.
/// </summary>
internal sealed class CliMeasurer(string inu, string home, int runs)
{
    public async Task MeasureAsync(string url, byte[] expectedBody, FootprintReport report, CancellationToken cancellationToken)
    {
        report.Metrics["cli.binaryBytes"] = Runner.FileBytes(inu);
        report.Metrics["cli.installBytes"] = Runner.DirectoryBytes(Path.GetDirectoryName(inu)!);

        // The very first run pays for the disk cache and, on macOS, the first-launch checks; it is
        // reported but not part of the median.
        var first = await SendOnceAsync(url, expectedBody, save: true, cancellationToken);
        for (var i = 0; i < 3; i++)
        {
            await SendOnceAsync(url, expectedBody, save: true, cancellationToken);
        }

        // Alternated, so a slow moment on the machine lands on both.
        var saving = new List<double>();
        var notSaving = new List<double>();
        for (var i = 0; i < runs; i++)
        {
            saving.Add(await SendOnceAsync(url, expectedBody, save: true, cancellationToken));
            notSaving.Add(await SendOnceAsync(url, expectedBody, save: false, cancellationToken));
        }

        report.Metrics["cli.coldSendMs"] = Runner.Median(saving);
        report.Metrics["cli.coldSendNoSaveMs"] = Runner.Median(notSaving);
        report.Samples["cli.firstSendMs"] = [first];
        report.Samples["cli.coldSendMs"] = [.. saving];
        report.Samples["cli.coldSendNoSaveMs"] = [.. notSaving];
    }

    private async Task<double> SendOnceAsync(string url, byte[] expectedBody, bool save, CancellationToken cancellationToken)
    {
        string[] args = save ? ["send", url] : ["send", "--no-save", url];
        var start = Runner.StartInfo(inu, home, args);
        var clock = Stopwatch.StartNew();
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"couldn't start {inu}");
        process.StandardInput.Close();
        using var stdout = new MemoryStream();
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.StandardOutput.BaseStream.CopyToAsync(stdout, cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        clock.Stop();

        // A fast wrong answer isn't a measurement.
        if (process.ExitCode != 0 || !stdout.ToArray().AsSpan().SequenceEqual(expectedBody) || (await stderr).Length > 0)
        {
            throw new InvalidOperationException($"`inu {string.Join(' ', args)}` exited {process.ExitCode} with stderr: {await stderr}");
        }

        return clock.Elapsed.TotalMilliseconds;
    }
}
