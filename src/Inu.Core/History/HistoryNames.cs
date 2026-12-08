using Inu.Core.Http;

namespace Inu.Core.History;

/// <summary>
/// How enums are spelled in the database. Spelled out rather than taken from the member names, so
/// renaming a Core member can't change what an older or newer INU reads.
/// </summary>
internal static class HistoryNames
{
    private static readonly (SendOutcome Value, string Name)[] Outcomes =
    [
        (SendOutcome.Completed, "completed"),
        (SendOutcome.InvalidRequest, "invalidRequest"),
        (SendOutcome.DnsFailed, "dnsFailed"),
        (SendOutcome.ConnectFailed, "connectFailed"),
        (SendOutcome.TlsFailed, "tlsFailed"),
        (SendOutcome.TimedOut, "timedOut"),
        (SendOutcome.Cancelled, "cancelled"),
        (SendOutcome.ConnectionLost, "connectionLost"),
        (SendOutcome.ProtocolError, "protocolError"),
        (SendOutcome.RedirectStopped, "redirectStopped"),
        (SendOutcome.TunnelFailed, "tunnelFailed"),
        (SendOutcome.TempFileFailed, "tempFileFailed"),
    ];

    private static readonly (ContentDecoding Value, string Name)[] Decodings =
    [
        (ContentDecoding.NotEncoded, "notEncoded"),
        (ContentDecoding.Decoded, "decoded"),
        (ContentDecoding.Skipped, "skipped"),
        (ContentDecoding.Unsupported, "unsupported"),
        (ContentDecoding.Failed, "failed"),
    ];

    public static string Of(SendOutcome outcome) => Outcomes.First(o => o.Value == outcome).Name;

    public static string Of(ContentDecoding decoding) => Decodings.First(d => d.Value == decoding).Name;

    public static string Of(HistorySource source) => source == HistorySource.Gui ? "gui" : "cli";

    public static SendOutcome Outcome(string name) =>
        Outcomes.FirstOrDefault(o => o.Name == name) is { Name: not null } match
            ? match.Value
            : throw new FormatException($"Unknown outcome '{name}' in the history database.");

    public static ContentDecoding Decoding(string name) =>
        Decodings.FirstOrDefault(d => d.Name == name) is { Name: not null } match
            ? match.Value
            : throw new FormatException($"Unknown decoding '{name}' in the history database.");

    public static HistorySource Source(string name) => name == "gui" ? HistorySource.Gui : HistorySource.Cli;
}
