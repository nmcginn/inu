using Inu.Cli.History;
using Inu.Core.Collections;
using Inu.Core.History;

namespace Inu.Cli.Save;

/// <summary>
/// <c>inu save &lt;id&gt; --to &lt;collection&gt;/&lt;folder&gt;/&lt;name&gt;</c> (PLAN §4.3, decision 91): a history
/// entry into a Bruno collection as a new request file. Prints the file's path; every secret left
/// out and every way the saved request differs from the one sent goes to stderr.
/// </summary>
internal static class SaveCommand
{
    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliHost host, CancellationToken cancellationToken)
    {
        string? typed = null;
        string? to = null;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg is "-h" or "--help")
            {
                Text.Write(host.Stdout, Help);
                return ExitCodes.Success;
            }

            if (arg == "--to")
            {
                if (i + 1 >= args.Count)
                {
                    Text.Error(host, "--to needs the request's place: --to <collection>/<folder>/<name>.");
                    return ExitCodes.UsageError;
                }

                if (to is not null)
                {
                    Text.Error(host, "--to is given twice. Save to one place at a time.");
                    return ExitCodes.UsageError;
                }

                to = args[++i];
                continue;
            }

            if (arg.StartsWith("--to=", StringComparison.Ordinal))
            {
                if (to is not null)
                {
                    Text.Error(host, "--to is given twice. Save to one place at a time.");
                    return ExitCodes.UsageError;
                }

                to = arg["--to=".Length..];
                continue;
            }

            if (arg.StartsWith('-') && arg.Length > 1)
            {
                Text.Error(host, $"'inu save' has no option '{arg}'. It takes a history id and --to <collection>/<folder>/<name>; run 'inu save --help' for more.");
                return ExitCodes.UsageError;
            }

            if (typed is not null)
            {
                Text.Error(host, $"'inu save' saves one entry at a time; got '{typed}' and '{arg}'. Run it once for each.");
                return ExitCodes.UsageError;
            }

            typed = arg;
        }

        if (typed is null)
        {
            Text.Error(host, "'inu save' needs the id of the entry to save, as 'inu history' lists it: inu save <id> --to <collection>/<folder>/<name>.");
            return ExitCodes.UsageError;
        }

        var id = typed.ToLowerInvariant();
        if (!HistoryIds.IsWellFormed(id))
        {
            Text.Error(host, $"'{typed}' isn't a history id. Ids are 8 characters of 0-9 and a-f, as 'inu history' lists them.");
            return ExitCodes.UsageError;
        }

        if (to is null || to.Length == 0)
        {
            Text.Error(host, "'inu save' needs to know where the request goes: add --to <collection>/<folder>/<name>.");
            return ExitCodes.UsageError;
        }

        if (CliHistory.Open(host) is not { } store)
        {
            Text.Error(host, CliHistory.NoDirectory);
            return ExitCodes.UsageError;
        }

        try
        {
            var got = await store.GetAsync(id, cancellationToken).ConfigureAwait(false);
            if (got.Entry is not { } entry)
            {
                Text.Error(host, got.Error ?? $"there is no history entry '{id}'. Run 'inu history' to see the ids.");
                return ExitCodes.UsageError;
            }

            using (entry)
            {
                // The name is the text after the last separator exactly as typed: resolving the whole
                // path would let Windows drop a trailing dot or space and save under another name.
                var name = Path.GetFileName(to);
                var folder = Path.GetFullPath(to[..^name.Length] is { Length: > 0 } typedFolder ? typedFolder : ".", host.WorkingDirectory);
                var saved = await CollectionSaver.SaveHistoryEntryAsync(entry, folder, name, host.FileSystem, cancellationToken).ConfigureAwait(false);
                if (!saved.Saved)
                {
                    Text.Error(host, saved.Error!);
                    return ExitCodes.UsageError;
                }

                foreach (var note in saved.Notes)
                {
                    Text.Write(host.Stderr, $"inu: note: {note}\n");
                }

                Text.Write(host.Stdout, saved.FilePath + "\n");
                return ExitCodes.Success;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExitCodes.Cancelled;
        }
    }

    public const string Help =
        """
        Usage: inu save <id> --to <collection>/<folder>/<name>

        Saves a history entry into a Bruno collection as a new request, written as
        Bruno writes it: <name>.yml in the folder named in an OpenCollection YAML
        collection, or <name>.bru in a .bru one. The folder must exist; the request
        must not. Prints the new file's path.

        A body that isn't UTF-8 text is saved as a file of its own under data/ at the
        collection's root, which the request sends with the Content-Type it was sent
        with, as is text a .bru file can't keep exactly (CR LF line breaks, or a
        blank first line). Nothing already there is replaced.

        The values of Authorization, Proxy-Authorization, and Cookie are never
        written: each becomes a variable, such as {{authorization}}, to set in an
        environment. Anything else the saved request would send differently from the
        entry is listed on stderr.

        Options:
          --to <path>   The collection's folder, a folder inside it, and the name:
                        api/users/Get user saves 'Get user.yml' (or .bru)
                        in api/users.
          -h, --help    Print this help.

        """;
}
