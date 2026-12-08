using Inu.Core.Bodies;

namespace Inu.Core.Tests.Bodies;

/// <summary>The hex view reads like <c>hexdump -C</c>, so it can be compared against one.</summary>
public sealed class HexDumpTests
{
    [Fact]
    public void Every_byte_value_is_laid_out_as_hexdump_C_lays_it_out()
    {
        var bytes = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();

        var lines = HexDump.Format(bytes).Split('\n');

        Assert.Equal(17, lines.Length);
        Assert.Equal("00000000  00 01 02 03 04 05 06 07  08 09 0a 0b 0c 0d 0e 0f  |................|", lines[0]);
        Assert.Equal("00000040  40 41 42 43 44 45 46 47  48 49 4a 4b 4c 4d 4e 4f  |@ABCDEFGHIJKLMNO|", lines[4]);
        Assert.Equal("000000f0  f0 f1 f2 f3 f4 f5 f6 f7  f8 f9 fa fb fc fd fe ff  |................|", lines[15]);
        Assert.Equal("", lines[16]);
        Assert.All(lines[..16], l => Assert.Equal(HexDump.CharsPerLine - 1, l.Length));
    }

    [Fact]
    public void A_short_last_line_keeps_the_text_column_aligned()
    {
        Assert.Equal(
            "00000100  68 69 20 7e 7f                                    |hi ~.|\n",
            HexDump.Format("hi ~\u007f"u8, startOffset: 256));
    }

    [Fact]
    public void Nothing_formats_as_nothing()
    {
        Assert.Equal("", HexDump.Format([]));
    }
}
