namespace Inu.App.ViewModels;

/// <summary>
/// Sizes the slices <see cref="ResponseViewModel"/> appends to a document, so each holds the UI
/// thread for about <see cref="ResponseViewModel.SliceBudgetMs"/> on whatever machine it runs on.
/// Each slice is sized from the characters the last one actually inserted and how long that took:
/// sizing by a count of lines that the character cap then cut short meant the cap set every slice,
/// however long it took (10 to 39 ms, and up to 108 ms, on CI's Intel macOS runner; decision 90).
/// </summary>
internal struct AppendSlices
{
    /// <summary>The first slice: about 1,000 lines of pretty-printed JSON.</summary>
    internal const int FirstChars = 16 * 1024;

    /// <summary>The smallest slice, so one slow slice (a collection, a busy machine) doesn't leave the rest crawling in.</summary>
    internal const int MinChars = 1024;

    /// <summary>
    /// The largest slice: 64 KB of string, under the 85 KB at which .NET puts an object on the large
    /// object heap, whose churn brings on full collections that pause the UI thread (decision 68).
    /// </summary>
    internal const int MaxChars = 32 * 1024;

    /// <summary>Never more than <see cref="MaxChars"/> times the budget over this, so one unmeasurably fast slice can't jump to the cap.</summary>
    private const double ShortestMeasuredMs = 0.25;

    public AppendSlices()
    {
        Chars = FirstChars;
    }

    /// <summary>How many characters the next slice takes at most.</summary>
    public int Chars { get; private set; }

    /// <summary>
    /// Where the slice starting at <paramref name="position"/> ends: just after the last line break
    /// within <see cref="Chars"/>, so whole lines go in together, or, in a line longer than that, at
    /// <see cref="Chars"/>, never between the two halves of a surrogate pair.
    /// </summary>
    public readonly int End(string text, int position)
    {
        var limit = (int)Math.Min(text.Length, (long)position + Chars);
        if (limit == text.Length)
        {
            return limit;
        }

        var newline = text.LastIndexOf('\n', limit - 1, limit - position);
        if (newline >= 0)
        {
            return newline + 1;
        }

        return char.IsHighSurrogate(text[limit - 1]) && limit - 1 > position ? limit - 1 : limit;
    }

    /// <summary>Sizes the next slice from the last: <paramref name="insertedChars"/> took <paramref name="elapsedMs"/>.</summary>
    public void Took(int insertedChars, double elapsedMs) =>
        Chars = (int)Math.Clamp(insertedChars * ResponseViewModel.SliceBudgetMs / Math.Max(elapsedMs, ShortestMeasuredMs), MinChars, MaxChars);
}
