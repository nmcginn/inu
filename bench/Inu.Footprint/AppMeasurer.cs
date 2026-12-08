using System.Diagnostics;

namespace Inu.Footprint;

/// <summary>
/// PLAN §4.9's GUI numbers, read from outside the real app: launch to interactive window, the idle
/// working set with one empty tab, a 20 MB minified JSON response from send to preview, and the
/// working set once it is shown. INU's <c>--footprint</c> switch only says when it is ready and when
/// the response is on screen, and sends when told (decision 73); the clock and the memory readings
/// are the harness's own.
/// </summary>
internal sealed class AppMeasurer(string app, string home, int launches)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    public async Task MeasureAsync(string twentyMbUrl, FootprintReport report, CancellationToken cancellationToken)
    {
        report.Metrics["app.binaryBytes"] = Runner.FileBytes(app);

        var starts = new List<double>();
        double first = 0;
        for (var i = 0; i <= launches; i++)
        {
            await using var session = await AppSession.LaunchAsync(app, home, cancellationToken);
            if (i == 0)
            {
                // The first launch pays for the disk cache and first-launch checks; reported, not in the median.
                first = session.ReadyMs;
            }
            else
            {
                starts.Add(session.ReadyMs);
            }

            if (i < launches)
            {
                await session.QuitAsync(cancellationToken);
                continue;
            }

            // The last launch stays up for the memory readings. Idle means settled: history has
            // loaded and the sidebar has polled a few times (PLAN §4.4).
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            var idle = await session.SampleWorkingSetAsync(cancellationToken);

            var clock = Stopwatch.StartNew();
            await session.SendAsync(twentyMbUrl, cancellationToken);
            await session.WaitForAsync("shown", cancellationToken);
            report.Metrics["app.twentyMbShownMs"] = clock.Elapsed.TotalMilliseconds;

            // The rest of the preview's lines load in slices after the first are on screen (decision 68).
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            var loaded = await session.SampleWorkingSetAsync(cancellationToken);

            report.Metrics["app.idleWorkingSetBytes"] = Runner.Median(idle);
            report.Metrics["app.twentyMbWorkingSetBytes"] = Runner.Median(loaded);
            report.Samples["app.idleWorkingSetBytes"] = [.. idle];
            report.Samples["app.twentyMbWorkingSetBytes"] = [.. loaded];
            if (session.PeakWorkingSet() is > 0 and var peak)
            {
                report.Samples["app.peakWorkingSetBytes"] = [peak];
            }

            await session.QuitAsync(cancellationToken);
        }

        report.Metrics["app.coldStartMs"] = Runner.Median(starts);
        report.Samples["app.coldStartMs"] = [.. starts];
        report.Samples["app.firstStartMs"] = [first];
    }

    /// <summary>One running INU, spoken to over its stdin and stdout.</summary>
    private sealed class AppSession : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly StringWriter _stderr = new();
        private readonly Task _stderrPump;

        private AppSession(Process process)
        {
            _process = process;
            _stderrPump = Task.Run(async () =>
            {
                while (await process.StandardError.ReadLineAsync() is { } line)
                {
                    lock (_stderr)
                    {
                        _stderr.WriteLine(line);
                    }
                }
            });
        }

        public double ReadyMs { get; private set; }

        public static async Task<AppSession> LaunchAsync(string app, string home, CancellationToken cancellationToken)
        {
            var clock = Stopwatch.StartNew();
            var process = Process.Start(Runner.StartInfo(app, home, ["--footprint"])) ?? throw new InvalidOperationException($"couldn't start {app}");
            var session = new AppSession(process);
            await session.WaitForAsync("ready", cancellationToken);
            session.ReadyMs = clock.Elapsed.TotalMilliseconds;
            return session;
        }

        public async Task WaitForAsync(string expected, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Patience);
            string? line;
            try
            {
                line = await _process.StandardOutput.ReadLineAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                line = null;
            }

            if (line != expected)
            {
                throw new InvalidOperationException($"INU said '{line ?? "nothing"}' where '{expected}' was expected{(_process.HasExited ? $" and exited {_process.ExitCode}" : "")}. Its stderr:\n{Stderr}");
            }
        }

        public async Task SendAsync(string url, CancellationToken cancellationToken)
        {
            await _process.StandardInput.WriteLineAsync($"send {url}".AsMemory(), cancellationToken);
            await _process.StandardInput.FlushAsync(cancellationToken);
        }

        /// <summary>Ten readings over two seconds: the working set moves as the GC and the renderer work.</summary>
        public async Task<List<double>> SampleWorkingSetAsync(CancellationToken cancellationToken)
        {
            var samples = new List<double>();
            for (var i = 0; i < 10; i++)
            {
                _process.Refresh();
                samples.Add(_process.WorkingSet64);
                await Task.Delay(200, cancellationToken);
            }

            return samples;
        }

        /// <summary>The peak working set where the OS keeps one (Windows and Linux); 0 elsewhere.</summary>
        public double PeakWorkingSet()
        {
            _process.Refresh();
            return _process.PeakWorkingSet64;
        }

        public async Task QuitAsync(CancellationToken cancellationToken)
        {
            await _process.StandardInput.WriteLineAsync("quit".AsMemory(), cancellationToken);
            await _process.StandardInput.FlushAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await _process.WaitForExitAsync(timeout.Token);
            if (_process.ExitCode != 0)
            {
                throw new InvalidOperationException($"INU exited {_process.ExitCode} when asked to quit. Its stderr:\n{Stderr}");
            }
        }

        private string Stderr
        {
            get
            {
                lock (_stderr)
                {
                    return _stderr.ToString();
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync();
            }

            await _stderrPump;
            _process.Dispose();
            _stderr.Dispose();
        }
    }
}
