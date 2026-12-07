namespace Inu.Cli;

/// <summary>PLAN §4.3's exit codes, and nothing else (decision 32).</summary>
public static class ExitCodes
{
    public const int Success = 0;

    /// <summary>
    /// Something the user has to change before trying again: a usage error, a request INU can't send
    /// as written, an input file it can't read, an output it can't write, or a binary body headed to
    /// a terminal.
    /// </summary>
    public const int UsageError = 1;

    /// <summary>DNS, connect, TLS, timeout, a dropped or malformed response, or a redirect chain cut short.</summary>
    public const int TransportFailure = 2;

    /// <summary>A 4xx or 5xx response with <c>-f</c>.</summary>
    public const int HttpError = 3;

    /// <summary>Ctrl+C, the shell's convention for SIGINT (128 + 2).</summary>
    public const int Cancelled = 130;
}
