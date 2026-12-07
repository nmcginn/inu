using System.Net;
using Inu.Core.Http;

namespace Inu.Testing;

/// <summary>Resolves only the names a test gives it, so no DNS query leaves the machine.</summary>
public sealed class FakeHostResolver : IHostResolver
{
    private readonly Dictionary<string, IPAddress[]> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _queries = [];

    /// <summary>Every name asked for, in order.</summary>
    public IReadOnlyList<string> Queries
    {
        get
        {
            lock (_queries)
            {
                return [.. _queries];
            }
        }
    }

    /// <summary>A resolver where <c>localhost</c> and the given names all point at 127.0.0.1.</summary>
    public static FakeHostResolver Loopback(params string[] names)
    {
        var resolver = new FakeHostResolver().Map("localhost", IPAddress.Loopback);
        foreach (var name in names)
        {
            resolver.Map(name, IPAddress.Loopback);
        }

        return resolver;
    }

    public FakeHostResolver Map(string name, params IPAddress[] addresses)
    {
        _names[name] = addresses;
        return this;
    }

    public Task<HostResolution> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        lock (_queries)
        {
            _queries.Add(host);
        }

        return Task.FromResult(_names.TryGetValue(host, out var addresses)
            ? HostResolution.Of(addresses)
            : HostResolution.Failed("Name or service not known"));
    }
}

/// <summary>A resolver whose behaviour a test writes inline, e.g. one that never answers.</summary>
public sealed class DelegateHostResolver(Func<string, CancellationToken, Task<HostResolution>> resolve) : IHostResolver
{
    public Task<HostResolution> ResolveAsync(string host, CancellationToken cancellationToken) => resolve(host, cancellationToken);
}
