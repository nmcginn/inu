using System.Diagnostics;
using System.Text;
using Inu.Core;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// The in-process tests cover CliApp; these cover the real Main and its console wiring
/// (stdout, stdin, signals) by launching the built inu.dll as a separate process.
/// </summary>
public sealed class BuiltBinaryTests(ServerFixture fixture)
{
    [Fact]
    public async Task The_built_inu_prints_its_version_to_stdout_and_exits_0()
    {
        var (exitCode, stdout, stderr) = await RunInuAsync("--version");

        Assert.Equal(0, exitCode);
        Assert.Equal(Encoding.UTF8.GetBytes($"inu {ProductInfo.Version}\n"), stdout);
        Assert.Empty(stderr);
    }

    [Fact]
    public async Task The_built_inu_exits_1_on_an_unknown_command()
    {
        var (exitCode, stdout, stderr) = await RunInuAsync("frobnicate");

        Assert.Equal(1, exitCode);
        Assert.Empty(stdout);
        Assert.Contains("unknown command 'frobnicate'", Encoding.UTF8.GetString(stderr), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_built_inu_pipes_a_binary_body_to_stdout_byte_for_byte()
    {
        byte[] body = [0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF, 0x0D, 0x0A, 0x1A, 0x00];
        fixture.Server.RouteBytes("/built/binary", body, ("Content-Type", "image/png"));

        var (exitCode, stdout, stderr) = await RunInuAsync("send", fixture.Server.Url("/built/binary"));

        Assert.Equal(0, exitCode);
        Assert.Equal(body, stdout);
        Assert.Empty(stderr);
    }

    [Fact]
    public async Task The_built_inu_reads_a_body_from_stdin()
    {
        var (exitCode, stdout, _) = await RunInuAsync("from stdin\r\n"u8.ToArray(), "send", "--data-binary", "@-", fixture.Server.Url("/echo"));

        Assert.Equal(0, exitCode);
        Assert.EndsWith("Content-Length: 12\r\nContent-Type: application/x-www-form-urlencoded\r\n\r\nfrom stdin\r\n", Encoding.UTF8.GetString(stdout), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_built_inu_pipes_a_200_MB_body_byte_for_byte_with_its_memory_barely_moving()
    {
        // M19's acceptance, on the real process: its peak memory with a 200 MB body is compared
        // with a 10-byte one, so the runtime's own footprint cancels out.
        const int part = 1024 * 1024;
        var pattern = System.Security.Cryptography.RandomNumberGenerator.GetBytes(part);
        fixture.Server.Route("/built/200mb", async context =>
        {
            context.Response.ContentType = "application/octet-stream";
            context.Response.ContentLength = 200L * part;
            for (var i = 0; i < 200; i++)
            {
                await context.Response.Body.WriteAsync(pattern, context.RequestAborted);
            }
        });
        fixture.Server.RouteBytes("/built/10b", "ten bytes!"u8.ToArray());

        var (smallExit, smallPeak, _) = await RunMeasuredAsync(fixture.Server.Url("/built/10b"));
        var (largeExit, largePeak, hash) = await RunMeasuredAsync(fixture.Server.Url("/built/200mb"));

        Assert.Equal((0, 0), (smallExit, largeExit));
        using var expected = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        for (var i = 0; i < 200; i++)
        {
            expected.AppendData(pattern);
        }

        Assert.Equal(Convert.ToHexStringLower(expected.GetHashAndReset()), hash);
        // 8 MB held before spilling, plus read and copy buffers; holding the body would be 200 MB more.
        Assert.True(largePeak - smallPeak < 40L * 1024 * 1024, $"peak working set {smallPeak / (1024 * 1024)} MB for 10 bytes, {largePeak / (1024 * 1024)} MB for 200 MB");
    }

    /// <summary>Runs the built inu, hashing what it writes to stdout and watching its peak working set until it exits.</summary>
    private static async Task<(int ExitCode, long PeakBytes, string Sha256)> RunMeasuredAsync(string url)
    {
        using var process = Process.Start(StartInfo("send", url))!;
        process.StandardInput.Close();
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var hashing = Task.Run(
            async () =>
            {
                using var sha = System.Security.Cryptography.SHA256.Create();
                var digest = await sha.ComputeHashAsync(process.StandardOutput.BaseStream, TestContext.Current.CancellationToken);
                return Convert.ToHexStringLower(digest);
            },
            TestContext.Current.CancellationToken);

        long peak = 0;
        while (!process.HasExited)
        {
            try
            {
                process.Refresh();
                peak = Math.Max(peak, process.PeakWorkingSet64);
            }
            catch (InvalidOperationException)
            {
                // It exited between the check and the read.
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.Equal("", await stderr);
        return (process.ExitCode, peak, await hashing);
    }

    [Fact]
    public async Task A_reader_that_stops_early_ends_the_built_inu_quietly_with_exit_0()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "This is the Unix console stream's EPIPE handling.");
        var body = BodyOutputTests.LargeJson(4 * 1024 * 1024);
        fixture.Server.RouteBytes("/built/large", body, ("Content-Type", "application/json"));

        // As in `inu send … | head -c 10`: read a little, then close the pipe.
        using var process = Process.Start(StartInfo("send", fixture.Server.Url("/built/large")))!;
        process.StandardInput.Close();
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var first = new byte[10];
        await process.StandardOutput.BaseStream.ReadExactlyAsync(first, TestContext.Current.CancellationToken);
        process.StandardOutput.Close();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(body[..10], first);
        Assert.Equal(0, process.ExitCode);
        Assert.Equal("", await stderr);
    }

    [Fact]
    public async Task Ctrl_C_mid_request_makes_the_built_inu_exit_130()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Sending SIGINT to one process needs kill(1); Windows has no equivalent for a child without a console.");

        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Server.Route("/built/hang", async context =>
        {
            arrived.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        });

        using var process = Process.Start(StartInfo("send", fixture.Server.Url("/built/hang")))!;
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        var clock = Stopwatch.StartNew();
        using (var kill = Process.Start("kill", ["-INT", process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]))
        {
            await kill.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        clock.Stop();
        await stdout;

        Assert.Equal(130, process.ExitCode);
        Assert.Equal("", await stderr);
        Timings.Check(CiBudgets.CtrlCToExit, clock.Elapsed);
    }

    [Fact]
    public async Task A_killed_inu_leaves_no_temporary_body_file_behind()
    {
        // Decision 70: unlinked at once on macOS and Linux, delete-on-close on Windows, so even a
        // kill, which runs none of inu's own clean-up, leaves nothing.
        fixture.Server.Route("/built/killed", async context =>
        {
            var part = new byte[1024 * 1024];
            for (var i = 0; i < 9; i++)
            {
                await context.Response.Body.WriteAsync(part, context.RequestAborted);
            }

            await context.Response.Body.FlushAsync(context.RequestAborted);
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        });
        var home = TempDirectory.CreateEmpty();
        var spillDirectory = Path.Join(TempOf(home), "inu");

        using var process = Process.Start(StartInfoWithHome(home, "send", "-o", Path.Join(home, "out.bin"), fixture.Server.Url("/built/killed")))!;
        process.StandardInput.Close();
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        // Only Windows shows the file by name while it is open; elsewhere the open handle is the
        // only way to it, so the test waits for the process to hold one. On Linux it waits for the
        // file to be unlinked too: a kill in the microseconds between creating it and unlinking it
        // can leave it, as decision 70 says, for the next send's sweep. That window isn't what this tests.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!HoldsBodyFile(process, spillDirectory))
        {
            Assert.True(DateTime.UtcNow < deadline, "inu never opened a temporary body file.");
            Assert.False(process.HasExited, $"inu exited {(process.HasExited ? process.ExitCode : 0)} before the body spilled: {(process.HasExited ? await stderr : "")}");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        process.Kill();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        await AssertEmptiesAsync(spillDirectory);
    }

    /// <summary>
    /// Waits up to 5 seconds for <paramref name="directory"/> to have no files. Windows deletes a
    /// delete-on-close file when the last handle to it closes, and a virus scanner may hold one for
    /// a moment after inu's are gone; a file still there after that was left behind.
    /// </summary>
    internal static async Task AssertEmptiesAsync(string directory)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Directory.EnumerateFiles(directory).Any() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        var left = Directory.EnumerateFiles(directory).Select(Path.GetFileName).ToList();
        Assert.True(left.Count == 0, $"Left behind in {directory}: {string.Join(", ", left)}");
    }

    /// <summary>
    /// Whether the process has a temporary body file open: by name on Windows, through /proc on
    /// Linux (and already unlinked, which /proc says as "(deleted)"), by the folder alone on macOS.
    /// </summary>
    private static bool HoldsBodyFile(Process process, string spillDirectory)
    {
        if (OperatingSystem.IsWindows())
        {
            return Directory.Exists(spillDirectory) && Directory.EnumerateFiles(spillDirectory, "*.inu-body").Any();
        }

        if (OperatingSystem.IsLinux())
        {
            try
            {
                return Directory.EnumerateFileSystemEntries($"/proc/{process.Id}/fd")
                    .Select(fd => new FileInfo(fd).LinkTarget)
                    .Any(target => target?.EndsWith(".inu-body (deleted)", StringComparison.Ordinal) == true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        // macOS has no /proc; the folder is made just before the first file.
        return Directory.Exists(spillDirectory);
    }

    [Fact]
    public async Task Two_built_inu_processes_sending_at_once_while_a_third_lists_lose_no_history_and_print_no_busy_error()
    {
        const int SendsEach = 12;
        var home = TempDirectory.CreateEmpty();
        fixture.Server.RouteBytes("/built/history", "ok"u8.ToArray());

        async Task<List<string>> SendLoopAsync(string tag)
        {
            var problems = new List<string>();
            for (var i = 0; i < SendsEach; i++)
            {
                var (exitCode, stdout, stderr) = await RunInuWithHomeAsync(home, "send", fixture.Server.Url($"/built/history?{tag}={i}"));
                if (exitCode != 0 || Encoding.UTF8.GetString(stdout) != "ok" || stderr.Length > 0)
                {
                    problems.Add($"{tag} {i}: exit {exitCode}, stderr {Encoding.UTF8.GetString(stderr)}");
                }
            }

            return problems;
        }

        async Task<List<string>> ListLoopAsync(Task writers)
        {
            var problems = new List<string>();
            while (!writers.IsCompleted)
            {
                var (exitCode, _, stderr) = await RunInuWithHomeAsync(home, "history", "--all");
                if (exitCode != 0 || stderr.Length > 0)
                {
                    problems.Add($"history: exit {exitCode}, stderr {Encoding.UTF8.GetString(stderr)}");
                }
            }

            return problems;
        }

        var writers = Task.WhenAll(SendLoopAsync("a"), SendLoopAsync("b"));
        var reader = ListLoopAsync(writers);
        var problems = (await writers).SelectMany(p => p).Concat(await reader).ToList();

        Assert.Empty(problems);
        var (_, listed, _) = await RunInuWithHomeAsync(home, "history", "--all");
        var urls = Encoding.UTF8.GetString(listed).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')[^1]).ToHashSet();
        Assert.Equal(2 * SendsEach, urls.Count);
        Assert.Contains(fixture.Server.Url($"/built/history?b={SendsEach - 1}"), urls);
    }

    [Fact]
    public async Task A_missing_SQLite_library_costs_a_warning_not_the_response()
    {
        // A copy of inu without the native library beside it (and without the deps file that
        // would point at the test's own copy): what a half-copied install looks like.
        var install = TempDirectory.CreateEmpty();
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory)
            .Where(f => Path.GetFileName(f) is "inu.dll" or "inu.runtimeconfig.json" or "Inu.Core.dll"
                || Path.GetFileName(f).StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal)
                || Path.GetFileName(f).StartsWith("SQLitePCLRaw", StringComparison.Ordinal)))
        {
            File.Copy(file, Path.Join(install, Path.GetFileName(file)));
        }

        fixture.Server.RouteBytes("/built/nolib", "still here"u8.ToArray());
        var start = StartInfo("send", fixture.Server.Url("/built/nolib"));
        start.ArgumentList[1] = Path.Join(install, "inu.dll");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);

        Assert.Equal(0, process.ExitCode);
        Assert.Equal("still here", await stdout);
        var warning = await stderr;
        Assert.StartsWith("inu: warning: this request wasn't saved to history: ", warning, StringComparison.Ordinal);
        Assert.Contains("(e_sqlite3) couldn't be loaded. The installation looks incomplete; reinstalling INU should fix it.", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", warning, StringComparison.Ordinal);
    }

    private static Task<(int ExitCode, byte[] Stdout, byte[] Stderr)> RunInuAsync(params string[] args) => RunInuAsync([], args);

    private static async Task<(int ExitCode, byte[] Stdout, byte[] Stderr)> RunInuWithHomeAsync(string home, params string[] args)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var process = Process.Start(StartInfoWithHome(home, args))!;
        process.StandardInput.Close();
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        await Task.WhenAll(
            process.StandardOutput.BaseStream.CopyToAsync(stdout, timeout.Token),
            process.StandardError.BaseStream.CopyToAsync(stderr, timeout.Token),
            process.WaitForExitAsync(timeout.Token));
        return (process.ExitCode, stdout.ToArray(), stderr.ToArray());
    }

    private static async Task<(int ExitCode, byte[] Stdout, byte[] Stderr)> RunInuAsync(byte[] stdin, params string[] args)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var process = Process.Start(StartInfo(args))!;
        await process.StandardInput.BaseStream.WriteAsync(stdin, timeout.Token);
        process.StandardInput.Close();
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        await Task.WhenAll(
            process.StandardOutput.BaseStream.CopyToAsync(stdout, timeout.Token),
            process.StandardError.BaseStream.CopyToAsync(stderr, timeout.Token),
            process.WaitForExitAsync(timeout.Token));
        return (process.ExitCode, stdout.ToArray(), stderr.ToArray());
    }

    private static ProcessStartInfo StartInfo(params string[] args) => StartInfoWithHome(TempDirectory.CreateEmpty(), args);

    /// <summary>The temporary directory <see cref="StartInfoWithHome"/> gives inu: its body files go in <c>inu</c> inside it.</summary>
    internal static string TempOf(string home) => Path.Join(home, "temp");

    /// <summary>
    /// The built inu with its data directory pointed at <paramref name="home"/> on every platform
    /// (XDG_DATA_HOME on Linux, HOME on macOS, LOCALAPPDATA on Windows), so its history lands
    /// in a test directory and never in the real one.
    /// </summary>
    internal static ProcessStartInfo StartInfoWithHome(string home, params string[] args)
    {
        var inuDll = Path.Combine(AppContext.BaseDirectory, "inu.dll");
        Assert.True(File.Exists(inuDll), $"Expected the built CLI at {inuDll}.");

        // `dotnet test` sets DOTNET_HOST_PATH to the dotnet it is running under.
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath
            ? hostPath
            : "dotnet";

        var start = new ProcessStartInfo(dotnet)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.Environment["XDG_DATA_HOME"] = home;
        start.Environment["HOME"] = home;
        start.Environment["LOCALAPPDATA"] = home;
        // A body over 8 MB spills to the temporary directory (decision 70): a test one, never the
        // real one, and not home itself, where Windows's case-blind INU (history) and inu
        // (temporary files) would be one folder.
        var temp = TempOf(home);
        Directory.CreateDirectory(temp);
        start.Environment["TMPDIR"] = temp;
        start.Environment["TEMP"] = temp;
        start.Environment["TMP"] = temp;
        start.Environment.Remove("INU_NO_HISTORY");
        // JIT-compiled as the test host is, with no unoptimised first tier, so timings are the
        // same run to run (decision 89).
        start.Environment["DOTNET_TieredCompilation"] = "0";

        // The machine's proxy variables would send these loopback requests somewhere else, or
        // nowhere, depending on who runs the tests (decision 56).
        foreach (var name in new[] { "http_proxy", "https_proxy", "HTTPS_PROXY", "all_proxy", "ALL_PROXY", "no_proxy", "NO_PROXY" })
        {
            start.Environment.Remove(name);
        }

        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(inuDll);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        return start;
    }
}
