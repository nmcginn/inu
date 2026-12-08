namespace Inu.Core.Bodies;

/// <summary>Where UTF-8 text can be cut without splitting a character.</summary>
internal static class Utf8Text
{
    /// <summary>
    /// The length of <paramref name="bytes"/> without an unfinished UTF-8 sequence at the end, which
    /// a preview cut or a chunk boundary may leave. Anything else invalid is left for a validator to find.
    /// </summary>
    public static int CompleteLength(ReadOnlySpan<byte> bytes)
    {
        var end = bytes.Length;
        // Step back over continuation bytes (10xxxxxx) to the lead byte they belong to, at most three.
        while (end > 0 && end > bytes.Length - 4 && (bytes[end - 1] & 0xC0) == 0x80)
        {
            end--;
        }

        if (end > 0 && bytes[end - 1] >= 0xC0)
        {
            var needed = bytes[end - 1] >= 0xF0 ? 4 : bytes[end - 1] >= 0xE0 ? 3 : 2;
            if (bytes.Length - (end - 1) < needed)
            {
                return end - 1;
            }
        }

        return bytes.Length;
    }
}
