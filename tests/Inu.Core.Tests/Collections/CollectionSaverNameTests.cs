using Inu.Core.Collections;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// The name "Save to collection" suggests (decision 94): the method and the URL's last path
/// segment, always one <see cref="CollectionSaver.NameProblem"/> accepts and never one the folder has.
/// </summary>
public sealed class CollectionSaverNameTests
{
    [Theory]
    [InlineData("GET", "https://api.test/users/42?expand=owner#top", "GET 42")]
    [InlineData("POST", "https://api.test/users/", "POST users")]
    [InlineData("GET", "https://api.test/", "GET api.test")]
    [InlineData("GET", "https://api.test", "GET api.test")]
    [InlineData("GET", "http://127.0.0.1:8080/echo", "GET echo")]
    [InlineData("GET", "http://[::1]:8080/", "GET [--1]-8080")]
    [InlineData("GET", "https://api.test/%E7%8A%AC/%E3%83%A6%E3%83%BC%E3%82%B6%E3%83%BC", "GET ユーザー")]
    [InlineData("GET", "https://api.test/a%2Fb", "GET a-b")]
    [InlineData("GET", "https://api.test/files/report.", "GET report")]
    [InlineData("GET", "https://api.test/q?x=a/b", "GET q")]
    [InlineData("PURGE", "", "PURGE")]
    [InlineData("", "", "New request")]
    [InlineData("GET", "https://api.test/CON", "GET CON")]
    public void A_name_is_the_method_and_the_last_path_segment(string method, string url, string expected)
    {
        var name = CollectionSaver.SuggestName(method, url, []);

        Assert.Equal(expected, name);
        Assert.Null(CollectionSaver.NameProblem(name));
    }

    [Fact]
    public void A_name_the_folder_has_gets_the_next_free_number_whatever_its_case()
    {
        Assert.Equal("GET 42 3", CollectionSaver.SuggestName("GET", "https://api.test/users/42", ["GET 42.yml", "get 42 2.YML", "GET 42 4.yml"]));
    }

    [Fact]
    public void A_long_name_is_cut_to_60_characters_never_inside_a_character_or_before_a_trailing_space()
    {
        var segment = new string('a', 55) + " 🐕🐕";
        var name = CollectionSaver.SuggestName("GET", "https://api.test/" + Uri.EscapeDataString(segment), []);

        Assert.True(name.Length <= 60, name);
        Assert.False(char.IsHighSurrogate(name[^1]), "a lone high surrogate at the end");
        Assert.Null(CollectionSaver.NameProblem(name));

        var spaced = CollectionSaver.SuggestName("GET", "https://api.test/" + Uri.EscapeDataString(new string('b', 55) + "  .  x"), []);
        Assert.Equal("GET " + new string('b', 55), spaced);
    }

    [Theory]
    [InlineData("GET users", null)]
    [InlineData("a\tb", "'a\tb' can't be a file name everywhere INU runs. Choose a name without < > : \" / \\ | ? * or control characters.")]
    [InlineData("com1.backup", "'com1.backup' is a device name on Windows and can't be a file there. Choose another name.")]
    [InlineData("OpenCollection", "a request can't be called 'OpenCollection': Bruno reads OpenCollection.yml as the folder's or collection's own settings. Choose another name.")]
    public void A_name_is_checked_as_every_platform_INU_runs_on_would_take_it(string name, string? problem)
    {
        Assert.Equal(problem, CollectionSaver.NameProblem(name));
    }
}
