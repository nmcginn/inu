using System.Diagnostics;
using System.Text;
using Avalonia.Headless.XUnit;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Bodies;

namespace Inu.App.Tests;

/// <summary>TEMPORARY experiment: how long AvaloniaEdit takes to take in a document, by size.</summary>
[Collection(nameof(UiStallTests))]
public sealed class TakeInExperiment
{
    [AvaloniaFact]
    public async Task Experiment_take_in_times()
    {
        await using var vm = new MainWindowViewModel(AppTestKit.Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        var editor = new TextEditor { Width = 800, Height = 600 };
        EditorSetup.Configure(editor);
        editor.TextArea.TextView.LineTransformers.Add(new JsonColorizer());
        var host = new Avalonia.Controls.Window { Content = editor, Width = 900, Height = 700 };
        host.Show();
        var line = "    \"name\": \"shiba\",\n";
        foreach (var lines in new[] { 100_000, 20_000, 100_000, 10_000, 100_000, 5_000 })
        {
            var times = new List<string>();
            for (var i = 0; i < 8; i++)
            {
                var doc = await Task.Run(() =>
                {
                    var sb = new StringBuilder(lines * line.Length);
                    for (var j = 0; j < lines; j++)
                    {
                        sb.Append(line);
                    }

                    var d = new TextDocument(sb.ToString());
                    d.UndoStack.SizeLimit = 0;
                    d.SetOwnerThread(null);
                    return d;
                });
                doc.SetOwnerThread(Thread.CurrentThread);
                var gc = GC.CollectionCount(0);
                var paused = GC.GetTotalPauseDuration();
                var clock = Stopwatch.StartNew();
                editor.Document = doc;
                var set = clock.Elapsed.TotalMilliseconds;
                editor.UpdateLayout();
                var all = clock.Elapsed.TotalMilliseconds;
                times.Add($"{set:0}+{all - set:0}ms(gc{GC.CollectionCount(0) - gc},p{(GC.GetTotalPauseDuration() - paused).TotalMilliseconds:0})");
                await Task.Delay(20);
            }

            System.Console.Error.WriteLine($"EXPERIMENT take-in {lines} lines: {string.Join(" ", times)}");
        }

        host.Close();
        window.Close();
    }
}
