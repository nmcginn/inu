namespace Inu.Core.Http;

/// <summary>Everything one send produced: how it ended, every hop, and a message when it failed.</summary>
public sealed record SendResult(SendOutcome Outcome, IReadOnlyList<Exchange> Exchanges, string? ErrorMessage)
{
    public bool Succeeded => Outcome == SendOutcome.Completed;

    /// <summary>The last hop's response: the final one when <see cref="Succeeded"/>, otherwise whatever arrived last.</summary>
    public ReceivedResponse? Response => Exchanges.Count == 0 ? null : Exchanges[^1].Response;

    /// <summary>Redirects followed before the final hop.</summary>
    public int RedirectCount => Math.Max(0, Exchanges.Count - 1);
}
