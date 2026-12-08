using System.Text;
using Inu.Core.Http;

namespace Inu.Core.Tests.Http;

/// <summary>Proxy addresses parse as curl parses <c>-x</c> and the proxy variables (decision 56).</summary>
public sealed class ProxyAddressTests
{
    private static ProxyServer Parse(string address, string? userPassword = null)
    {
        Assert.True(ProxyServer.TryParse(address, "-x", userPassword, out var proxy, out var error), error);
        return proxy;
    }

    private static string Basic(string userAndPassword) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(userAndPassword));

    [Theory]
    [InlineData("proxy.test:3128", "proxy.test", 3128, false)]
    [InlineData("http://proxy.test:3128", "proxy.test", 3128, false)]
    [InlineData("HTTP://proxy.test:3128/", "proxy.test", 3128, false)]
    [InlineData("http://proxy.test:3128/ignored/path?q", "proxy.test", 3128, false)]
    [InlineData("proxy.test", "proxy.test", 1080, true)]
    [InlineData("http://proxy.test/", "proxy.test", 1080, true)]
    [InlineData("proxy.test:", "proxy.test", 1080, true)]
    [InlineData("proxy.test:080", "proxy.test", 80, false)]
    [InlineData("10.0.0.5:8080", "10.0.0.5", 8080, false)]
    [InlineData("[::1]:3128", "::1", 3128, false)]
    [InlineData("[::1]", "::1", 1080, true)]
    [InlineData("prøxy.test:3128", "xn--prxy-hra.test", 3128, false)]
    public void An_address_gives_the_host_and_port_with_curls_default_port_of_1080(string address, string host, int port, bool portIsDefault)
    {
        var proxy = Parse(address);

        Assert.Equal(host, proxy.Host);
        Assert.Equal(port, proxy.Port);
        Assert.Equal(portIsDefault, proxy.PortIsDefault);
        Assert.Null(proxy.Authorization);
        Assert.Equal("-x", proxy.SettingName);
    }

    [Theory]
    [InlineData("proxy.test:3128", "proxy.test:3128")]
    [InlineData("proxy.test", "proxy.test:1080")]
    [InlineData("[::1]:3128", "[::1]:3128")]
    [InlineData("http://alice:secret@proxy.test:3128", "proxy.test:3128")]
    public void The_authority_always_has_the_port_and_never_the_credentials(string address, string authority)
    {
        var proxy = Parse(address);

        Assert.Equal(authority, proxy.Authority);
        Assert.Equal(authority, proxy.ToString());
    }

    [Theory]
    [InlineData("http://alice:secret@proxy.test:3128", "alice:secret")]
    [InlineData("alice:secret@proxy.test", "alice:secret")]
    [InlineData("http://al%20ice:s%40c%3Aret@proxy.test", "al ice:s@c:ret")]
    [InlineData("http://alice@proxy.test", "alice:")]
    [InlineData("http://a@b:c@d@proxy.test", "a@b:c@d")]
    public void Credentials_in_the_address_are_percent_decoded_into_Basic_auth(string address, string decoded)
    {
        Assert.Equal(Basic(decoded), Parse(address).Authorization);
    }

    [Fact]
    public void The_separate_user_and_password_are_used_as_given_and_lose_to_credentials_in_the_address()
    {
        Assert.Equal(Basic("bob:p%40ss"), Parse("proxy.test:3128", "bob:p%40ss").Authorization);
        Assert.Equal(Basic("alice:own"), Parse("alice:own@proxy.test:3128", "bob:other").Authorization);
    }

    [Theory]
    [InlineData("socks5://proxy.test:1080", "is a SOCKS proxy (socks5://), which inu doesn't support yet")]
    [InlineData("socks5h://proxy.test", "is a SOCKS proxy (socks5h://)")]
    [InlineData("socks4a://proxy.test", "is a SOCKS proxy (socks4a://)")]
    [InlineData("socks://proxy.test", "is a SOCKS proxy (socks://)")]
    [InlineData("https://proxy.test:443", "is an HTTPS proxy (https://), which inu doesn't support yet")]
    [InlineData("gopher://proxy.test", "uses gopher://, but inu supports only http:// proxies")]
    [InlineData("http://", "has no host")]
    [InlineData("http://alice:secret@", "has no host")]
    [InlineData("proxy.test:99999", "'99999' isn't a port")]
    [InlineData("proxy.test:http", "'http' isn't a port")]
    [InlineData("[fe80::1%eth0]:3128", "zone id")]
    [InlineData("proxy\n.test", "control character")]
    public void An_address_inu_cant_use_is_refused_naming_the_setting(string address, string reason)
    {
        Assert.False(ProxyServer.TryParse(address, "ALL_PROXY", null, out _, out var error));

        Assert.StartsWith("The proxy in ALL_PROXY ", error, StringComparison.Ordinal);
        Assert.Contains(reason, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("socks5://alice:hunter2@proxy.test")]
    [InlineData("http://alice:hunter2@")]
    [InlineData("http://alice:hunter2@proxy.test:99999")]
    [InlineData("http://alice:hunter2@pro xy.test")]
    public void A_refusal_never_repeats_the_password(string address)
    {
        Assert.False(ProxyServer.TryParse(address, "-x", "bob:hunter2", out _, out var error));

        Assert.DoesNotContain("hunter2", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://plain.test/", null, "plain.test")]
    [InlineData("https://secure.test/", "-x", "secure.test")]
    public void Settings_choose_the_proxy_for_the_urls_scheme(string url, string? expected, string host)
    {
        var settings = new ProxySettings { Https = new ConfiguredProxy("proxy.test:3128", "-x") };
        Assert.True(RequestUrl.TryParse(url, out var parsed, out _));

        Assert.True(settings.TryChoose(parsed, out var proxy, out _));

        Assert.Equal(expected, proxy?.SettingName);
        Assert.Equal(host, parsed.Host);
    }

    [Fact]
    public void Settings_with_no_proxy_for_either_scheme_are_empty()
    {
        Assert.True(new ProxySettings().IsEmpty);
        Assert.False(new ProxySettings { Http = new ConfiguredProxy("p:1", "-x") }.IsEmpty);
    }
}
