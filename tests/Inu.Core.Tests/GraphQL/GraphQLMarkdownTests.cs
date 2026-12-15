using Inu.Core.GraphQL;

namespace Inu.Core.Tests.GraphQL;

/// <summary>
/// M32: a description's Markdown is drawn as text styles, or left readable as written. No HTML is
/// rendered, and a link opens only if it's a web address, only when clicked.
/// </summary>
public sealed class GraphQLMarkdownTests
{
    /// <summary>Each span as <c>Kind:text</c>, and a web link with its address.</summary>
    private static string[] Read(string text) =>
        [.. GraphQLMarkdown.Spans(text).Select(s => s.Url is { } url ? $"{s.Kind}:{s.Text}->{url}" : $"{s.Kind}:{s.Text}")];

    [Fact]
    public void Emphasis_strong_and_code_become_styles()
    {
        Assert.Equal(["Text:Use ", "Strong:name", "Text:, not ", "Emphasis:login", "Text:, as ", "Code:user.name", "Text:."], Read("Use **name**, not *login*, as `user.name`."));
        Assert.Equal(["Strong:both", "Text: and ", "Emphasis:one"], Read("__both__ and _one_"));
        Assert.Equal(["Text:A ", "Code:`tick`", "Text: inside"], Read("A `` `tick` `` inside"));
    }

    [Fact]
    public void Underscores_and_stars_that_dont_open_emphasis_are_left_as_written()
    {
        Assert.Equal(["Text:snake_case_name and 2 * 3 * 4 and a * b"], Read("snake_case_name and 2 * 3 * 4 and a * b"));
        Assert.Equal(["Text:**not closed"], Read("**not closed"));
        Assert.Equal(["Text:a `not closed"], Read("a `not closed"));
        Assert.Equal(["Text:*escaped* stars"], Read(@"\*escaped\* stars"));
    }

    [Fact]
    public void Web_links_autolinks_and_bare_addresses_are_links_with_their_addresses()
    {
        Assert.Equal(["Text:See ", "WebLink:the guide->https://docs.example.test/a?b=1", "Text:."], Read("See [the guide](https://docs.example.test/a?b=1 \"Title\")."));
        Assert.Equal(["Text:At ", "WebLink:https://example.test/x->https://example.test/x", "Text:."], Read("At <https://example.test/x>."));
        Assert.Equal(["Text:Read https: ", "WebLink:http://example.test/docs->http://example.test/docs", "Text:, then ask."], Read("Read https: http://example.test/docs, then ask."));
        Assert.Equal(["Text:(", "WebLink:https://en.example.test/wiki/A_(b)->https://en.example.test/wiki/A_(b)", "Text:)"], Read("(https://en.example.test/wiki/A_(b))"));
    }

    [Fact]
    public void A_link_that_isnt_a_web_address_is_left_as_written_and_never_a_link()
    {
        Assert.Equal(["Text:[run](javascript:alert(1)) and [a file](file:///etc/passwd) and [relative](../x)"], Read("[run](javascript:alert(1)) and [a file](file:///etc/passwd) and [relative](../x)"));
        Assert.False(GraphQLMarkdown.WebAddress("javascript:alert(1)"));
        Assert.False(GraphQLMarkdown.WebAddress("file:///etc/passwd"));
        Assert.False(GraphQLMarkdown.WebAddress("https://"));
        Assert.True(GraphQLMarkdown.WebAddress("https://example.test"));
    }

    [Fact]
    public void HTML_in_a_description_is_shown_as_text_not_rendered()
    {
        Assert.Equal(["Text:<b>bold</b> <script>x()</script>"], Read("<b>bold</b> <script>x()</script>"));
    }

    [Fact]
    public void Lines_wrapped_by_hand_are_joined_and_paragraphs_lists_and_code_blocks_keep_their_lines()
    {
        var text = "The user's name, as they\nwrote it.\n\nEither:\n- a login\n- an email\n\n```\nquery { me }\n```\nDone.";
        Assert.Equal(
            ["Text:The user's name, as they wrote it.\n\nEither:\n- a login\n- an email\n\n", "Code:query { me }", "Text:\nDone."],
            Read(text));
        Assert.Empty(Read("   \n "));
        Assert.Equal(["Text:One two"], Read("One\r\ntwo\r\n"));
    }
}
