using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Inu.App.Views;

/// <summary>
/// Colours JSON one line at a time: property names, strings, numbers, booleans, and null. A JSON
/// string can't hold a raw newline, so a line never needs the lines before it, and only the lines on
/// screen are ever looked at. AvaloniaEdit's own JSON definition tracks object and array nesting
/// across lines, so showing the end of a 2 MB body made it read every line before: a 2.2 s stall on
/// the UI thread (decision 68).
/// </summary>
/// <remarks>
/// The colours are the palette's for the editor's theme (decision 119), looked up when a line is
/// first drawn and again after the theme changes, which redraws the lines on screen.
/// </remarks>
internal sealed class JsonColorizer(TextEditor editor) : DocumentColorizingTransformer
{
    /// <summary>The palette's key for each token's colour, by <see cref="JsonToken"/>.</summary>
    internal static readonly string[] Keys = ["InuJsonPropertyName", "InuJsonString", "InuJsonNumber", "InuJsonBoolean", "InuJsonNull"];

    private IBrush?[]? _brushes;

    /// <summary>The brush a token is drawn with in the editor's theme now; for tests.</summary>
    internal IBrush? BrushFor(JsonToken kind) => Brushes()[(int)kind];

    internal void Attach() => editor.ActualThemeVariantChanged += OnThemeChanged;

    internal void Detach() => editor.ActualThemeVariantChanged -= OnThemeChanged;

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        _brushes = null;
        editor.TextArea.TextView.Redraw();
    }

    private IBrush?[] Brushes()
    {
        if (_brushes is null)
        {
            var brushes = new IBrush?[Keys.Length];
            for (var i = 0; i < Keys.Length; i++)
            {
                brushes[i] = editor.TryFindResource(Keys[i], editor.ActualThemeVariant, out var found) ? found as IBrush : null;
            }

            _brushes = brushes;
        }

        return _brushes;
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        var text = CurrentContext.Document.GetText(line);
        var brushes = Brushes();
        foreach (var (start, length, kind) in Tokens(text))
        {
            if (brushes[(int)kind] is not { } brush)
            {
                continue;
            }

            ChangeLinePart(line.Offset + start, line.Offset + start + length, element => element.TextRunProperties.SetForegroundBrush(brush));
        }
    }

    /// <summary>The coloured tokens on one line. Anything that isn't JSON is passed over, never an error.</summary>
    internal static IEnumerable<(int Start, int Length, JsonToken Kind)> Tokens(string line)
    {
        var i = 0;
        while (i < line.Length)
        {
            var c = line[i];
            if (c == '"')
            {
                var end = i + 1;
                while (end < line.Length && line[end] != '"')
                {
                    end += line[end] == '\\' ? 2 : 1;
                }

                end = Math.Min(end + 1, line.Length);
                var next = end;
                while (next < line.Length && line[next] is ' ' or '\t')
                {
                    next++;
                }

                yield return (i, end - i, next < line.Length && line[next] == ':' ? JsonToken.PropertyName : JsonToken.String);
                i = end;
            }
            else if (c == '-' || char.IsAsciiDigit(c))
            {
                var end = i + 1;
                while (end < line.Length && (char.IsAsciiDigit(line[end]) || line[end] is '.' or 'e' or 'E' or '+' or '-'))
                {
                    end++;
                }

                yield return (i, end - i, JsonToken.Number);
                i = end;
            }
            else if (Word(line, i, "true") || Word(line, i, "false"))
            {
                var length = c == 't' ? 4 : 5;
                yield return (i, length, JsonToken.Boolean);
                i += length;
            }
            else if (Word(line, i, "null"))
            {
                yield return (i, 4, JsonToken.Null);
                i += 4;
            }
            else
            {
                i++;
            }
        }
    }

    private static bool Word(string line, int at, string word) =>
        string.CompareOrdinal(line, at, word, 0, word.Length) == 0
        && (at + word.Length == line.Length || !char.IsAsciiLetterOrDigit(line[at + word.Length]));
}

/// <summary>What <see cref="JsonColorizer"/> colours, in the order of its <see cref="JsonColorizer.Keys"/>.</summary>
internal enum JsonToken
{
    PropertyName = 0,
    String,
    Number,
    Boolean,
    Null,
}

/// <summary>Turns <see cref="JsonColorizer"/> on and off for an editor, so a view-model can bind to it.</summary>
internal static class JsonColoring
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<TextEditor, bool>("IsEnabled", typeof(JsonColoring));

    static JsonColoring()
    {
        IsEnabledProperty.Changed.AddClassHandler<TextEditor>((editor, e) =>
        {
            var transformers = editor.TextArea.TextView.LineTransformers;
            var existing = transformers.OfType<JsonColorizer>().FirstOrDefault();
            if (e.NewValue is true && existing is null)
            {
                var colorizer = new JsonColorizer(editor);
                colorizer.Attach();
                transformers.Add(colorizer);
            }
            else if (e.NewValue is not true && existing is not null)
            {
                existing.Detach();
                transformers.Remove(existing);
            }
        });
    }

    public static bool GetIsEnabled(TextEditor editor) => editor.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(TextEditor editor, bool value) => editor.SetValue(IsEnabledProperty, value);
}
