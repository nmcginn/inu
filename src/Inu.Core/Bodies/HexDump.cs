using System.Text;

namespace Inu.Core.Bodies;

/// <summary>Bytes as <c>hexdump -C</c> lays them out: offset, sixteen bytes in hex, and the printable ASCII among them.</summary>
public static class HexDump
{
    public const int BytesPerLine = 16;

    /// <summary>The length of one full line, newline included: what a caller can size a buffer by.</summary>
    public const int CharsPerLine = 8 + 2 + (3 * BytesPerLine) + 2 + 1 + BytesPerLine + 1 + 1;

    /// <summary>Every byte of <paramref name="bytes"/>, numbered from <paramref name="startOffset"/>, one line per sixteen.</summary>
    public static string Format(ReadOnlySpan<byte> bytes, long startOffset = 0)
    {
        var text = new StringBuilder(((bytes.Length + BytesPerLine - 1) / BytesPerLine) * CharsPerLine);
        for (var line = 0; line < bytes.Length; line += BytesPerLine)
        {
            var row = bytes.Slice(line, Math.Min(BytesPerLine, bytes.Length - line));
            Append(text, row, startOffset + line);
        }

        return text.ToString();
    }

    private static void Append(StringBuilder text, ReadOnlySpan<byte> row, long offset)
    {
        Span<char> line = stackalloc char[CharsPerLine];
        line.Fill(' ');
        var at = 0;
        for (var shift = 28; shift >= 0; shift -= 4)
        {
            line[at++] = Hex((int)(offset >> shift) & 0xF);
        }

        at += 2;
        for (var i = 0; i < BytesPerLine; i++)
        {
            if (i == BytesPerLine / 2)
            {
                at++;
            }

            if (i < row.Length)
            {
                line[at] = Hex(row[i] >> 4);
                line[at + 1] = Hex(row[i] & 0xF);
            }

            at += 3;
        }

        at++;
        line[at++] = '|';
        foreach (var b in row)
        {
            line[at++] = b is >= 0x20 and < 0x7F ? (char)b : '.';
        }

        line[at++] = '|';
        line[at++] = '\n';
        text.Append(line[..at]);
    }

    private static char Hex(int nibble) => (char)(nibble < 10 ? '0' + nibble : 'a' + nibble - 10);
}
