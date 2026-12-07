using System.Net;

namespace Inu.Core.Http;

/// <summary>
/// Turns a host name into addresses. Injected so tests can map names to loopback, and fail
/// resolution on purpose, without a DNS query leaving the machine.
/// </summary>
public interface IHostResolver
{
    /// <summary>Resolves <paramref name="host"/>. A failure is a value with a reason, not an exception.</summary>
    Task<HostResolution> ResolveAsync(string host, CancellationToken cancellationToken);
}

/// <summary>Addresses in the order to try them, or why there are none.</summary>
public sealed record HostResolution(IReadOnlyList<IPAddress> Addresses, string? FailureReason)
{
    public static HostResolution Of(params IPAddress[] addresses) => new(addresses, null);

    public static HostResolution Failed(string reason) => new([], reason);
}

/// <summary>The operating system's resolver (<see cref="Dns"/>), as curl and the browser would use.</summary>
public sealed class SystemHostResolver : IHostResolver
{
    public async Task<HostResolution> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
            return addresses.Length == 0 ? HostResolution.Failed("no addresses") : HostResolution.Of(addresses);
        }
        catch (System.Net.Sockets.SocketException e)
        {
            return HostResolution.Failed(e.Message);
        }
    }
}
