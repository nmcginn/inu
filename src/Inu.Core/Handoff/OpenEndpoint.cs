using System.Globalization;
using System.Text;
using Inu.Core.History;

namespace Inu.Core.Handoff;

/// <summary>
/// Where the GUI listens for <c>inu open</c> (decision 80). Pure: both front ends pass the platform,
/// the user, and the data directory, and get the same answer.
/// </summary>
public static class OpenEndpoint
{
    /// <summary>The socket's name in the data directory on macOS and Linux.</summary>
    public const string SocketFileName = "inu.sock";

    /// <summary>
    /// The longest socket path used. macOS allows 104 bytes and Linux 108, counting the terminating
    /// NUL; 100 leaves room on both.
    /// </summary>
    public const int MaxSocketPathBytes = 100;

    /// <summary>
    /// On Windows, the named pipe <c>inu-&lt;user&gt;</c>, as PLAN says. On macOS and Linux, where .NET's
    /// named pipe is a Unix socket, <c>inu.sock</c> in the history directory both front ends already
    /// agree on, rather than <c>inu-&lt;user&gt;</c> in the temporary directory: a shell with its own
    /// <c>TMPDIR</c> (nix, some SSH sessions) would look for the GUI in the wrong place. Without a data
    /// directory, or when the path is too long for a socket, it falls back to <c>inu-&lt;user&gt;</c>.
    /// </summary>
    public static string For(HostPlatform platform, string userName, string? dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(userName);
        var pipeName = "inu-" + Escape(userName);
        if (platform == HostPlatform.Windows || string.IsNullOrEmpty(dataDirectory) || !dataDirectory.StartsWith('/'))
        {
            return pipeName;
        }

        var socket = dataDirectory.TrimEnd('/') + "/" + SocketFileName;
        return Encoding.UTF8.GetByteCount(socket) <= MaxSocketPathBytes ? socket : pipeName;
    }

    /// <summary>
    /// The user name as a pipe or file name: letters, digits, <c>.</c> and <c>-</c> as they are, and
    /// every other byte of its UTF-8 as <c>_</c> and two hex digits, so no two users share a name
    /// and nothing in it is a path separator.
    /// </summary>
    private static string Escape(string userName)
    {
        if (userName.Length == 0)
        {
            return "_";
        }

        var escaped = new StringBuilder(userName.Length);
        foreach (var b in Encoding.UTF8.GetBytes(userName))
        {
            if (char.IsAsciiLetterOrDigit((char)b) || b is (byte)'.' or (byte)'-')
            {
                escaped.Append((char)b);
            }
            else
            {
                escaped.Append('_').Append(b.ToString("x2", CultureInfo.InvariantCulture));
            }
        }

        return escaped.ToString();
    }
}
