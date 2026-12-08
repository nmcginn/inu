using System.Text;

namespace Inu.Cli;

/// <summary>
/// Writes text as UTF-8 without a BOM, with <c>\n</c> on every platform, so output is identical
/// everywhere (decision 25).
/// </summary>
internal static class Text
{
    public static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void Write(Stream stream, string text)
    {
        stream.Write(Utf8NoBom.GetBytes(text));
        stream.Flush();
    }

    /// <summary>One <c>inu: …</c> line on stderr: what failed and what to do next.</summary>
    public static void Error(CliHost host, string message) => Write(host.Stderr, $"inu: {message}\n");

    public static void Warning(CliHost host, string message) => Write(host.Stderr, $"inu: warning: {message}\n");
}
