using Inu.Cli.History;
using Inu.Cli.Open;
using Inu.Cli.Run;
using Inu.Cli.Save;
using Inu.Cli.Send;
using Inu.Core;

namespace Inu.Cli;

/// <summary>
/// The <c>inu</c> entry point: argv in, bytes out, exit code back. Commands are routed by hand
/// rather than with System.CommandLine (decision 31).
/// </summary>
public static class CliApp
{
    private static readonly string[] Commands = ["send", "run", "history", "open", "save"];

    private static readonly string Usage =
        $"""
        inu {ProductInfo.Version}: a curl-shaped HTTP client that remembers what you sent.

        Usage:
          inu send [options] <url>   Send a request with curl's options. See 'inu send --help'.
          inu run <file> [--env <name>]
                                     Send a request from a Bruno collection, its variables
                                     filled in. See 'inu run --help'.
          inu history [options]      List the requests you've sent. See 'inu history --help'.
          inu open [id]              Open a sent request in the INU app, the latest without an id.
          inu save <id> --to <path>  Save a sent request into a Bruno collection. See 'inu save --help'.
          inu --version              Print the version and exit.
          inu --help                 Print this help and exit.

        """;

    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliHost host, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(host);

        if (args.Count == 0)
        {
            Text.Write(host.Stderr, Usage);
            return ExitCodes.UsageError;
        }

        var first = args[0];
        if (first == "send")
        {
            return await SendCommand.RunAsync([.. args.Skip(1)], host, cancellationToken).ConfigureAwait(false);
        }

        if (first == "run")
        {
            return await RunCommand.RunAsync([.. args.Skip(1)], host, cancellationToken).ConfigureAwait(false);
        }

        if (first == "history")
        {
            return await HistoryCommand.RunAsync([.. args.Skip(1)], host, cancellationToken).ConfigureAwait(false);
        }

        if (first == "open")
        {
            return await OpenCommand.RunAsync([.. args.Skip(1)], host, cancellationToken).ConfigureAwait(false);
        }

        if (first == "save")
        {
            return await SaveCommand.RunAsync([.. args.Skip(1)], host, cancellationToken).ConfigureAwait(false);
        }

        if (args.Count == 1 && first == "--version")
        {
            Text.Write(host.Stdout, $"inu {ProductInfo.Version}\n");
            return ExitCodes.Success;
        }

        if (args.Count == 1 && first is "--help" or "-h")
        {
            Text.Write(host.Stdout, Usage);
            return ExitCodes.Success;
        }

        // Name the first thing we didn't understand, and say what to do instead.
        var unknown = first is "--version" or "--help" or "-h" ? args[1] : first;
        if (unknown.StartsWith('-'))
        {
            Text.Error(host, $"unknown option '{unknown}'. Run 'inu --help' to see what is supported.");
        }
        else
        {
            var nearest = Commands.FirstOrDefault(c => IsNear(c, unknown));
            var suggestion = nearest is null ? "" : $" Did you mean '{nearest}'?";
            Text.Error(host, $"unknown command '{unknown}'.{suggestion} Run 'inu --help' to see what is supported.");
        }

        return ExitCodes.UsageError;
    }

    /// <summary>A typo of <paramref name="command"/>: same letters in another order, or one letter off.</summary>
    private static bool IsNear(string command, string typed) =>
        typed.Length > 1
        && (string.Concat(typed.Order()) == string.Concat(command.Order())
            || (typed.Length == command.Length && typed.Zip(command).Count(p => p.First != p.Second) == 1));
}
