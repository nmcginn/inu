using Inu.Cli.History;
using Inu.Core.Handoff;
using Inu.Core.History;

namespace Inu.Cli.Open;

/// <summary>
/// <c>inu open [id]</c> (PLAN §4.3, decision 80): checks the entry is in history, hands its id to
/// the running INU over the pipe, or starts INU on it when nothing is listening. Quiet when it
/// works, like the rest of inu: the window coming up is the answer.
/// </summary>
internal static class OpenCommand
{
    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliHost host, CancellationToken cancellationToken)
    {
        string? typed = null;
        foreach (var arg in args)
        {
            if (arg is "-h" or "--help")
            {
                Text.Write(host.Stdout, Help);
                return ExitCodes.Success;
            }

            if (arg.StartsWith('-') && arg.Length > 1)
            {
                Text.Error(host, $"'inu open' has no option '{arg}'. It takes a history id, or nothing for the latest entry; run 'inu open --help' for more.");
                return ExitCodes.UsageError;
            }

            if (typed is not null)
            {
                Text.Error(host, $"'inu open' opens one entry at a time; got '{typed}' and '{arg}'. Run it once for each.");
                return ExitCodes.UsageError;
            }

            typed = arg;
        }

        // inu history prints ids in lowercase; take them as typed in either case.
        var id = typed?.ToLowerInvariant();
        if (id is not null && !HistoryIds.IsWellFormed(id))
        {
            Text.Error(host, $"'{typed}' isn't a history id. Ids are 8 characters of 0-9 and a-f, as 'inu history' lists them.");
            return ExitCodes.UsageError;
        }

        if (CliHistory.Open(host) is not { } store)
        {
            Text.Error(host, CliHistory.NoDirectory);
            return ExitCodes.UsageError;
        }

        try
        {
            // Only the summary: checking an entry exists never reads its bodies.
            var listed = await store.ListAsync(new HistoryFilter { Id = id, Limit = 1 }, cancellationToken).ConfigureAwait(false);
            if (!listed.Succeeded)
            {
                Text.Error(host, listed.Error!);
                return ExitCodes.UsageError;
            }

            if (listed.Entries.Count == 0)
            {
                Text.Error(host, id is null
                    ? "history is empty, so there is nothing to open. Send a request with 'inu send' first."
                    : $"there is no history entry '{id}'. Run 'inu history' to see the ids, or 'inu open' for the latest entry.");
                return ExitCodes.UsageError;
            }

            id = listed.Entries[0].Id;

            // On Windows a running INU may only come to the front if inu lets it.
            host.BeforeHandingOff?.Invoke();

            var delivery = host.OpenEndpoint is { } endpoint
                ? await OpenClient.SendAsync(endpoint, id, cancellationToken).ConfigureAwait(false)
                : new OpenDelivery(OpenDeliveryStatus.NoListener);
            switch (delivery.Status)
            {
                case OpenDeliveryStatus.Delivered:
                    return ExitCodes.Success;
                case OpenDeliveryStatus.Cancelled:
                    return ExitCodes.Cancelled;
                case OpenDeliveryStatus.Failed:
                    Text.Error(host, delivery.Error!);
                    return ExitCodes.UsageError;
            }

            var launch = GuiLaunch.For(host.Platform, host.InuDirectory, id);
            if (await host.LaunchGui(launch, cancellationToken).ConfigureAwait(false) is { } failed)
            {
                Text.Error(host, failed);
                return ExitCodes.UsageError;
            }

            return ExitCodes.Success;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExitCodes.Cancelled;
        }
    }

    public const string Help =
        """
        Usage: inu open [id]

        Opens a history entry in the INU app: the entry with this id, as 'inu history'
        lists it, or the most recent one without an id. A running INU opens it in a
        tab and comes to the front; otherwise inu starts INU on it.

        Options:
          -h, --help   Print this help.

        """;
}
