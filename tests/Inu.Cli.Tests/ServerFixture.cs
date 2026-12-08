using Inu.Testing;

[assembly: AssemblyFixture(typeof(Inu.Cli.Tests.ServerFixture))]

namespace Inu.Cli.Tests;

/// <summary>One loopback Kestrel server for the whole test assembly; tests add their own routes with unique paths.</summary>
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

        if (Directory.Exists(TempDirectory.Root))
        {
            Directory.Delete(TempDirectory.Root, recursive: true);
        }
    }
}
