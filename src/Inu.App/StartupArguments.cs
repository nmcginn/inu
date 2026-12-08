namespace Inu.App;

/// <summary>What INU's own command line can say. Today one thing: <c>--open &lt;id&gt;</c>, which <c>inu open</c> launches it with.</summary>
internal static class StartupArguments
{
    /// <summary>
    /// The value after <c>--open</c>, as given, for the window to open (and to report if it isn't an
    /// id); an empty string when <c>--open</c> is last; <c>null</c> without it. Anything else on the
    /// command line is left alone, as before.
    /// </summary>
    public static string? OpenId(IReadOnlyList<string>? args)
    {
        if (args is null)
        {
            return null;
        }

        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "--open")
            {
                return i + 1 < args.Count ? args[i + 1] : "";
            }
        }

        return null;
    }
}
