using Inu.Core.Bodies;
using Inu.Core.Http;

namespace Inu.Core.Tests.Bodies;

/// <summary>The name "save to file" suggests: the server's, the URL's, or a plain one, never a path.</summary>
public sealed class BodyFileNameTests
{
    [Theory]
    [InlineData("https://api.test/files/report.pdf?v=2", null, null, "report.pdf")]
    [InlineData("https://api.test/items/42", "application/json; charset=utf-8", null, "42.json")]
    [InlineData("https://api.test/", "image/png", null, "response.png")]
    [InlineData("https://api.test/", "application/vnd.api+json", null, "response.json")]
    [InlineData("https://api.test/", "application/x-unknown", null, "response")]
    [InlineData("https://api.test/%E6%9F%B4.txt", null, null, "柴.txt")]
    [InlineData("https://api.test/x", "text/csv", "attachment; filename=\"export 2026.csv\"", "export 2026.csv")]
    [InlineData("https://api.test/x", null, "attachment; filename=\"plain.txt\"; filename*=UTF-8''%E6%9F%B4%E7%8A%AC.txt", "柴犬.txt")]
    [InlineData("https://api.test/x", null, "attachment; filename=\"../../etc/passwd\"", "passwd")]
    [InlineData("https://api.test/x", null, "attachment; filename=\"C:\\Windows\\a:b?.txt\"", "a_b_.txt")]
    [InlineData("https://api.test/x", "text/plain", "attachment; filename=\"..\"", "response.txt")]
    [InlineData("not a url", null, null, "response")]
    public void A_suggested_name_comes_from_the_server_the_URL_or_a_plain_default(string url, string? contentType, string? disposition, string expected)
    {
        var headers = new List<HttpHeader>();
        if (contentType is not null)
        {
            headers.Add(new("Content-Type", contentType));
        }

        if (disposition is not null)
        {
            headers.Add(new("content-disposition", disposition));
        }

        Assert.Equal(expected, BodyFileName.Suggest(url, headers));
    }
}
