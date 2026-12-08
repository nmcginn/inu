using Inu.Core.Http;

namespace Inu.Core.Tests.Http;

/// <summary>
/// <c>no_proxy</c> and <c>--noproxy</c> match as curl's <c>Curl_check_noproxy</c> does (decision
/// 56): exact host, domain suffix, <c>*</c>, IP literals with CIDR prefixes, and ports ignored.
/// The cases follow curl's own unit test for it (tests/unit/unit1614.c).
/// </summary>
public sealed class NoProxyListTests
{
    [Theory]
    // Exact host, ignoring case.
    [InlineData("example.com", "example.com", true)]
    [InlineData("EXAMPLE.com", "example.COM", true)]
    [InlineData("localhost", "localhost", true)]
    [InlineData("example.com", "example.org", false)]
    // A domain covers its subdomains, with or without a leading dot, but never a longer name.
    [InlineData("example.com", "api.example.com", true)]
    [InlineData(".example.com", "api.example.com", true)]
    [InlineData(".example.com", "example.com", true)]
    [InlineData("example.com", "a.b.example.com", true)]
    [InlineData("example.com", "notexample.com", false)]
    [InlineData("api.example.com", "example.com", false)]
    // One trailing dot on either side is ignored.
    [InlineData("example.com.", "example.com", true)]
    [InlineData("example.com", "example.com.", true)]
    // curl compares names literally: a '*.' prefix isn't a wildcard.
    [InlineData("*.example.com", "api.example.com", false)]
    // A Unicode entry matches the URL's IDN form.
    [InlineData("bücher.test", "xn--bcher-kva.test", true)]
    public void A_name_entry_matches_that_host_and_any_host_under_it(string list, string host, bool matches)
    {
        Assert.Equal(matches, NoProxyList.Parse(list).Matches(host));
    }

    [Theory]
    [InlineData("*", "anything.test", true)]
    [InlineData("*", "10.1.2.3", true)]
    [InlineData("*", "::1", true)]
    // Only the whole list being '*' means everything, as in curl.
    [InlineData("*,other.test", "anything.test", false)]
    [InlineData(" *", "anything.test", false)]
    [InlineData("", "anything.test", false)]
    public void A_lone_star_matches_every_host(string list, string host, bool matches)
    {
        Assert.Equal(matches, NoProxyList.Parse(list).Matches(host));
    }

    [Theory]
    [InlineData("a.test,b.test,c.test", "b.test", true)]
    [InlineData("a.test b.test\tc.test", "c.test", true)]
    [InlineData(" a.test , ,b.test ", "b.test", true)]
    [InlineData("a.test,,", "b.test", false)]
    public void Entries_are_separated_by_commas_or_blanks(string list, string host, bool matches)
    {
        Assert.Equal(matches, NoProxyList.Parse(list).Matches(host));
    }

    [Theory]
    [InlineData("10.1.2.3", "10.1.2.3", true)]
    [InlineData("10.1.2.3", "10.1.2.4", false)]
    [InlineData("10.0.0.0/8", "10.200.3.4", true)]
    [InlineData("10.0.0.0/8", "11.0.0.1", false)]
    [InlineData("192.168.0.0/16", "192.168.77.1", true)]
    [InlineData("192.168.0.0/24", "192.168.1.1", false)]
    [InlineData("127.0.0.1/32", "127.0.0.1", true)]
    [InlineData("127.0.0.0/33", "127.0.0.1", false)]
    [InlineData("10.0.0.0/0", "10.0.0.0", true)]
    [InlineData("10.0.0.0/0", "10.0.0.1", false)]
    [InlineData("0.0.0.0/1", "10.0.0.1", true)]
    // An IP host matches only IP entries, and a name host only name entries: nothing is resolved.
    [InlineData("localhost", "127.0.0.1", false)]
    [InlineData("127.0.0.1", "localhost", false)]
    // inet_pton's dotted quad only: a shortened form is a name.
    [InlineData("10.1", "10.0.0.1", false)]
    public void An_IPv4_entry_matches_exactly_or_by_CIDR_prefix(string list, string host, bool matches)
    {
        Assert.Equal(matches, NoProxyList.Parse(list).Matches(host));
    }

    [Theory]
    [InlineData("::1", "::1", true)]
    [InlineData("::1", "[::1]", true)]
    [InlineData("::1", "::2", false)]
    [InlineData("fe80::/10", "fe80::1234", true)]
    [InlineData("fd00::/8", "fd12:3456::1", true)]
    [InlineData("fd00::/8", "fe00::1", false)]
    [InlineData("2001:db8::/32", "2001:db8:ffff::1", true)]
    [InlineData("2001:db8::/33", "2001:db8:ffff::1", false)]
    [InlineData("::1/129", "::1", false)]
    [InlineData("127.0.0.1", "::1", false)]
    public void An_IPv6_entry_matches_exactly_or_by_CIDR_prefix(string list, string host, bool matches)
    {
        Assert.Equal(matches, NoProxyList.Parse(list).Matches(host));
    }

    [Theory]
    // The port isn't part of the host, so an entry without one matches whatever the URL's port is.
    [InlineData("example.com", "http://example.com:8443/", true)]
    [InlineData("example.com", "https://example.com/", true)]
    [InlineData("127.0.0.1", "http://127.0.0.1:5000/", true)]
    [InlineData("::1", "http://[::1]:5000/", true)]
    // curl doesn't read ports in entries, so one written with a port matches nothing.
    [InlineData("example.com:8443", "http://example.com:8443/", false)]
    [InlineData("127.0.0.1:5000", "http://127.0.0.1:5000/", false)]
    public void Ports_play_no_part_in_matching(string list, string url, bool matches)
    {
        Assert.True(RequestUrl.TryParse(url, out var parsed, out _));
        var settings = new ProxySettings { Http = new ConfiguredProxy("proxy.test:3128", "-x"), Https = new ConfiguredProxy("proxy.test:3128", "-x"), NoProxy = NoProxyList.Parse(list) };

        Assert.True(settings.TryChoose(parsed, out var proxy, out _));

        Assert.Equal(matches, proxy is null);
    }
}
