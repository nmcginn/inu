namespace Inu.Core.Settings;

/// <summary>
/// How much room the GUI gives its controls (decision 150): Compact, the default since decision
/// 119, for the small screens INU is for, or Comfortable, Fluent's normal density with INU's own
/// spacing scaled to match. The CLI doesn't read it.
/// </summary>
public enum DensityPreference
{
    Compact,
    Comfortable,
}
