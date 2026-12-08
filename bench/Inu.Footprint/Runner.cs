using System.Diagnostics;
using System.Text;

namespace Inu.Footprint;

/// <summary>Starts the binaries under test with their data and temporary directories in a scratch folder, never the user's.</summary>
internal static class Runner
{
    private static readonly string[] ProxyVariables = ["http_proxy", "https_proxy", "HTTPS_PROXY", "all_proxy", "ALL_PROXY", "no_proxy", "NO_PROXY"];

    public static ProcessStartInfo StartInfo(string executable, string home, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        // History in the scratch folder on every platform (PLAN §4.4), and bodies over 8 MB too (decision 70).
        foreach (var name in new[] { "HOME", "XDG_DATA_HOME", "LOCALAPPDATA", "TMPDIR", "TEMP", "TMP" })
        {
            start.Environment[name] = home;
        }

        // The machine's proxy would send loopback requests elsewhere (decision 56).
        foreach (var name in ProxyVariables)
        {
            start.Environment.Remove(name);
        }

        start.Environment.Remove("INU_NO_HISTORY");
        start.Environment.Remove("INU_HISTORY_FULL_BODIES");
        return start;
    }

    public static double Median(IReadOnlyList<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2;
    }

    public static long FileBytes(string path) => new FileInfo(path).Length;

    /// <summary>Everything under <paramref name="directory"/>, as it would be copied onto a machine.</summary>
    public static long DirectoryBytes(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
}
