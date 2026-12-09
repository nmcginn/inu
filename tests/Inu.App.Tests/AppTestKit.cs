using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using Inu.App.ViewModels;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Settings;
using Inu.Core.Storage;
using Inu.Testing;

[assembly: AssemblyFixture(typeof(Inu.App.Tests.ServerFixture))]

namespace Inu.App.Tests;

/// <summary>One loopback server for the assembly; tests add routes with unique paths.</summary>
public sealed class ServerFixture : IAsyncLifetime
{
    private LoopbackServer? _server;

    public LoopbackServer Server => _server ?? throw new InvalidOperationException("The server hasn't started.");

    public async ValueTask InitializeAsync() => _server = await LoopbackServer.StartAsync();

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        if (Directory.Exists(AppTestKit.Root))
        {
            try
            {
                Directory.Delete(AppTestKit.Root, recursive: true);
            }
            catch (IOException)
            {
                // A watcher still closing; the OS temp directory cleans up after us.
            }
        }
    }
}

/// <summary>Temporary history directories, services over them, and waiting on the UI thread.</summary>
internal static class AppTestKit
{
    public static readonly string Root =
        Path.Combine(Path.GetTempPath(), "inu-app-tests", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

    public static string NewDirectory() => Path.Combine(Root, Guid.NewGuid().ToString("N"));

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// What the real app gets, except that DNS goes to loopback, and history and the temporary
    /// directory a body over 8 MB spills to are fresh directories. The poll interval is the real
    /// one unless a test says otherwise.
    /// </summary>
    public static AppServices Services(string? directory = null, Func<HistoryStoreOptions, HistoryStoreOptions>? history = null, IFileSystem? spillFiles = null)
    {
        directory ??= NewDirectory();
        var options = new HistoryStoreOptions { Directory = directory };
        var spill = SpillSettings.ForTempDirectory(Path.Join(directory, "tmp"), spillFiles ?? new PhysicalFileSystem());
        return new AppServices
        {
            Engine = new RequestEngine(FakeHostResolver.Loopback(), TimeProvider.System, spill),
            Spill = spill,
            Time = TimeProvider.System,
            History = history is null ? options : history(options),
            Settings = new SettingsStore(directory, new PhysicalFileSystem()),
            // No proxy variables: the machine's own proxy must never decide where a loopback request goes.
            Environment = _ => null,
        };
    }

    public static HistoryStore Store(AppServices services) => new(services.History!);

    /// <summary>Yields to the dispatcher until <paramref name="condition"/> holds, failing after <paramref name="timeoutMs"/>.</summary>
    public static async Task<TimeSpan> WaitUntilAsync(Func<bool> condition, int timeoutMs = 10_000, string? because = null)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeoutMs)
            {
                Assert.Fail($"Timed out after {timeoutMs} ms waiting for {because ?? "the condition"}.");
            }

            await Task.Delay(5, Token);
            Dispatcher.UIThread.RunJobs();
        }

        return clock.Elapsed;
    }

    /// <summary>Sends the tab and waits for it to finish, history save included.</summary>
    public static async Task SendAsync(this RequestTabViewModel tab)
    {
        await tab.SendCommand.ExecuteAsync(null);
        Assert.False(tab.IsSending);
    }
}

/// <summary>Finding named controls inside templates, whose names the window's own scope doesn't hold.</summary>
internal static class Controls
{
    public static T Named<T>(this Avalonia.Visual root, string name)
        where T : Avalonia.Visual =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<T>().FirstOrDefault(c => (c as Avalonia.StyledElement)?.Name == name)
        ?? throw new Xunit.Sdk.XunitException($"No {typeof(T).Name} named {name} is on screen.");
}
