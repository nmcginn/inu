using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Inu.Core.GraphQL;

namespace Inu.App.Views;

/// <summary>A link in a docs row was clicked: a place in the pane, or a web address.</summary>
internal sealed class GraphQLDocsLinkEventArgs(RoutedEvent routedEvent, GraphQLDocsSpan span) : RoutedEventArgs(routedEvent)
{
    public GraphQLDocsSpan Span { get; } = span;
}

/// <summary>
/// One row of the schema documentation pane (M32), drawn as text runs from Core's spans: names,
/// type links in the query editor's type colour, Markdown's emphasis and code, web links underlined,
/// deprecated names struck through. A click on a link raises <see cref="LinkClickedEvent"/>, which
/// the pane follows; nothing else opens anything.
/// </summary>
internal sealed class GraphQLDocsRowView : TextBlock
{
    /// <summary>The colours a row draws text in, besides ordinary text: type links, web links, deprecations, and muted text. ThemeTests holds each to AA.</summary>
    internal static readonly string[] Keys = ["InuGraphQLType", "InuLink", "InuDeprecated", "InuGraphQLComment"];

    public static readonly StyledProperty<GraphQLDocsRow?> RowProperty =
        AvaloniaProperty.Register<GraphQLDocsRowView, GraphQLDocsRow?>(nameof(Row));

    public static readonly RoutedEvent<GraphQLDocsLinkEventArgs> LinkClickedEvent =
        RoutedEvent.Register<GraphQLDocsRowView, GraphQLDocsLinkEventArgs>("LinkClicked", RoutingStrategies.Bubble);

    private GraphQLDocsSpan? _pressed;

    public GraphQLDocsRowView()
    {
        TextWrapping = TextWrapping.Wrap;
        ActualThemeVariantChanged += (_, _) => Draw();

        // The space above a section and below a title follows the density (decision 150).
        ResourcesChanged += (_, _) => Place();
    }

    public GraphQLDocsRow? Row
    {
        get => GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RowProperty)
        {
            Draw();
        }
    }

    private IBrush? Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var found) ? found as IBrush : null;

    private double Space(string key, double fallback) => this.TryFindResource(key, out var found) && found is double space ? space : fallback;

    /// <summary>A row's indent by its depth, and the density's space above a section and below a title.</summary>
    private void Place()
    {
        if (Row is not { } row)
        {
            return;
        }

        var above = row.Kind == GraphQLDocsRowKind.Section ? Space("InuSpaceL", 8) : 0;
        var below = row.Kind == GraphQLDocsRowKind.Title ? Space("InuSpaceS", 4) : 0;
        Margin = new Thickness(row.Indent * 16, above, 0, below);
    }

    private void Draw()
    {
        var inlines = Inlines ??= [];
        inlines.Clear();
        if (Row is not { } row)
        {
            return;
        }

        var mono = this.TryFindResource("MonoFont", out var font) && font is FontFamily family ? family : FontFamily.Default;
        Place();
        (FontSize, FontWeight, FontFamily, FontStyle) = row.Kind switch
        {
            GraphQLDocsRowKind.Title => (16d, FontWeight.SemiBold, FontFamily.Default, FontStyle.Normal),
            GraphQLDocsRowKind.Section => (12d, FontWeight.SemiBold, FontFamily.Default, FontStyle.Normal),
            GraphQLDocsRowKind.Member => (12.5d, FontWeight.Normal, mono, FontStyle.Normal),
            GraphQLDocsRowKind.Note => (12d, FontWeight.Normal, FontFamily.Default, FontStyle.Italic),
            _ => (12d, FontWeight.Normal, FontFamily.Default, FontStyle.Normal),
        };
        Foreground = row.Kind is GraphQLDocsRowKind.Section or GraphQLDocsRowKind.Note ? Brush("InuGraphQLComment") : null;
        if (Foreground is null)
        {
            ClearValue(ForegroundProperty);
        }

        foreach (var span in row.Spans)
        {
            var run = new Run(span.Text);
            switch (span.Kind)
            {
                case GraphQLDocsSpanKind.Muted:
                    run.Foreground = Brush("InuGraphQLComment");
                    break;
                case GraphQLDocsSpanKind.Name:
                    run.FontWeight = FontWeight.SemiBold;
                    break;
                case GraphQLDocsSpanKind.Type:
                    run.Foreground = Brush("InuGraphQLType");
                    break;
                case GraphQLDocsSpanKind.Deprecation:
                    run.Foreground = Brush("InuDeprecated");
                    break;
                case GraphQLDocsSpanKind.Emphasis:
                    run.FontStyle = FontStyle.Italic;
                    break;
                case GraphQLDocsSpanKind.Strong:
                    run.FontWeight = FontWeight.Bold;
                    break;
                case GraphQLDocsSpanKind.Code:
                    run.FontFamily = mono;
                    break;
                case GraphQLDocsSpanKind.WebLink:
                    run.Foreground = Brush("InuLink");
                    run.TextDecorations = Avalonia.Media.TextDecorations.Underline;
                    break;
            }

            if (span.IsStruck)
            {
                run.TextDecorations = Avalonia.Media.TextDecorations.Strikethrough;
            }

            inlines.Add(run);
        }
    }

    /// <summary>The span under <paramref name="point"/>, in the row's own coordinates.</summary>
    internal GraphQLDocsSpan? SpanAt(Point point)
    {
        if (Row is not { } row || TextLayout is not { } layout)
        {
            return null;
        }

        var hit = layout.HitTestPoint(point - new Point(Padding.Left, Padding.Top));
        if (!hit.IsInside)
        {
            return null;
        }

        var index = hit.TextPosition;
        foreach (var span in row.Spans)
        {
            if (index < span.Text.Length)
            {
                return span;
            }

            index -= span.Text.Length;
        }

        return null;
    }

    private static bool IsLink(GraphQLDocsSpan? span) => span is { Target: not null } or { Url: not null };

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerMoved(e);
        Cursor = IsLink(SpanAt(e.GetPosition(this))) ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerPressed(e);
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? SpanAt(e.GetPosition(this)) : null;
    }

    /// <summary>A link follows when it's pressed and released on, as a link in a browser does.</summary>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerReleased(e);
        var pressed = _pressed;
        _pressed = null;
        if (e.InitialPressMouseButton == MouseButton.Left && IsLink(pressed) && ReferenceEquals(pressed, SpanAt(e.GetPosition(this))))
        {
            RaiseEvent(new GraphQLDocsLinkEventArgs(LinkClickedEvent, pressed!));
            e.Handled = true;
        }
    }
}
