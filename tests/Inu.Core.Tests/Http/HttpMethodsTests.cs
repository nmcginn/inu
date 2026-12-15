using Inu.Core.Http;

namespace Inu.Core.Tests.Http;

/// <summary>What the method box's Custom… field accepts, and what it says about the rest (decision 141).</summary>
public sealed class HttpMethodsTests
{
    [Fact]
    public void The_standard_methods_are_RFC_9110_s_and_PATCH_everyday_ones_first()
    {
        Assert.Equal(["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "TRACE", "CONNECT"], HttpMethods.Standard);
    }

    [Theory]
    [InlineData("GET", true)]
    [InlineData("CONNECT", true)]
    [InlineData("get", false)]
    [InlineData("Post", false)]
    [InlineData("PURGE", false)]
    [InlineData("", false)]
    public void A_method_is_standard_only_in_the_case_RFC_9110_writes_it(string method, bool standard)
    {
        Assert.Equal(standard, HttpMethods.IsStandard(method));
    }

    [Theory]
    [InlineData("PURGE")]
    [InlineData("propfind")]
    [InlineData("M-SEARCH")]
    [InlineData("VERSION_CONTROL")]
    [InlineData("A1")]
    [InlineData("!#$%&'*+-.^_`|~")]
    public void Any_HTTP_token_is_a_method_and_nothing_is_said_about_it(string method)
    {
        Assert.True(HttpMethods.IsToken(method));
        Assert.Null(HttpMethods.Problem(method));
    }

    [Theory]
    [InlineData("PUR GE", "a space")]
    [InlineData("PURGE ", "a space")]
    [InlineData("A\tB", "a tab")]
    [InlineData("A\u0001B", "a control character (U+0001)")]
    [InlineData("GET:", "':'")]
    [InlineData("(GET)", "'('")]
    [InlineData("CAFÉ", "'É'")]
    [InlineData("柴犬", "'柴'")]
    [InlineData("SEND🐕", "'🐕'")]
    [InlineData("A\"B", "'\"'")]
    public void A_method_that_is_not_a_token_is_refused_naming_the_first_character_that_is_not_allowed(string method, string named)
    {
        Assert.False(HttpMethods.IsToken(method));
        Assert.Equal(
            $"A method can't contain {named}. Use only letters, digits, and !#$%&'*+-.^_`|~ (an HTTP token, RFC 9110).",
            HttpMethods.Problem(method));
    }

    [Fact]
    public void An_empty_method_asks_for_one()
    {
        Assert.False(HttpMethods.IsToken(""));
        Assert.Equal("Type the method's name, such as PURGE or PROPFIND.", HttpMethods.Problem(""));
    }

    [Theory]
    [InlineData("get", "Sent as written: methods are case-sensitive, so a server may not read get as GET.")]
    [InlineData("Delete", "Sent as written: methods are case-sensitive, so a server may not read Delete as DELETE.")]
    [InlineData("GET", null)]
    [InlineData("purge", null)]
    [InlineData("PURGE", null)]
    public void A_standard_method_in_another_case_gets_a_note_that_it_is_sent_as_written(string method, string? note)
    {
        Assert.Equal(note, HttpMethods.CaseNote(method));
    }
}
