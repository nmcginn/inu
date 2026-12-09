using System.Net;
using System.Net.Sockets;
using Inu.Testing;

namespace Inu.Core.Tests.Http;

/// <summary>
/// The loopback server every engine, CLI, and GUI test sends to listens only where it chooses, whatever
/// the machine running the tests has configured. A developer whose shell sets Kestrel endpoints for some
/// other ASP.NET Core service (<c>Kestrel__Endpoints__Http__Url=http://localhost:62453</c>) got every test
/// server binding that fixed port as well: one test project won it, and every other project's tests
/// failed before running. No test may depend on the machine it runs on (CLAUDE.md).
/// </summary>
/// <remarks>
/// Sets process-wide environment variables, so it runs alone, after the parallel tests, where no other
/// server can start while they are set.
/// </remarks>
[CollectionDefinition(nameof(LoopbackServerTests), DisableParallelization = true)]
[Collection(nameof(LoopbackServerTests))]
public sealed class LoopbackServerTests
{
    [Theory]
    [InlineData("Kestrel__Endpoints__{0}__Url")]
    [InlineData("ASPNETCORE_Kestrel__Endpoints__{0}__Url")]
    [InlineData("DOTNET_Kestrel__Endpoints__{0}__Url")]
    public async Task Kestrel_endpoints_set_in_the_environment_neither_stop_the_server_nor_take_its_ports(string variableFormat)
    {
        // Both ports are taken, as they were on the machine this was found on, where the first test
        // process to start held them, so binding either would fail.
        using var heldHttp = Hold();
        using var heldHttps = Hold();
        var heldHttpPort = ((IPEndPoint)heldHttp.LocalEndpoint).Port;
        var heldHttpsPort = ((IPEndPoint)heldHttps.LocalEndpoint).Port;
        var variables = new Dictionary<string, string>
        {
            [string.Format(System.Globalization.CultureInfo.InvariantCulture, variableFormat, "Http")] = $"http://localhost:{heldHttpPort}",
            [string.Format(System.Globalization.CultureInfo.InvariantCulture, variableFormat, "Https")] = $"https://localhost:{heldHttpsPort}",
        };

        LoopbackServer server;
        using (new EnvironmentVariables(variables))
        {
            server = await LoopbackServer.StartAsync();
        }

        await using (server)
        {
            Assert.NotEqual(heldHttpPort, server.HttpPort);
            Assert.NotEqual(heldHttpsPort, server.HttpsPort);

            // The port the server reports is its own, with the raw capture the echo tests compare against.
            var text = (await Send.Async(Send.Request("GET", server.Url("/echo"), ("Host", "x"), ("X-Probe", "1")))).BodyText();
            Assert.Equal("GET /echo HTTP/1.1\r\nHost: x\r\nX-Probe: 1\r\n\r\n", text);
        }
    }

    private static TcpListener Hold()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return listener;
    }

    /// <summary>Sets environment variables for its lifetime, then puts back what was there.</summary>
    private sealed class EnvironmentVariables : IDisposable
    {
        private readonly Dictionary<string, string?> _previous;

        public EnvironmentVariables(Dictionary<string, string> variables)
        {
            _previous = variables.Keys.ToDictionary(name => name, Environment.GetEnvironmentVariable);
            foreach (var (name, value) in variables)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        public void Dispose()
        {
            foreach (var (name, value) in _previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }
}
