using System.Net;
using Inu.Core.Http;

namespace Inu.Core.Tests.Http;

public sealed class RequestDefaultsTests
{
    [Fact]
    public void The_defaults_are_curls_three_headers_in_curls_order()
    {
        var headers = RequestDefaults.For("http://Example.Test:8080/x", 0, out _);

        Assert.Equal(
            [new("Host", "Example.Test:8080"), new("User-Agent", "inu/" + ProductInfo.Version), new HttpHeader("Accept", "*/*")],
            headers);
    }

    [Fact]
    public void A_body_adds_a_Content_Length_header_that_says_its_size()
    {
        var headers = RequestDefaults.For("http://h/", 12345, out _)!;

        Assert.Equal(new HttpHeader("Content-Length", "12345"), headers[^1]);
    }

    [Fact]
    public void The_default_Host_for_an_international_name_is_its_ASCII_form()
    {
        var headers = RequestDefaults.For("https://bücher.example/", 0, out _)!;

        Assert.Equal("xn--bcher-kva.example", headers[0].Value);
    }

    [Fact]
    public void A_URL_that_does_not_parse_has_no_defaults_and_says_why()
    {
        Assert.Null(RequestDefaults.For("not a url", 0, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public async Task The_system_resolver_resolves_localhost_without_leaving_the_machine()
    {
        var resolution = await new SystemHostResolver().ResolveAsync("localhost", TestContext.Current.CancellationToken);

        Assert.Null(resolution.FailureReason);
        Assert.All(resolution.Addresses, a => Assert.True(IPAddress.IsLoopback(a)));
    }
}
