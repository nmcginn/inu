using System.Text;
using Inu.Core;

namespace Inu.Cli;

/// <summary>The `inu` entry point: argv in, bytes out, exit code back.</summary>
public static class CliApp
{
    /// <summary>PLAN §4.3 exit codes.</summary>
    public static class ExitCodes
    {
        public const int Success = 0;
        public const int UsageError = 1;
    }

    // Written as bytes with "\n" on every platform, so output is identical everywhere
    // and never carries a BOM.
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly string Usage =
        $"""
        inu {ProductInfo.Version}: a curl-shaped HTTP client that remembers what you sent.

        Usage:
          inu --version   Print the version and exit.
          inu --help      Print this help and exit.

        `inu send` and the other commands are not built yet.

        """;

    public static int Run(IReadOnlyList<string> args, Stream stdout, Stream stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (args.Count == 0)
        {
            Write(stderr, Usage);
            return ExitCodes.UsageError;
        }

        var first = args[0];
        if (args.Count == 1 && first == "--version")
        {
            Write(stdout, $"inu {ProductInfo.Version}\n");
            return ExitCodes.Success;
        }

        if (args.Count == 1 && first is "--help" or "-h")
        {
            Write(stdout, Usage);
            return ExitCodes.Success;
        }

        // Name the first thing we didn't understand, and say what to do instead.
        var unknown = first is "--version" or "--help" or "-h" ? args[1] : first;
        var kind = unknown.StartsWith('-') ? "option" : "command";
        Write(stderr, $"inu: unknown {kind} '{unknown}'. Run 'inu --help' to see what is supported.\n");
        return ExitCodes.UsageError;
    }

    private static void Write(Stream stream, string text)
    {
        stream.Write(Utf8NoBom.GetBytes(text));
        stream.Flush();
    }
}
