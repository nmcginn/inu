namespace Inu.Core.Collections;

/// <summary>How a list of rows in a file (headers, parameters, form fields) becomes another, for both formats' edits in place (decisions 117, 121).</summary>
internal static class RowAlignment
{
    /// <summary>
    /// Which rows of <paramref name="before"/> are kept (in order, by the longest run that reads the
    /// same), and between them which are changed in place, removed, or added. Each step is an old
    /// row, a new row, or both: kept or changed.
    /// </summary>
    public static List<(int? From, int? To)> Align<T>(IReadOnlyList<T> before, IReadOnlyList<T> now)
    {
        var lengths = new int[before.Count + 1, now.Count + 1];
        for (var i = before.Count - 1; i >= 0; i--)
        {
            for (var j = now.Count - 1; j >= 0; j--)
            {
                lengths[i, j] = EqualityComparer<T>.Default.Equals(before[i], now[j]) ? lengths[i + 1, j + 1] + 1 : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        var steps = new List<(int?, int?)>();
        var oldGap = new List<int>();
        var newGap = new List<int>();
        void Flush()
        {
            // Between two kept rows, rows changed in place pair up first; the rest are removed or added.
            var paired = Math.Min(oldGap.Count, newGap.Count);
            for (var k = 0; k < paired; k++)
            {
                steps.Add((oldGap[k], newGap[k]));
            }

            steps.AddRange(oldGap.Skip(paired).Select(o => ((int?)o, (int?)null)));
            steps.AddRange(newGap.Skip(paired).Select(n => ((int?)null, (int?)n)));
            oldGap.Clear();
            newGap.Clear();
        }

        int a = 0, b = 0;
        while (a < before.Count || b < now.Count)
        {
            if (a < before.Count && b < now.Count && EqualityComparer<T>.Default.Equals(before[a], now[b]))
            {
                Flush();
                steps.Add((a++, b++));
            }
            else if (b >= now.Count || (a < before.Count && lengths[a + 1, b] >= lengths[a, b + 1]))
            {
                oldGap.Add(a++);
            }
            else
            {
                newGap.Add(b++);
            }
        }

        Flush();
        return steps;
    }
}
