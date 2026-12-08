using System.Text;
using Inu.Core.Handoff;
using Inu.Core.History;

namespace Inu.Core.Tests.Handoff;

/// <summary>The handoff's one message: <c>open &lt;id&gt;\n</c>, and nothing else parses (decision 81).</summary>
public sealed class OpenMessageTests
{
    [Fact]
    public void An_id_encodes_as_the_verb_the_id_and_one_newline_and_parses_back()
    {
        var bytes = OpenMessage.Encode("7f3a2c01");

        Assert.Equal("open 7f3a2c01\n"u8.ToArray(), bytes);
        Assert.True(OpenMessage.TryParse(bytes, out var id));
        Assert.Equal("7f3a2c01", id);
    }

    [Fact]
    public void The_longest_id_fits_the_longest_message()
    {
        var id = new string('a', HistoryIds.MaxLength);

        var bytes = OpenMessage.Encode(id);

        Assert.Equal(OpenMessage.MaxBytes, bytes.Length);
        Assert.True(OpenMessage.TryParse(bytes, out var parsed));
        Assert.Equal(id, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("open")]
    [InlineData("open ")]
    [InlineData("open \n")]
    [InlineData("open 7f3a2c01")]
    [InlineData("open 7f3a2c01\r\n")]
    [InlineData("open 7f3a2c01\n\n")]
    [InlineData("open 7f3a2c01\nopen 00000000\n")]
    [InlineData("open  7f3a2c01\n")]
    [InlineData(" open 7f3a2c01\n")]
    [InlineData("open 7f3a2c01 \n")]
    [InlineData("OPEN 7f3a2c01\n")]
    [InlineData("open 7F3A2C01\n")]
    [InlineData("open 7f3a2c0g\n")]
    [InlineData("open ../../etc\n")]
    [InlineData("open 7f3a'; DROP TABLE entries;--\n")]
    [InlineData("open 7f3a\u00002c01\n")]
    [InlineData("send 7f3a2c01\n")]
    [InlineData("focus\n")]
    [InlineData("open ７f3a2c01\n")]
    [InlineData("open aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n")]
    public void Anything_that_is_not_exactly_one_well_formed_message_is_refused(string text)
    {
        Assert.False(OpenMessage.TryParse(Encoding.UTF8.GetBytes(text), out var id));
        Assert.Null(id);
    }

    [Fact]
    public void Bytes_that_are_not_text_are_refused()
    {
        byte[] bytes = [.. "open "u8, 0xFF, 0xFE, 0x80, (byte)'\n'];

        Assert.False(OpenMessage.TryParse(bytes, out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("7F3A2C01")]
    [InlineData("xyz")]
    [InlineData("7f3a 2c01")]
    public void Encoding_an_id_that_is_not_well_formed_is_a_bug(string id) =>
        Assert.Throws<ArgumentException>(() => OpenMessage.Encode(id));
}
