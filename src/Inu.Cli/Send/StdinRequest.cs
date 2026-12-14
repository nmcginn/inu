using Inu.Core.Curl;

namespace Inu.Cli.Send;

/// <summary>
/// Core's <see cref="RequestBuilder"/> for <c>inu send</c>: the current directory for <c>@file</c>,
/// the environment for proxies, and stdin for <c>@-</c>, read first on a thread of its own.
/// </summary>
internal static class StdinRequest
{
    public static async Task<BuildOutcome> BuildAsync(SendArguments args, CliHost host, CancellationToken cancellationToken)
    {
        // `@-` waits on stdin, possibly a terminal the user hasn't typed into, and a console read
        // blocks its thread whatever API is used (the console stream's ReadAsync completes
        // synchronously). So the read gets a background thread of its own, rather than holding a
        // pool thread for as long as the user takes to type, and inu waits on it under the token:
        // Ctrl+C ends inu at once, abandoning the read.
        var stdin = ReadOnlyMemory<byte>.Empty;
        if (RequestBuilder.UsesStdin(args))
        {
            try
            {
                stdin = await ReadToEndOnOwnThread(host.Stdin).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new BuildOutcome(null, null, Cancelled: true);
            }
            catch (IOException e)
            {
                return BuildOutcome.Failed($"couldn't read the body from stdin for @- ({e.Message}).");
            }
        }

        var inputs = new CurlInputs
        {
            Files = host.FileSystem,
            WorkingDirectory = host.WorkingDirectory,
            Stdin = stdin,
            Environment = host.GetEnvironmentVariable,
        };
        return await RequestBuilder.BuildAsync(args, inputs, cancellationToken).ConfigureAwait(false);
    }

    private static Task<byte[]> ReadToEndOnOwnThread(Stream stream)
    {
        var done = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Thread(() =>
        {
            try
            {
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                done.TrySetResult(copy.ToArray());
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                done.TrySetException(new IOException(e.Message, e));
            }
        })
        {
            IsBackground = true,
            Name = "inu stdin",
        };
        reader.Start();
        return done.Task;
    }
}
