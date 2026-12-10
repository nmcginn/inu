using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Inu.Core.Collections;

namespace Inu.App.Views;

/// <summary>
/// Marks each <c>{{reference}}</c> nothing sets where a collection request is written (PLAN §4.6,
/// decision 128): a tint behind it and a line under it, in the URL, the header and parameter rows,
/// the form's values, and the body editors. Which ones is Core's answer
/// (<see cref="UndefinedReferences"/>), worked out off the UI thread when the tab prepares; a field
/// asks it about its own text, and the editors only about the lines they draw, so a large body
/// costs what's on screen.
/// </summary>
/// <remarks>
/// <see cref="ReferencesProperty"/> is set once, on the tab's view, and inherited by every field
/// in it. A field is marked where <see cref="IsMarkedProperty"/> is set: on a row, while the row
/// is sent, because a row that isn't sent isn't filled in, and the tab's notes don't name it.
/// </remarks>
internal static class ReferenceMarks
{
    /// <summary>The palette's keys: the tint behind a reference, and the line under it.</summary>
    internal static readonly string[] Keys = ["InuUndefinedVariableBackground", "InuUndefinedVariableUnderline"];

    public static readonly AttachedProperty<UndefinedReferences?> ReferencesProperty =
        AvaloniaProperty.RegisterAttached<Control, UndefinedReferences?>("References", typeof(ReferenceMarks), inherits: true);

    public static readonly AttachedProperty<bool> IsMarkedProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsMarked", typeof(ReferenceMarks));

    /// <summary>A text box's layer, once it has one.</summary>
    private static readonly AttachedProperty<ReferenceMarkLayer?> LayerProperty =
        AvaloniaProperty.RegisterAttached<TextBox, ReferenceMarkLayer?>("Layer", typeof(ReferenceMarks));

    static ReferenceMarks()
    {
        IsMarkedProperty.Changed.AddClassHandler<TextBox>(OnTextBoxMarkedChanged);
        IsMarkedProperty.Changed.AddClassHandler<TextEditor>((editor, e) =>
        {
            var transformers = editor.TextArea.TextView.LineTransformers;
            var existing = transformers.OfType<ReferenceColorizer>().FirstOrDefault();
            if (e.NewValue is true && existing is null)
            {
                var colorizer = new ReferenceColorizer(editor);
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

    public static UndefinedReferences? GetReferences(Control control) => control.GetValue(ReferencesProperty);

    public static void SetReferences(Control control, UndefinedReferences? value) => control.SetValue(ReferencesProperty, value);

    public static bool GetIsMarked(Control control) => control.GetValue(IsMarkedProperty);

    public static void SetIsMarked(Control control, bool value) => control.SetValue(IsMarkedProperty, value);

    /// <summary>The marks a text box draws now; for tests.</summary>
    internal static IReadOnlyList<UndefinedReference> MarksOf(TextBox box) => box.GetValue(LayerProperty)?.Marks ?? [];

    /// <summary>
    /// A text box gets its layer the first time it's marked, and again whenever its template is
    /// applied anew; a row's box keeps it as the row is turned off and on, or reused for another.
    /// </summary>
    private static void OnTextBoxMarkedChanged(TextBox box, AvaloniaPropertyChangedEventArgs e)
    {
        if (box.GetValue(LayerProperty) is { } layer)
        {
            layer.Refresh();
            return;
        }

        if (e.NewValue is not true)
        {
            return;
        }

        box.TemplateApplied += (_, applied) => Insert(box, applied.NameScope.Find<TextPresenter>("PART_TextPresenter"));
        Insert(box, box.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault());
    }

    /// <summary>
    /// Puts a layer just behind the box's text, in the panel that holds its presenter: Fluent's
    /// template and INU's cell template both have one, inside whatever scrolls the text, so the
    /// layer scrolls with it.
    /// </summary>
    private static void Insert(TextBox box, TextPresenter? presenter)
    {
        if (presenter?.GetVisualParent() is not Panel panel)
        {
            return;
        }

        var layer = new ReferenceMarkLayer(box, presenter);
        panel.Children.Insert(panel.Children.IndexOf(presenter), layer);
        box.SetValue(LayerProperty, layer);
    }

    /// <summary>The palette's brushes for <paramref name="control"/>'s theme now, or <c>null</c> without them.</summary>
    internal static (IBrush Background, IBrush Underline)? Brushes(StyledElement control) =>
        control.TryFindResource(Keys[0], control.ActualThemeVariant, out var background) && background is IBrush tint
        && control.TryFindResource(Keys[1], control.ActualThemeVariant, out var underline) && underline is IBrush line
            ? (tint, line)
            : null;

    /// <summary>
    /// Draws <paramref name="marks"/> of <paramref name="layout"/>, laid out at <paramref name="origin"/>,
    /// within <paramref name="clip"/>: the tint behind each reference, and a line along its foot.
    /// </summary>
    internal static void Draw(DrawingContext context, StyledElement owner, TextLayout layout, Point origin, IReadOnlyList<UndefinedReference> marks, Rect clip)
    {
        if (marks.Count == 0 || Brushes(owner) is not var (background, underline))
        {
            return;
        }

        foreach (var mark in marks)
        {
            foreach (var hit in layout.HitTestTextRange(mark.Start, mark.Length))
            {
                var rect = hit.Translate(origin).Intersect(clip);
                if (rect.Width <= 0 || rect.Height <= 0)
                {
                    continue;
                }

                context.FillRectangle(background, rect);
                context.FillRectangle(underline, new Rect(rect.X, rect.Bottom - 1.5, rect.Width, 1.5));
            }
        }
    }
}

/// <summary>
/// Drawn behind a text box's text, in the panel that holds its presenter, which TextBox's template
/// owns: <see cref="TextPresenter.Render"/> is sealed, so the marks can't be drawn by the presenter
/// itself. It lays nothing out of its own; it reads the presenter's text layout, so a mark sits
/// exactly under the characters it marks, wherever the text has scrolled.
/// </summary>
internal sealed class ReferenceMarkLayer : Control
{
    private readonly TextBox _box;
    private readonly TextPresenter _presenter;

    public ReferenceMarkLayer(TextBox box, TextPresenter presenter)
    {
        _box = box;
        _presenter = presenter;
        IsHitTestVisible = false;
        ClipToBounds = true;
        presenter.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextPresenter.TextProperty || e.Property == TextPresenter.PreeditTextProperty)
            {
                Refresh();
            }
            else if (e.Property == BoundsProperty)
            {
                InvalidateVisual();
            }
        };
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        Refresh();
    }

    internal IReadOnlyList<UndefinedReference> Marks { get; private set; } = [];

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ReferenceMarks.ReferencesProperty)
        {
            Refresh();
        }
    }

    /// <summary>
    /// Asks again which references the box's text has: as it's typed, when the row is turned on or
    /// off, and when the tab prepares with other variables. Not while an input method is composing:
    /// its text is in the layout, between the box's characters.
    /// </summary>
    internal void Refresh()
    {
        var marks = ReferenceMarks.GetIsMarked(_box) && ReferenceMarks.GetReferences(this) is { } references
            && string.IsNullOrEmpty(_presenter.PreeditText) && _presenter.Text is { Length: > 0 } text
            ? references.In(text)
            : [];
        if (marks.Count > 0 || Marks.Count > 0)
        {
            Marks = marks;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        if (Marks.Count == 0)
        {
            return;
        }

        // Where the presenter draws its layout (TextPresenter.RenderInternal), in this layer's terms.
        var layout = _presenter.TextLayout;
        var top = 0d;
        if (_presenter.Bounds.Height < layout.Height)
        {
            top = _presenter.VerticalAlignment switch
            {
                VerticalAlignment.Center => (_presenter.Bounds.Height - layout.Height) / 2,
                VerticalAlignment.Bottom => _presenter.Bounds.Height - layout.Height,
                _ => 0,
            };
        }

        if (_presenter.TranslatePoint(new Point(0, top), this) is { } origin)
        {
            ReferenceMarks.Draw(context, this, layout, origin, Marks, new Rect(Bounds.Size));
        }
    }
}

/// <summary>
/// A read-only row's text (the headers the collection, its folders, and INU add), with the
/// references nothing sets marked as a text box marks them.
/// </summary>
internal sealed class MarkedTextBlock : TextBlock
{
    private IReadOnlyList<UndefinedReference> _marks = [];

    public MarkedTextBlock() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <summary>The marks drawn now; for tests.</summary>
    internal IReadOnlyList<UndefinedReference> Marks => _marks;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == ReferenceMarks.ReferencesProperty || change.Property == ReferenceMarks.IsMarkedProperty)
        {
            var marks = ReferenceMarks.GetIsMarked(this) && ReferenceMarks.GetReferences(this) is { } references && Text is { Length: > 0 } text
                ? references.In(text)
                : [];
            if (marks.Count > 0 || _marks.Count > 0)
            {
                _marks = marks;
                InvalidateVisual();
            }
        }
    }

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        ReferenceMarks.Draw(context, this, TextLayout, origin, _marks, new Rect(Bounds.Size));
        base.RenderTextLayout(context, origin);
    }
}

/// <summary>
/// Marks references in a body editor one line at a time, as <see cref="JsonColorizer"/> colours it:
/// only the lines AvaloniaEdit builds for the screen are looked at, so the body's size doesn't
/// matter. The tint and the line are drawn as AvaloniaEdit draws a run's background and underline.
/// </summary>
internal sealed class ReferenceColorizer(TextEditor editor) : DocumentColorizingTransformer
{
    private (IBrush Background, TextDecorationCollection Underline)? _look;
    private bool _looked;

    internal void Attach()
    {
        editor.PropertyChanged += OnEditorPropertyChanged;
        editor.ActualThemeVariantChanged += OnThemeChanged;
    }

    internal void Detach()
    {
        editor.PropertyChanged -= OnEditorPropertyChanged;
        editor.ActualThemeVariantChanged -= OnThemeChanged;
    }

    private void OnEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ReferenceMarks.ReferencesProperty)
        {
            editor.TextArea.TextView.Redraw();
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        _looked = false;
        editor.TextArea.TextView.Redraw();
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (ReferenceMarks.GetReferences(editor) is not { } references || ReferenceEquals(references, UndefinedReferences.None))
        {
            return;
        }

        var marks = references.In(CurrentContext.Document.GetText(line));
        if (marks.Count == 0 || Look() is not var (background, underline))
        {
            return;
        }

        foreach (var mark in marks)
        {
            ChangeLinePart(line.Offset + mark.Start, line.Offset + mark.Start + mark.Length, element =>
            {
                element.BackgroundBrush = background;
                element.TextRunProperties.SetTextDecorations(underline);
            });
        }
    }

    private (IBrush, TextDecorationCollection)? Look()
    {
        if (!_looked)
        {
            _looked = true;
            _look = ReferenceMarks.Brushes(editor) is var (background, line)
                ? (background, [new TextDecoration { Location = TextDecorationLocation.Underline, Stroke = line, StrokeThickness = 1.5 }])
                : null;
        }

        return _look;
    }
}
