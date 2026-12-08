using Inu.Core.Http;
using Inu.Testing;

namespace Inu.Core.Tests.Http;

/// <summary>
/// M19's first acceptance criterion, at the engine: a 200 MB response never has more than 8 MB of
/// it in memory at once. Measured as everything the process allocated during the send, which bounds
/// the peak from above; run alone, so no other test's allocations count. Without spilling, holding
/// the body alone would allocate over 200 MB.
/// </summary>
[CollectionDefinition(nameof(SpillMemoryTests), DisableParallelization = true)]
[Collection(nameof(SpillMemoryTests))]
public sealed class SpillMemoryTests : IDisposable
{
    private const long TwoHundredMegabytes = 200L * 1024 * 1024;

    private readonly string _directory = Path.Join(Path.GetTempPath(), "inu-spill-memory", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("length")]
    [InlineData("chunked")]
    public async Task A_200_MB_response_is_received_whole_with_no_more_than_8_MB_of_it_in_memory(string framing)
    {
        var files = new CountingFileSystem();
        var engine = new RequestEngine(FakeHostResolver.Loopback(), TimeProvider.System, new SpillSettings(_directory, files));
        await using var server = BodyServer.Start();
        var request = new RequestSpec("GET", server.Url($"/{framing}/{TwoHundredMegabytes}"), [new("Host", "x")]);
        // Everything the first send compiles and warms up stays out of the measurement.
        using (await engine.SendAsync(new RequestSpec("GET", server.Url("/length/10"), [new("Host", "x")]), SendOptions.Default, TestContext.Current.CancellationToken))
        {
        }

        var before = GC.GetTotalAllocatedBytes(precise: true);
        using var result = await engine.SendAsync(request, SendOptions.Default, TestContext.Current.CancellationToken);
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(TwoHundredMegabytes, result.Response!.Body.Length);
        Assert.True(result.Response.Body.IsInFile);
        // Over the whole send: a chunked body's first 8 MB in 64 KB segments before it spills, plus
        // read buffers and the server's share of this process; a Content-Length over 8 MB goes
        // straight to the file. Holding the body in a growing buffer, as before M19, allocates over 400 MB.
        Assert.True(allocated < 16L * 1024 * 1024, $"allocated {allocated / (1024 * 1024)} MB while receiving 200 MB");
        Assert.Equal(BodyServer.Hash(TwoHundredMegabytes), SpillTests.Sha256(result.Response.Body));
    }
}
