namespace Inu.Core.History;

/// <summary>The operating systems whose data directory conventions <see cref="HistoryLocation"/> knows.</summary>
public enum HostPlatform
{
    Windows,
    MacOS,
    Linux,
}

/// <summary>Where history lives by default (PLAN §4.4). Pure: the caller passes the platform and the environment.</summary>
public static class HistoryLocation
{
    public const string DatabaseFileName = "history.db";

    public const string BodiesDirectoryName = "bodies";

    public static HostPlatform CurrentPlatform =>
        OperatingSystem.IsWindows() ? HostPlatform.Windows
        : OperatingSystem.IsMacOS() ? HostPlatform.MacOS
        : HostPlatform.Linux;

    /// <summary>
    /// <c>%LOCALAPPDATA%\INU</c> on Windows, <c>~/Library/Application Support/INU</c> on macOS, and on
    /// Linux (a development platform, not a target) <c>$XDG_DATA_HOME/inu</c>, else <c>~/.local/share/inu</c>.
    /// <c>null</c> when the environment doesn't say where home is. Joined with that platform's
    /// separator, not the running one's, so the answer doesn't depend on where it's asked.
    /// </summary>
    public static string? DefaultDirectory(HostPlatform platform, Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        string? Set(string name) => getEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

        switch (platform)
        {
            case HostPlatform.Windows:
                return Set("LOCALAPPDATA") is { } local ? Join('\\', local, "INU") : null;
            case HostPlatform.MacOS:
                return Set("HOME") is { } home ? Join('/', home, "Library", "Application Support", "INU") : null;
            default:
                // The XDG spec says a relative XDG_DATA_HOME is invalid and is ignored.
                if (Set("XDG_DATA_HOME") is { } data && data.StartsWith('/'))
                {
                    return Join('/', data, "inu");
                }

                return Set("HOME") is { } linuxHome ? Join('/', linuxHome, ".local", "share", "inu") : null;
        }
    }

    /// <summary>Like <see cref="Path.Join(string, string)"/>, with the target platform's separator.</summary>
    private static string Join(char separator, string first, params string[] rest)
    {
        var path = first.TrimEnd(separator);
        foreach (var part in rest)
        {
            path += separator + part;
        }

        return path;
    }
}
