using System.Collections.Concurrent;
using System.Text;

namespace Inu.Testing;

/// <summary>
/// An OAuth 2.0 token endpoint on the loopback server, for M11b's tests (decision 133): it keeps
/// every request exactly as it arrived and answers each with what <see cref="Answer"/> says for
/// it, a token by default. No test needs a real authorization server.
/// </summary>
public sealed class FakeTokenEndpoint
{
    private readonly ConcurrentQueue<string> _requests = new();
    private int _count;

    public FakeTokenEndpoint(LoopbackServer server, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(server);
        Path = path ?? $"/token/{Guid.NewGuid():N}";
        Url = server.Url(Path);
        server.Route(Path, async context =>
        {
            var raw = await LoopbackServer.RawRequestAsync(context).ConfigureAwait(false);
            _requests.Enqueue(Encoding.UTF8.GetString(raw));
            var n = Interlocked.Increment(ref _count);
            var (status, body) = Answer(n);
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Response.ContentLength = bytes.Length;
            await context.Response.Body.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
        });
    }

    public string Path { get; }

    /// <summary><c>http://127.0.0.1:port/token/…</c>.</summary>
    public string Url { get; }

    /// <summary>The answer to the <c>n</c>th request (from 1): <c>tok-n</c>, good for an hour, by default.</summary>
    public Func<int, (int Status, string Body)> Answer { get; set; } = n => (200, Token($"tok-{n}", expiresIn: 3600));

    /// <summary>Every request so far, as it arrived: request line, headers, and body.</summary>
    public IReadOnlyList<string> Requests => [.. _requests];

    public int Count => Volatile.Read(ref _count);

    /// <summary>A token endpoint's JSON answer.</summary>
    public static string Token(string accessToken, int? expiresIn = null, string? refreshToken = null) =>
        "{\"access_token\":\"" + accessToken + "\",\"token_type\":\"Bearer\""
        + (expiresIn is { } seconds ? ",\"expires_in\":" + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")
        + (refreshToken is null ? "" : ",\"refresh_token\":\"" + refreshToken + "\"")
        + "}";
}

/// <summary>A clock a test moves by hand, for tokens that expire; timers and timestamps stay the system's.</summary>
public sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>The clock's local time zone: UTC unless a test says otherwise, so what's shown in local time is the same on every machine.</summary>
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Utc;

    public override TimeZoneInfo LocalTimeZone => Zone;

    public void Advance(TimeSpan by) => _now += by;
}
