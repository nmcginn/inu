using Inu.Core.Curl;
using Inu.Core.Http;

namespace Inu.Cli.Tests;

/// <summary>
/// Which proxy <c>inu send</c> uses for a URL, case by case, as curl decides it (decision 56):
/// <c>-x</c> over the environment, each scheme's variable over <c>ALL_PROXY</c>, lowercase over
/// uppercase (and no uppercase <c>HTTP_PROXY</c> at all), and <c>--noproxy</c> over <c>no_proxy</c>.
/// </summary>
public sealed class ProxyPrecedenceTests
{
    private const string Http = "http://origin.test/";
    private const string Https = "https://origin.test/";

    /// <summary>The setting that decides <paramref name="url"/>'s proxy, or "direct".</summary>
    private static string Chosen(string url, string[] args, params (string Name, string Value)[] environment)
    {
        Assert.True(SendArguments.TryParse([.. args, url], out var parsed, out var error), error);
        var variables = environment.ToDictionary(e => e.Name, e => e.Value, StringComparer.Ordinal);
        var settings = ProxyEnvironment.Resolve(parsed.ProxyOverrides, name => variables.GetValueOrDefault(name));
        if (settings is null)
        {
            return "direct";
        }

        Assert.True(RequestUrl.TryParse(url, out var parsedUrl, out _));
        Assert.True(settings.TryChoose(parsedUrl, out var proxy, out var proxyError), proxyError);
        return proxy is null ? "direct" : $"{proxy.SettingName} {proxy.Authority}";
    }

    [Fact]
    public void Nothing_set_means_no_proxy_settings_at_all_so_the_engine_does_no_proxy_work()
    {
        Assert.True(SendArguments.TryParse([Http], out var parsed, out _));

        Assert.Null(ProxyEnvironment.Resolve(parsed.ProxyOverrides, _ => null));
        Assert.Null(ProxyEnvironment.Resolve(parsed.ProxyOverrides, name => name is "no_proxy" or "NO_PROXY" ? "localhost" : null));
    }

    [Fact]
    public void Dash_x_is_used_for_both_schemes() =>
        Assert.Equal(["-x x.test:1", "-x x.test:1"], new[] { Http, Https }.Select(u => Chosen(u, ["-x", "x.test:1"])));

    [Fact]
    public void The_long_spelling_names_itself() =>
        Assert.Equal("--proxy x.test:1", Chosen(Https, ["--proxy", "x.test:1"]));

    [Theory]
    [InlineData("http_proxy")]
    [InlineData("https_proxy")]
    [InlineData("HTTPS_PROXY")]
    [InlineData("all_proxy")]
    [InlineData("ALL_PROXY")]
    public void Dash_x_overrides_every_proxy_variable(string variable)
    {
        Assert.Equal("-x x.test:1", Chosen(Http, ["-x", "x.test:1"], (variable, "env.test:2")));
        Assert.Equal("-x x.test:1", Chosen(Https, ["-x", "x.test:1"], (variable, "env.test:2")));
    }

    [Fact]
    public void An_empty_dash_x_turns_off_every_proxy_variable()
    {
        (string, string)[] all = [("http_proxy", "a:1"), ("https_proxy", "b:1"), ("HTTPS_PROXY", "c:1"), ("all_proxy", "d:1"), ("ALL_PROXY", "e:1")];

        Assert.Equal("direct", Chosen(Http, ["-x", ""], all));
        Assert.Equal("direct", Chosen(Https, ["-x", ""], all));
    }

    [Fact]
    public void Http_proxy_is_for_http_urls_only() =>
        Assert.Equal(["http_proxy a:1", "direct"], new[] { Http, Https }.Select(u => Chosen(u, [], ("http_proxy", "a:1"))));

    [Fact]
    public void Uppercase_HTTP_PROXY_is_never_read_as_curl_never_reads_it()
    {
        Assert.Equal("direct", Chosen(Http, [], ("HTTP_PROXY", "cgi-injected:1")));
        Assert.Equal("ALL_PROXY e:1", Chosen(Http, [], ("HTTP_PROXY", "cgi-injected:1"), ("ALL_PROXY", "e:1")));
    }

    [Fact]
    public void Https_proxy_is_for_https_urls_only() =>
        Assert.Equal(["direct", "https_proxy b:1"], new[] { Http, Https }.Select(u => Chosen(u, [], ("https_proxy", "b:1"))));

    [Fact]
    public void Lowercase_https_proxy_beats_uppercase_HTTPS_PROXY_which_is_read_when_it_is_alone()
    {
        Assert.Equal("https_proxy b:1", Chosen(Https, [], ("https_proxy", "b:1"), ("HTTPS_PROXY", "c:1")));
        Assert.Equal("HTTPS_PROXY c:1", Chosen(Https, [], ("HTTPS_PROXY", "c:1")));
    }

    [Fact]
    public void All_proxy_covers_both_schemes_when_neither_has_its_own()
    {
        Assert.Equal("all_proxy d:1", Chosen(Http, [], ("all_proxy", "d:1")));
        Assert.Equal("ALL_PROXY e:1", Chosen(Https, [], ("ALL_PROXY", "e:1")));
    }

    [Fact]
    public void Lowercase_all_proxy_beats_uppercase_ALL_PROXY() =>
        Assert.Equal("all_proxy d:1", Chosen(Https, [], ("all_proxy", "d:1"), ("ALL_PROXY", "e:1")));

    [Fact]
    public void A_schemes_own_variable_beats_all_proxy()
    {
        Assert.Equal("http_proxy a:1", Chosen(Http, [], ("http_proxy", "a:1"), ("all_proxy", "d:1")));
        Assert.Equal("https_proxy b:1", Chosen(Https, [], ("https_proxy", "b:1"), ("ALL_PROXY", "e:1")));
        Assert.Equal("HTTPS_PROXY c:1", Chosen(Https, [], ("HTTPS_PROXY", "c:1"), ("all_proxy", "d:1")));
    }

    [Fact]
    public void An_empty_variable_means_no_proxy_and_stops_the_search_as_in_curl()
    {
        Assert.Equal("direct", Chosen(Https, [], ("https_proxy", ""), ("HTTPS_PROXY", "c:1"), ("ALL_PROXY", "e:1")));
        Assert.Equal("direct", Chosen(Http, [], ("http_proxy", ""), ("ALL_PROXY", "e:1")));
        Assert.Equal("direct", Chosen(Http, [], ("all_proxy", ""), ("ALL_PROXY", "e:1")));
    }

    [Fact]
    public void No_proxy_applies_to_the_environment_and_to_dash_x()
    {
        Assert.Equal("direct", Chosen(Https, [], ("https_proxy", "b:1"), ("no_proxy", "origin.test")));
        Assert.Equal("direct", Chosen(Https, ["-x", "x.test:1"], ("no_proxy", "origin.test")));
    }

    [Fact]
    public void Lowercase_no_proxy_beats_uppercase_NO_PROXY_which_is_read_when_it_is_alone()
    {
        Assert.Equal("ALL_PROXY e:1", Chosen(Http, [], ("ALL_PROXY", "e:1"), ("no_proxy", "other.test"), ("NO_PROXY", "origin.test")));
        Assert.Equal("direct", Chosen(Http, [], ("ALL_PROXY", "e:1"), ("NO_PROXY", "origin.test")));
    }

    [Fact]
    public void Dash_dash_noproxy_replaces_no_proxy()
    {
        Assert.Equal("direct", Chosen(Http, ["--noproxy", "origin.test"], ("ALL_PROXY", "e:1"), ("no_proxy", "other.test")));
        Assert.Equal("ALL_PROXY e:1", Chosen(Http, ["--noproxy", "other.test"], ("ALL_PROXY", "e:1"), ("no_proxy", "origin.test")));
        Assert.Equal("-x x.test:1", Chosen(Http, ["-x", "x.test:1", "--noproxy", "other.test"], ("NO_PROXY", "*")));
    }

    [Fact]
    public void An_empty_dash_dash_noproxy_clears_an_inherited_list() =>
        Assert.Equal("ALL_PROXY e:1", Chosen(Http, ["--noproxy", ""], ("ALL_PROXY", "e:1"), ("no_proxy", "*")));

    [Fact]
    public void Dash_dash_noproxy_star_sends_everything_directly() =>
        Assert.Equal("direct", Chosen(Https, ["-x", "x.test:1", "--noproxy", "*"]));

    [Fact]
    public void The_last_dash_x_wins_as_with_curls_other_options() =>
        Assert.Equal("-x second.test:2", Chosen(Http, ["-x", "first.test:1", "-x", "second.test:2"]));

    [Fact]
    public void Dash_U_gives_credentials_to_a_proxy_from_the_environment_and_loses_to_ones_in_the_address()
    {
        Assert.True(SendArguments.TryParse(["-U", "alice:pw", Https], out var parsed, out _));
        var fromEnvironment = ProxyEnvironment.Resolve(parsed.ProxyOverrides, name => name == "https_proxy" ? "b.test:1" : null)!;
        var withOwn = ProxyEnvironment.Resolve(parsed.ProxyOverrides, name => name == "https_proxy" ? "bob:own@b.test:1" : null)!;
        Assert.True(RequestUrl.TryParse(Https, out var url, out _));

        Assert.True(fromEnvironment.TryChoose(url, out var proxy, out _));
        Assert.True(withOwn.TryChoose(url, out var own, out _));

        Assert.Equal("Basic " + Convert.ToBase64String("alice:pw"u8), proxy!.Authorization);
        Assert.Equal("Basic " + Convert.ToBase64String("bob:own"u8), own!.Authorization);
    }
}
