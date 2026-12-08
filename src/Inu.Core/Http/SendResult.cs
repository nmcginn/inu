namespace Inu.Core.Http;

/// <summary>Everything one send produced: how it ended, every hop, and a message when it failed.</summary>
/// <remarks>
/// It owns its response bodies, and a body over the spill threshold is a temporary file: dispose the
/// result once nothing needs them, history's save included, and the files go (decision 69).
/// </remarks>
public sealed record SendResult(SendOutcome Outcome, IReadOnlyList<Exchange> Exchanges, string? ErrorMessage) : IDisposable
{
    public bool Succeeded => Outcome == SendOutcome.Completed;

    /// <summary>The last hop's response: the final one when <see cref="Succeeded"/>, otherwise whatever arrived last.</summary>
    public ReceivedResponse? Response => Exchanges.Count == 0 ? null : Exchanges[^1].Response;

    /// <summary>Redirects followed before the final hop.</summary>
    public int RedirectCount => Math.Max(0, Exchanges.Count - 1);

    /// <summary>Closes every hop's response bodies, the proxies' answers included, which removes any temporary files.</summary>
    public void Dispose()
    {
        foreach (var exchange in Exchanges)
        {
            exchange.Response?.Body.Dispose();
            exchange.Tunnel?.Response?.Body.Dispose();
        }
    }
}
