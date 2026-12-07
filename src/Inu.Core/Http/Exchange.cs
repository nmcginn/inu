namespace Inu.Core.Http;

/// <summary>
/// One request and what came back for it. A send that follows redirects records one exchange per hop.
/// </summary>
/// <param name="Request">The request this hop sent. For a redirect hop this is the engine's rewrite
/// (see decision 29), shown here so nothing about it is silent.</param>
/// <param name="RequestHead">The exact bytes of the request line and headers written to the connection,
/// or empty if the hop failed before writing.</param>
/// <param name="Response">The response, or <c>null</c> if the hop failed before a complete one arrived.</param>
/// <param name="Timings">Where the time went.</param>
/// <param name="RemoteAddress">The address connected to, e.g. <c>127.0.0.1:8080</c>, or <c>null</c> before connecting.</param>
public sealed record Exchange(
    RequestSpec Request,
    ReadOnlyMemory<byte> RequestHead,
    ReceivedResponse? Response,
    PhaseTimings Timings,
    string? RemoteAddress);
