using Inu.Core.Http;

namespace Inu.Core.Tests.Http;

/// <summary>
/// Core's proxy resolution, shared by both front ends (decision 63): an override (the GUI's setting,
/// or <c>-x</c>) over the variables, <c>no_proxy</c> applying to it, and nothing at all when no URL
/// could use a proxy. curl's precedence among the variables is <c>Inu.Cli.Tests.ProxyPrecedenceTests</c>.
/// </summary>
public sealed class ProxyEnvironmentTests
{
    private const string Setting = "INU's proxy setting";

    private static string Chosen(string url, ProxyOverrides overrides, params (string Name, string Value)[] environment)
    {
        var variables = environment.ToDictionary(e => e.Name, e => e.Value, StringComparer.Ordinal);
        var settings = ProxyEnvironment.Resolve(overrides, name => variables.GetValueOrDefault(name));
        if (settings is null)
        {
            return "direct";
        }

        Assert.True(RequestUrl.TryParse(url, out var parsed, out _));
        Assert.True(settings.TryChoose(parsed, out var proxy, out var error), error);
        return proxy is null ? "direct" : $"{proxy.SettingName} {proxy.Authority}";
    }

    [Theory]
    [InlineData("http_proxy")]
    [InlineData("https_proxy")]
    [InlineData("HTTPS_PROXY")]
    [InlineData("all_proxy")]
    [InlineData("ALL_PROXY")]
    public void An_override_wins_over_every_proxy_variable_and_names_its_own_setting(string variable)
    {
        var overrides = new ProxyOverrides { Proxy = "set.test:1", ProxySettingName = Setting };

        Assert.Equal($"{Setting} set.test:1", Chosen("http://origin.test/", overrides, (variable, "env.test:2")));
        Assert.Equal($"{Setting} set.test:1", Chosen("https://origin.test/", overrides, (variable, "env.test:2")));
    }

    [Fact]
    public void No_proxy_from_the_environment_applies_to_an_override()
    {
        var overrides = new ProxyOverrides { Proxy = "set.test:1", ProxySettingName = Setting };

        Assert.Equal("direct", Chosen("http://internal.corp.test/", overrides, ("no_proxy", "corp.test")));
        Assert.Equal($"{Setting} set.test:1", Chosen("http://example.test/", overrides, ("no_proxy", "corp.test")));
    }

    [Fact]
    public void No_override_leaves_it_to_the_variables_and_nothing_set_means_no_proxy_work_at_all()
    {
        Assert.Equal("https_proxy env.test:2", Chosen("https://origin.test/", ProxyOverrides.None, ("https_proxy", "env.test:2")));
        Assert.Null(ProxyEnvironment.Resolve(ProxyOverrides.None, _ => null));
        Assert.Null(ProxyEnvironment.Resolve(ProxyOverrides.None, name => name == "no_proxy" ? "*" : null));
    }

    [Fact]
    public void An_empty_override_turns_proxies_off_whatever_the_variables_say() =>
        Assert.Null(ProxyEnvironment.Resolve(new ProxyOverrides { Proxy = "" }, _ => "env.test:2"));

    [Theory]
    [InlineData(false, "It wants credentials.")]
    [InlineData(true, "It didn't accept the credentials given.")]
    public void A_proxys_407_is_explained_naming_the_proxy_and_its_setting(bool credentialsGiven, string ending) =>
        Assert.Equal(
            $"The proxy proxy.test:3128 (from {Setting}) answered HTTP/1.1 407 Proxy Authentication Required, so the request didn't reach the server. {ending}",
            ProxyAnswers.NotPassedOn("proxy.test:3128", Setting, "HTTP/1.1", 407, "Proxy Authentication Required", credentialsGiven));

    [Fact]
    public void A_407_without_a_reason_phrase_shows_just_the_code() =>
        Assert.StartsWith(
            "The proxy p.test:1 (from -x) answered HTTP/1.1 407, so",
            ProxyAnswers.NotPassedOn("p.test:1", "-x", "HTTP/1.1", 407, "", credentialsGiven: false),
            StringComparison.Ordinal);

    [Fact]
    public void Credentials_are_any_Proxy_Authorization_header_whatever_its_case()
    {
        Assert.True(ProxyAnswers.CarriesCredentials([new("Host", "a"), new("proxy-AUTHORIZATION", "Basic x")]));
        Assert.False(ProxyAnswers.CarriesCredentials([new("Host", "a"), new("Authorization", "Basic x")]));
    }
}
