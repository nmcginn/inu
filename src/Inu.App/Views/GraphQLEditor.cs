using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Inu.App.ViewModels;
using Inu.Core.GraphQL;

namespace Inu.App.Views;

/// <summary>
/// The GraphQL query editor (PLAN §4.8, decision 137): GraphQL colouring, the query's problems
/// underlined where they are, and completion at the caret, as Bruno's editor offers it. Turned on
/// for an editor with <see cref="IsEnabledProperty"/>; the problems come from
/// <see cref="ProblemsProperty"/>, which the tab works out off the UI thread.
/// </summary>
internal static class GraphQLEditor
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<TextEditor, bool>("IsEnabled", typeof(GraphQLEditor));

    public static readonly AttachedProperty<IReadOnlyList<GraphQLDiagnostic>?> ProblemsProperty =
        AvaloniaProperty.RegisterAttached<TextEditor, IReadOnlyList<GraphQLDiagnostic>?>("Problems", typeof(GraphQLEditor));

    private static readonly AttachedProperty<GraphQLCompletionController?> ControllerProperty =
        AvaloniaProperty.RegisterAttached<TextEditor, GraphQLCompletionController?>("Controller", typeof(GraphQLEditor));

    static GraphQLEditor()
    {
        IsEnabledProperty.Changed.AddClassHandler<TextEditor>((editor, e) =>
        {
            var transformers = editor.TextArea.TextView.LineTransformers;
            if (e.NewValue is true && editor.GetValue(ControllerProperty) is null)
            {
                var colorizer = new GraphQLColorizer(editor);
                var problems = new GraphQLProblemColorizer(editor);
                colorizer.Attach();
                problems.Attach();
                transformers.Add(colorizer);
                transformers.Add(problems);
                var controller = new GraphQLCompletionController(editor);
                controller.Attach();
                editor.SetValue(ControllerProperty, controller);
            }
            else if (e.NewValue is not true && editor.GetValue(ControllerProperty) is { } controller)
            {
                foreach (var transformer in transformers.Where(t => t is GraphQLColorizer or GraphQLProblemColorizer).ToList())
                {
                    (transformer as GraphQLColorizer)?.Detach();
                    (transformer as GraphQLProblemColorizer)?.Detach();
                    transformers.Remove(transformer);
                }

                controller.Detach();
                editor.SetValue(ControllerProperty, null);
            }
        });
        ProblemsProperty.Changed.AddClassHandler<TextEditor>((editor, _) => editor.TextArea.TextView.Redraw());
    }

    public static bool GetIsEnabled(TextEditor editor) => editor.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(TextEditor editor, bool value) => editor.SetValue(IsEnabledProperty, value);

    public static IReadOnlyList<GraphQLDiagnostic>? GetProblems(TextEditor editor) => editor.GetValue(ProblemsProperty);

    public static void SetProblems(TextEditor editor, IReadOnlyList<GraphQLDiagnostic>? value) => editor.SetValue(ProblemsProperty, value);

    /// <summary>The completion list open on <paramref name="editor"/> now, if any; for tests.</summary>
    internal static CompletionWindow? OpenCompletion(TextEditor editor) => editor.GetValue(ControllerProperty)?.Window;

    /// <summary>Asks for completion at the caret, as Ctrl+Space does; for tests, which await what the key starts.</summary>
    internal static Task CompleteAsync(TextEditor editor) => editor.GetValue(ControllerProperty)?.CompleteAsync(explicitly: true) ?? Task.CompletedTask;

    /// <summary>Moves the caret to a problem, scrolled into view, and gives the editor focus: a click on one in the list below it.</summary>
    internal static void GoTo(TextEditor editor, GraphQLDiagnostic problem)
    {
        var offset = Math.Min(problem.Start, editor.Document.TextLength);
        editor.CaretOffset = offset;
        editor.TextArea.Selection = Selection.Create(editor.TextArea, offset, Math.Min(offset + problem.Length, editor.Document.TextLength));
        var location = editor.Document.GetLocation(offset);
        editor.ScrollTo(location.Line, location.Column);
        editor.Focus();
    }
}

/// <summary>What <see cref="GraphQLColorizer"/> colours, in the order of its <see cref="GraphQLColorizer.Keys"/>.</summary>
internal enum GraphQLColor
{
    Keyword = 0,
    Argument,
    Type,
    Variable,
    Directive,
    String,
    Number,
    Comment,
}

/// <summary>
/// Colours GraphQL one line at a time with Core's lexer, as <see cref="JsonColorizer"/> colours JSON:
/// only the lines on screen are looked at, so a long query costs what's shown. A block string that
/// spans lines is coloured on its first line; the lines after it are read as GraphQL, which a query's
/// arguments rarely make visible.
/// </summary>
internal sealed class GraphQLColorizer(TextEditor editor) : DocumentColorizingTransformer
{
    internal static readonly string[] Keys =
        ["InuGraphQLKeyword", "InuGraphQLArgument", "InuGraphQLType", "InuGraphQLVariable", "InuGraphQLDirective", "InuGraphQLString", "InuGraphQLNumber", "InuGraphQLComment"];

    private static readonly HashSet<string> Keywords = new(["query", "mutation", "subscription", "fragment", "on", "true", "false", "null"], StringComparer.Ordinal);

    private IBrush?[]? _brushes;

    internal IBrush? BrushFor(GraphQLColor color) => Brushes()[(int)color];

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
        var brushes = Brushes();
        foreach (var (start, length, color) in Colors(CurrentContext.Document.GetText(line)))
        {
            if (brushes[(int)color] is { } brush)
            {
                ChangeLinePart(line.Offset + start, line.Offset + start + length, element => element.TextRunProperties.SetForegroundBrush(brush));
            }
        }
    }

    /// <summary>The coloured parts of one line; the rest keeps the editor's own colour.</summary>
    internal static IEnumerable<(int Start, int Length, GraphQLColor Color)> Colors(string line)
    {
        var tokens = GraphQLLexer.Tokenize(line);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var previous = i > 0 ? tokens[i - 1] : default;
            var next = i + 1 < tokens.Count ? tokens[i + 1] : default;
            GraphQLColor? color = token.Kind switch
            {
                GraphQLTokenKind.StringValue or GraphQLTokenKind.BlockStringValue => GraphQLColor.String,
                GraphQLTokenKind.Invalid when line[token.Start] == '"' => GraphQLColor.String,
                GraphQLTokenKind.IntValue or GraphQLTokenKind.FloatValue => GraphQLColor.Number,
                GraphQLTokenKind.Comment => GraphQLColor.Comment,
                GraphQLTokenKind.Name => NameColor(line, token, previous, next, i > 1 ? tokens[i - 2] : default),
                _ => null,
            };
            if (color is { } c)
            {
                // A variable or directive takes its '$' or '@' with it.
                var start = c is GraphQLColor.Variable or GraphQLColor.Directive ? previous.Start : token.Start;
                yield return (start, token.End - start, c);
            }
        }
    }

    private static GraphQLColor? NameColor(string line, GraphQLToken token, GraphQLToken previous, GraphQLToken next, GraphQLToken beforePrevious)
    {
        var adjacent = previous.End == token.Start;
        if (previous.Kind == GraphQLTokenKind.Dollar && adjacent)
        {
            return GraphQLColor.Variable;
        }

        if (previous.Kind == GraphQLTokenKind.At && adjacent)
        {
            return GraphQLColor.Directive;
        }

        // A type: after 'on', or a variable's after its ':'.
        if ((previous.Kind == GraphQLTokenKind.Name && line[previous.Start..previous.End] == "on")
            || (previous.Kind is GraphQLTokenKind.Colon or GraphQLTokenKind.BracketLeft && beforePrevious.Kind == GraphQLTokenKind.Name && IsVariableName(line, beforePrevious))
            || (previous.Kind == GraphQLTokenKind.BracketLeft && beforePrevious.Kind == GraphQLTokenKind.Colon))
        {
            return GraphQLColor.Type;
        }

        if (next.Kind == GraphQLTokenKind.Colon)
        {
            return GraphQLColor.Argument;
        }

        return Keywords.Contains(line[token.Start..token.End]) ? GraphQLColor.Keyword : null;
    }

    private static bool IsVariableName(string line, GraphQLToken name) => name.Start > 0 && line[name.Start - 1] == '$';
}

/// <summary>Underlines each of the query's problems, as last worked out, on the lines on screen.</summary>
internal sealed class GraphQLProblemColorizer(TextEditor editor) : DocumentColorizingTransformer
{
    private TextDecorationCollection? _underline;

    internal void Attach() => editor.ActualThemeVariantChanged += OnThemeChanged;

    internal void Detach() => editor.ActualThemeVariantChanged -= OnThemeChanged;

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        _underline = null;
        editor.TextArea.TextView.Redraw();
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (GraphQLEditor.GetProblems(editor) is not { Count: > 0 } problems || Underline() is not { } underline)
        {
            return;
        }

        // The problems are in the order they're written, so the line's are found by halving: a
        // query can have thousands, and only the lines on screen are drawn. One that starts on an
        // earlier line and reaches this one (an unterminated block string) is always first.
        for (var i = Math.Max(0, FirstFrom(problems, line.Offset) - 1); i < problems.Count && problems[i].Start <= line.EndOffset; i++)
        {
            Underline(problems[i], line, underline);
        }

        if (problems[0].Start < line.Offset)
        {
            Underline(problems[0], line, underline);
        }
    }

    private void Underline(GraphQLDiagnostic problem, DocumentLine line, TextDecorationCollection underline)
    {
        // Problems are worked out from the text as it was a moment ago; what's past where the line now ends isn't drawn.
        var start = Math.Max(problem.Start, line.Offset);
        var end = Math.Min(problem.Start + problem.Length, line.EndOffset);
        if (start < end)
        {
            ChangeLinePart(start, end, element => element.TextRunProperties.SetTextDecorations(underline));
        }
    }

    /// <summary>The index of the first problem starting at or after <paramref name="offset"/>.</summary>
    private static int FirstFrom(IReadOnlyList<GraphQLDiagnostic> problems, int offset)
    {
        int low = 0, high = problems.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (problems[middle].Start < offset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private TextDecorationCollection? Underline()
    {
        if (_underline is null && editor.TryFindResource("InuErrorText", editor.ActualThemeVariant, out var found) && found is IBrush brush)
        {
            // Dashed, so it isn't taken for an undefined variable's solid line (decision 128); dashes are in thicknesses.
            _underline = [new TextDecoration { Location = TextDecorationLocation.Underline, Stroke = brush, StrokeThickness = 2, StrokeDashArray = [1.5, 1] }];
        }

        return _underline;
    }
}

/// <summary>
/// Completion in the query editor: on Ctrl+Space, and as a word, a variable, a directive, an
/// argument list, or a fragment spread is begun. The suggestions are worked out off the UI thread
/// (<see cref="RequestTabViewModel.CompleteQueryAsync"/>); AvaloniaEdit's list then narrows them as
/// typing goes on, and Enter or Tab puts the chosen one in place of the word begun.
/// </summary>
internal sealed class GraphQLCompletionController(TextEditor editor)
{
    private int _asks;

    public CompletionWindow? Window { get; private set; }

    public void Attach()
    {
        editor.TextArea.TextEntered += OnTextEntered;
        editor.TextArea.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    public void Detach()
    {
        editor.TextArea.TextEntered -= OnTextEntered;
        editor.TextArea.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        Window?.Close();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            UiWork.Start(() => CompleteAsync(explicitly: true));
        }
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (Window is not null || e.Text is not { Length: 1 } typed)
        {
            return;
        }

        var c = typed[0];
        var document = editor.Document;
        var at = editor.CaretOffset - 1;
        var before = at > 0 ? document.GetCharAt(at - 1) : ' ';
        var begins = c switch
        {
            '$' or '@' or '(' => true,
            '.' => at >= 2 && document.GetText(at - 2, 3) == "...",
            _ => GraphQLLexer.IsNameStart(c) && !GraphQLLexer.IsNameContinue(before) && before is not ('.' or '"'),
        };
        if (begins)
        {
            UiWork.Start(() => CompleteAsync(explicitly: false));
        }
    }

    /// <summary>
    /// Opens the list for the caret, if anything can be typed there. When typing has gone on while
    /// the suggestions were worked out, the list opens only if the caret is still in the word they're for.
    /// </summary>
    public async Task CompleteAsync(bool explicitly)
    {
        if (editor.DataContext is not RequestTabViewModel tab)
        {
            return;
        }

        var ask = ++_asks;
        var offset = editor.CaretOffset;
        var completion = await tab.CompleteQueryAsync(offset).ConfigureAwait(true);
        var caret = editor.CaretOffset;
        if (ask != _asks || completion.Items.Count == 0 || caret < completion.ReplaceStart || caret > editor.Document.TextLength)
        {
            return;
        }

        var typed = editor.Document.GetText(completion.ReplaceStart, caret - completion.ReplaceStart);
        if (typed.Any(ch => !GraphQLLexer.IsNameContinue(ch)))
        {
            return;
        }

        Window?.Close();
        var window = new CompletionWindow(editor.TextArea)
        {
            StartOffset = completion.ReplaceStart,
            EndOffset = caret,
            CloseWhenCaretAtBeginning = !explicitly,
        };
        foreach (var item in completion.Items)
        {
            window.CompletionList.CompletionData.Add(new GraphQLCompletionData(item));
        }

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(Window, window))
            {
                Window = null;
            }
        };
        Window = window;
        window.Show();
        if (typed.Length > 0)
        {
            window.CompletionList.SelectItem(typed);
        }
    }
}

/// <summary>One suggestion in the list: its name, and its type or what it is, with its description and any deprecation below.</summary>
internal sealed class GraphQLCompletionData(GraphQLCompletionItem item) : ICompletionData
{
    public GraphQLCompletionItem Item => item;

    public IImage? Image => null;

    public string Text => item.Label;

    private object? _content;

    /// <summary>Its name and type; a deprecated one struck through and dimmed, as GraphiQL shows it.</summary>
    public object Content => _content ??= item.IsDeprecated
        ? new TextBlock { Text = Shown, TextDecorations = TextDecorations.Strikethrough, Opacity = 0.6 }
        : Shown;

    private string Shown => item.Detail is null ? item.Label : $"{item.Label}  {item.Detail}";

    public object? Description
    {
        get
        {
            var parts = new List<string>();
            if (item.Detail is not null)
            {
                parts.Add(item.Kind switch
                {
                    GraphQLCompletionKind.Fragment or GraphQLCompletionKind.Type or GraphQLCompletionKind.Directive => item.Detail,
                    _ => $"{item.Label}: {item.Detail}",
                });
            }

            if (item.Description is { Length: > 0 } description)
            {
                parts.Add(description);
            }

            if (item.IsDeprecated)
            {
                parts.Add(item.DeprecationReason is { Length: > 0 } reason ? $"Deprecated: {reason}" : "Deprecated.");
            }

            return parts.Count == 0 ? null : string.Join("\n", parts);
        }
    }

    /// <summary>Deprecated ones are offered last when the list chooses among equal matches.</summary>
    public double Priority => item.IsDeprecated ? -1 : 0;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        ArgumentNullException.ThrowIfNull(textArea);
        textArea.Document.Replace(completionSegment, item.Label);
    }
}
