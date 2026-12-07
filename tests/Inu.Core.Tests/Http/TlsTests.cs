using System.Net;
using Inu.Core.Http;
using Inu.Testing;

namespace Inu.Core.Tests.Http;

/// <summary>Invalid certificates are rejected by default; accepting them is an explicit opt-in.</summary>
public sealed class TlsTests(ServerFixture fixture)
{
    private LoopbackServer Server => fixture.Server;

    private string Host => $"localhost:{Server.HttpsPort}";

    [Fact]
    public async Task A_self_signed_certificate_is_rejected_by_default_with_a_message_that_names_the_opt_in()
    {
        var result = await Send.Async(Send.Request("GET", Server.HttpsUrl("/echo"), ("Host", Host)));

        Assert.Equal(SendOutcome.TlsFailed, result.Outcome);
        Assert.Contains("isn't trusted", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("'localhost'", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("-k", result.ErrorMessage, StringComparison.Ordinal);
        Assert.True(result.Exchanges.Single().RequestHead.IsEmpty, "Nothing is written before the certificate is accepted.");
    }

    [Fact]
    public async Task With_the_opt_in_the_request_goes_out_over_TLS_exactly_as_written()
    {
        var result = await Send.Async(
            Send.Request("GET", Server.HttpsUrl("/echo"), ("Host", Host), ("x-case", "Kept"), ("X-Case", "twice")),
            new SendOptions { AllowInvalidCertificates = true });

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Host}\r\nx-case: Kept\r\nX-Case: twice\r\n\r\n", result.BodyText());
        Assert.NotNull(result.Exchanges.Single().Timings.Tls);
    }

    [Fact]
    public async Task A_certificate_for_another_name_is_reported_as_a_name_mismatch()
    {
        var resolver = FakeHostResolver.Loopback("wrong-name.test");
        var url = $"https://wrong-name.test:{Server.HttpsPort}/echo";

        var result = await Send.Async(Send.Request("GET", url, ("Host", "wrong-name.test")), resolver: resolver);

        Assert.Equal(SendOutcome.TlsFailed, result.Outcome);
        Assert.Contains("different host name", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_IP_literal_is_checked_against_the_certificate_IP_names()
    {
        var url = $"https://127.0.0.1:{Server.HttpsPort}/echo";

        var result = await Send.Async(
            Send.Request("GET", url, ("Host", $"127.0.0.1:{Server.HttpsPort}")),
            new SendOptions { AllowInvalidCertificates = true });

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Null(result.Exchanges.Single().Timings.Dns);
    }

    [Fact]
    public async Task Speaking_TLS_to_a_plain_HTTP_port_is_a_TLS_failure_that_suggests_http()
    {
        var result = await Send.Async(
            Send.Request("GET", $"https://127.0.0.1:{Server.HttpPort}/echo"),
            new SendOptions { AllowInvalidCertificates = true, TimeoutMs = 5000 });

        Assert.Equal(SendOutcome.TlsFailed, result.Outcome);
        Assert.Contains("TLS handshake", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Speaking_plain_HTTP_to_a_TLS_port_is_a_protocol_error_or_lost_connection_not_a_hang()
    {
        var result = await Send.Async(
            Send.Request("GET", $"http://127.0.0.1:{Server.HttpsPort}/echo", ("Host", "x")),
            new SendOptions { TimeoutMs = 5000 });

        Assert.Contains(result.Outcome, new[] { SendOutcome.ProtocolError, SendOutcome.ConnectionLost });
        Assert.NotNull(result.ErrorMessage);
    }

    [Fact]
    public async Task Every_timing_phase_is_measured_for_a_TLS_request_to_a_named_host()
    {
        var result = await Send.Async(
            Send.Request("GET", Server.HttpsUrl("/echo"), ("Host", Host)),
            new SendOptions { AllowInvalidCertificates = true });

        var timings = result.Exchanges.Single().Timings;
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.All(
            new[] { timings.Dns, timings.Connect, timings.Tls, timings.Send, timings.Wait, timings.Download },
            phase => Assert.True(phase is { } value && value >= TimeSpan.Zero));
        Assert.True(timings.Total >= timings.Connect!.Value + timings.Tls!.Value + timings.Wait!.Value);
    }

    [Fact]
    public async Task Plain_HTTP_to_an_IP_literal_has_no_DNS_or_TLS_phase()
    {
        var result = await Send.Async(Send.Request("GET", $"http://{IPAddress.Loopback}:{Server.HttpPort}/echo", ("Host", "x")));

        var timings = result.Exchanges.Single().Timings;
        Assert.Null(timings.Dns);
        Assert.Null(timings.Tls);
        Assert.NotNull(timings.Connect);
        Assert.NotNull(timings.Wait);
        Assert.NotNull(timings.Download);
    }
}
