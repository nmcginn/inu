using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using AvaloniaEdit;
using AvaloniaEdit.Document;

namespace Inu.App.Tests;

/// <summary>
/// INU's editors never turn a whole document into a string when it changes (decision 67).
/// AvaloniaEdit's own text area theme bound its watermark to <c>Document.Text</c>, so every change
/// to a 10 MB response copied all of it on the UI thread; App.axaml's theme leaves it out.
/// </summary>
public sealed class EditorThemeTests
{
    [AvaloniaFact]
    public void Appending_to_a_large_document_in_an_editor_allocates_in_proportion_to_the_change()
    {
        var document = new TextDocument(string.Concat(Enumerable.Repeat("    \"name\": \"shiba\",\n", 200_000)));
        document.UndoStack.SizeLimit = 0;
        var editor = new TextEditor { IsReadOnly = true, ShowLineNumbers = true, Document = document };
        var window = new Window { Width = 1200, Height = 900, Content = editor };
        window.Show();
        window.UpdateLayout();
        var chunk = string.Concat(Enumerable.Repeat("    \"name\": \"shiba\",\n", 100));

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 50; i++)
        {
            document.Insert(document.TextLength, chunk);
            window.UpdateLayout();
        }

        var allocatedMB = (GC.GetAllocatedBytesForCurrentThread() - before) / (1024.0 * 1024);
        window.Close();

        // The document is 4.4 MB of text (8.8 MB as a string); fifty copies of it would be 440 MB.
        // Fifty appends of 2,200 characters, with their lines and layout, are a few megabytes.
        Assert.True(allocatedMB < 40, $"fifty small appends allocated {allocatedMB:0} MB");
    }

    [AvaloniaFact]
    public void The_editor_still_shows_its_line_numbers_and_text()
    {
        var editor = new TextEditor { ShowLineNumbers = true, Document = new TextDocument("{\n  \"a\": 1\n}") };
        var window = new Window { Width = 600, Height = 400, Content = editor };
        window.Show();
        window.UpdateLayout();

        Assert.True(editor.TextArea.TextView.VisualLinesValid);
        Assert.Equal(3, editor.TextArea.TextView.VisualLines.Count);
        Assert.Contains(editor.TextArea.LeftMargins, m => m is AvaloniaEdit.Editing.LineNumberMargin { IsEffectivelyVisible: true });
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        window.Close();
    }
}
