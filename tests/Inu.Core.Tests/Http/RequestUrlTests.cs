using Inu.Core.Http;

namespace Inu.Core.Tests.Http;

/// <summary>A URL splits into exactly what goes on the wire, changing only what a request line can't carry.</summary>
public sealed class RequestUrlTests
{
    [Theory]
    [InlineData("http://example.test/a/b?c=d", "http", "example.test", 80, "example.test", "/a/b?c=d")]
    [InlineData("https://example.test", "https", "example.test", 443, "example.test", "/")]
    [InlineData("HTTP://Example.Test:8080?q=1", "http", "Example.Test", 8080, "Example.Test:8080", "/?q=1")]
    [InlineData("http://example.test:80/", "http", "example.test", 80, "example.test:80", "/")]
    [InlineData("http://example.test:/x", "http", "example.test", 80, "example.test:", "/x")]
    [InlineData("http://[::1]:8080/v6", "http", "::1", 8080, "[::1]:8080", "/v6")]
    [InlineData("http://[2001:db8::1]/", "http", "2001:db8::1", 80, "[2001:db8::1]", "/")]
    [InlineData("http://127.0.0.1:5000/x#frag", "http", "127.0.0.1", 5000, "127.0.0.1:5000", "/x")]
    [InlineData("http://bücher.example/straße?ü=1", "http", "xn--bcher-kva.example", 80, "xn--bcher-kva.example", "/stra%C3%9Fe?%C3%BC=1")]
    [InlineData("http://h/emoji/🐕", "http", "h", 80, "h", "/emoji/%F0%9F%90%95")]
    [InlineData("http://h/a b?c d", "http", "h", 80, "h", "/a%20b?c%20d")]
    [InlineData("http://h/./a/../b//c?x=%2F&y=a+b", "http", "h", 80, "h", "/./a/../b//c?x=%2F&y=a+b")]
    public void A_URL_splits_into_host_port_Host_authority_and_request_target(
        string url, string scheme, string host, int port, string authority, string target)
    {
        Assert.True(RequestUrl.TryParse(url, out var result, out var error), error);
        Assert.Equal((scheme, host, port, authority, target), (result!.Scheme, result.Host, result.Port, result.Authority, result.RequestTarget));
    }

    [Theory]
    [InlineData("http://127.0.0.1/", true)]
    [InlineData("http://[::1]/", true)]
    [InlineData("http://localhost/", false)]
    [InlineData("http://10.0.0/", false)]
    [InlineData("http://1234/", false)]
    public void Only_IP_literals_skip_name_resolution(string url, bool isLiteral)
    {
        Assert.True(RequestUrl.TryParse(url, out var parsed, out _));
        Assert.Equal(isLiteral, parsed.HostIsIpLiteral);
    }

    [Theory]
    [InlineData("https://[fe80::1%25eth0]/", "zone id")]
    [InlineData("http://h/\u0085", "control character")]
    [InlineData("http://[::1/", "no closing")]
    [InlineData("http://[::1]x/", "Unexpected")]
    [InlineData("http://[not-v6]/", "isn't a valid IPv6")]
    [InlineData("http://h:0/", "isn't a port")]
    [InlineData("http://h:+80/", "isn't a port")]
    [InlineData("http://h%20x/", "isn't a valid host name")]
    [InlineData("mailto:someone@example.test", "no scheme")]
    public void A_URL_that_cannot_be_sent_as_written_is_refused(string url, string expected)
    {
        Assert.False(RequestUrl.TryParse(url, out _, out var error));
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_URL_with_a_broken_Unicode_character_is_refused()
    {
        // Built in code: theory data would be serialised and the lone surrogate replaced.
        var url = "http://h/" + (char)0xD800 + "x";

        Assert.False(RequestUrl.TryParse(url, out _, out var error));
        Assert.Contains("unpaired surrogate", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://a.test/x", "http://A.TEST:80/y", true)]
    [InlineData("http://a.test/x", "https://a.test/x", false)]
    [InlineData("http://a.test/x", "http://a.test:8080/x", false)]
    [InlineData("http://a.test/x", "http://b.test/x", false)]
    public void The_origin_is_scheme_host_and_port(string first, string second, bool same)
    {
        Assert.True(RequestUrl.TryParse(first, out var a, out _));
        Assert.True(RequestUrl.TryParse(second, out var b, out _));
        Assert.Equal(same, a.IsSameOrigin(b));
    }
}
