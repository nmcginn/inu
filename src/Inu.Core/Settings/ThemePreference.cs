namespace Inu.Core.Settings;

/// <summary>
/// How the GUI chooses between its light and dark looks: as the operating system does (the
/// default), or always one of them. The CLI doesn't read it: a terminal has its own colours.
/// </summary>
public enum ThemePreference
{
    System,
    Light,
    Dark,
}
