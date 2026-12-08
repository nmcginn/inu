using System.Text;
using Inu.App.ViewModels;

namespace Inu.App.Tests;

/// <summary>
/// The rest of a preview goes into the editor in slices of about 8 ms each, on a slow machine as
/// on a fast one (decisions 68 and 90). These drive the sizing with simulated machines, so the
/// numbers don't depend on the one running the tests.
/// </summary>
public sealed class AppendSlicesTests
{
    [Fact]
    public void A_slice_that_overran_its_budget_makes_the_next_one_smaller_even_at_the_cap()
    {
        var slices = new AppendSlices();
        slices.Took(AppendSlices.MaxChars, elapsedMs: 2);
        Assert.Equal(AppendSlices.MaxChars, slices.Chars);

        // A full slice that took four times the budget: the next is a quarter of the cap. Sizing by
        // a line count the cap had already cut left every slice at the cap, however long it took.
        slices.Took(AppendSlices.MaxChars, elapsedMs: 4 * ResponseViewModel.SliceBudgetMs);
        Assert.Equal(AppendSlices.MaxChars / 4, slices.Chars);
    }

    [Theory]
    [InlineData(0.0002)] // 5,000 characters a millisecond: about the nightly container, where the cap binds
    [InlineData(0.0006)] // CI's Intel macOS runner, where 32 KB took 10 to 39 ms
    [InlineData(0.0024)] // four times slower again
    public void Slices_settle_on_the_budget_whatever_a_character_costs(double msPerChar)
    {
        var text = PrettyJson(4 * 1024 * 1024);
        var slices = new AppendSlices();
        var took = new List<double>();
        var position = 0;
        while (position < text.Length && took.Count < 40)
        {
            var end = slices.End(text, position);
            var elapsedMs = (end - position) * msPerChar;
            took.Add(elapsedMs);
            slices.Took(end - position, elapsedMs);
            position = end;
        }

        // Where the cap allows it, the budget: within a line's length of 8 ms from the third slice on.
        var settled = Math.Min(ResponseViewModel.SliceBudgetMs, AppendSlices.MaxChars * msPerChar);
        Assert.All(took.Skip(2), ms => Assert.InRange(ms, settled * 0.9, ResponseViewModel.SliceBudgetMs * 1.05));
    }

    [Fact]
    public void One_very_slow_slice_shrinks_the_next_no_further_than_the_minimum_and_it_recovers()
    {
        var slices = new AppendSlices();
        slices.Took(AppendSlices.MaxChars, elapsedMs: 5_000);
        Assert.Equal(AppendSlices.MinChars, slices.Chars);

        slices.Took(AppendSlices.MinChars, elapsedMs: 0.25);
        Assert.Equal(AppendSlices.MaxChars, slices.Chars);
    }

    [Fact]
    public void A_slice_ends_just_after_the_last_line_break_within_reach()
    {
        var line = new string('x', 99) + "\n";
        var text = string.Concat(Enumerable.Repeat(line, 1_000));
        var slices = new AppendSlices();

        var end = slices.End(text, 0);

        Assert.Equal(AppendSlices.FirstChars / 100 * 100, end);
        Assert.Equal('\n', text[end - 1]);
    }

    [Fact]
    public void A_line_longer_than_a_slice_is_cut_at_the_slice_but_never_between_a_surrogate_pair()
    {
        var shiba = char.ConvertFromUtf32(0x1F415);
        // The pair straddles the slice's last character.
        var text = new string('a', AppendSlices.FirstChars - 1) + shiba + new string('b', 100);
        var slices = new AppendSlices();

        var end = slices.End(text, 0);

        Assert.Equal(AppendSlices.FirstChars - 1, end);
        Assert.True(char.IsHighSurrogate(text[end]));
        Assert.Equal(AppendSlices.FirstChars, slices.End(text[1..], 0));
    }

    [Fact]
    public void The_last_slice_takes_whatever_is_left_and_slices_cover_the_text_exactly_once()
    {
        var shiba = char.ConvertFromUtf32(0x1F415);
        var text = new StringBuilder()
            .Append(PrettyJson(200_000))
            .Append(string.Concat(Enumerable.Repeat(shiba, 30_000)))
            .Append("\r\n")
            .Append(new string('z', 70_000))
            .Append("\nend")
            .ToString();
        var slices = new AppendSlices();
        var rebuilt = new StringBuilder();
        var position = 0;
        var round = 0;
        while (position < text.Length)
        {
            var end = slices.End(text, position);
            Assert.True(end > position, "a slice always moves on");
            Assert.False(end < text.Length && char.IsLowSurrogate(text[end]), $"a slice ended inside a surrogate pair at {end}");
            rebuilt.Append(text, position, end - position);
            // Alternately fast and slow, so slices of every size are cut.
            slices.Took(end - position, round++ % 2 == 0 ? 0.1 : 40);
            position = end;
        }

        Assert.Equal(text, rebuilt.ToString());
    }

    /// <summary>Pretty-printed JSON as the response pane shows it: short lines, about 30 characters each.</summary>
    private static string PrettyJson(int chars)
    {
        var json = new StringBuilder(chars + 200).Append("[\n");
        for (var i = 0; json.Length < chars; i++)
        {
            json.Append("  {\n    \"id\": ").Append(i).Append(",\n    \"name\": \"shiba ").Append(i).Append("\",\n    \"tags\": [\n      \"good\",\n      \"dog\"\n    ]\n  },\n");
        }

        return json.Append(']').ToString();
    }
}
