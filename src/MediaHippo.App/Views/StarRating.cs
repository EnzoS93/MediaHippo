using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace MediaHippo.App.Views;

/// <summary>
/// Cinque stelle con le mezze stelle. <see cref="Value"/> va da 0 a 10 (mezze stelle).
/// Un clic sulla metà sinistra di una stella dà la mezza stella, sulla metà destra la stella intera;
/// un clic sul voto già assegnato lo toglie. Il nuovo valore arriva con <see cref="Command"/> (parametro int)
/// e con l'evento <see cref="RatingChosenEvent"/>.
/// </summary>
public sealed class StarRating : Control
{
    public static readonly StyledProperty<int> ValueProperty =
        AvaloniaProperty.Register<StarRating, int>(nameof(Value));

    public static readonly StyledProperty<double> StarSizeProperty =
        AvaloniaProperty.Register<StarRating, double>(nameof(StarSize), 16);

    public static readonly StyledProperty<double> StarWidthProperty =
        AvaloniaProperty.Register<StarRating, double>(nameof(StarWidth), 18);

    public static readonly StyledProperty<IBrush?> FilledBrushProperty =
        AvaloniaProperty.Register<StarRating, IBrush?>(nameof(FilledBrush), Brushes.Orange);

    public static readonly StyledProperty<IBrush?> EmptyBrushProperty =
        AvaloniaProperty.Register<StarRating, IBrush?>(nameof(EmptyBrush), Brushes.Gray);

    public static readonly StyledProperty<IBrush?> HoverBrushProperty =
        AvaloniaProperty.Register<StarRating, IBrush?>(nameof(HoverBrush), Brushes.OrangeRed);

    public static readonly StyledProperty<IBrush?> DisabledBrushProperty =
        AvaloniaProperty.Register<StarRating, IBrush?>(nameof(DisabledBrush), Brushes.DimGray);

    public static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<StarRating, ICommand?>(nameof(Command));

    public static readonly RoutedEvent<RatingChosenEventArgs> RatingChosenEvent =
        RoutedEvent.Register<StarRating, RatingChosenEventArgs>(nameof(RatingChosen), RoutingStrategies.Bubble);

    static StarRating()
    {
        AffectsRender<StarRating>(ValueProperty, StarSizeProperty, FilledBrushProperty, EmptyBrushProperty,
            HoverBrushProperty, DisabledBrushProperty, IsEnabledProperty);
        AffectsMeasure<StarRating>(StarSizeProperty, StarWidthProperty);
        CursorProperty.OverrideDefaultValue<StarRating>(new Cursor(StandardCursorType.Hand));
    }

    /// <summary>Voto in mezze stelle, da 0 a 10.</summary>
    public int Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double StarSize { get => GetValue(StarSizeProperty); set => SetValue(StarSizeProperty, value); }
    public double StarWidth { get => GetValue(StarWidthProperty); set => SetValue(StarWidthProperty, value); }
    public IBrush? FilledBrush { get => GetValue(FilledBrushProperty); set => SetValue(FilledBrushProperty, value); }
    public IBrush? EmptyBrush { get => GetValue(EmptyBrushProperty); set => SetValue(EmptyBrushProperty, value); }
    public IBrush? HoverBrush { get => GetValue(HoverBrushProperty); set => SetValue(HoverBrushProperty, value); }
    public IBrush? DisabledBrush { get => GetValue(DisabledBrushProperty); set => SetValue(DisabledBrushProperty, value); }
    public ICommand? Command { get => GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    public event EventHandler<RatingChosenEventArgs>? RatingChosen
    {
        add => AddHandler(RatingChosenEvent, value);
        remove => RemoveHandler(RatingChosenEvent, value);
    }

    /// <summary>Voto sotto il puntatore (0 = nessuno), mostrato come anteprima.</summary>
    private int _hover;

    protected override Size MeasureOverride(Size availableSize) => new(StarWidth * 5, Math.Ceiling(StarSize * 1.5));

    private int ValueAt(Point p)
    {
        if (p.X < 0 || p.X > StarWidth * 5) return 0;
        var halves = (int)Math.Floor(p.X / (StarWidth / 2)) + 1;
        return Math.Clamp(halves, 1, 10);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var v = ValueAt(e.GetPosition(this));
        if (v != _hover) { _hover = v; InvalidateVisual(); }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = 0;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var clicked = ValueAt(e.GetPosition(this));
        if (clicked == 0) return;
        var chosen = clicked == Value ? 0 : clicked;
        e.Handled = true;
        if (Command is { } command && command.CanExecute(chosen)) command.Execute(chosen);
        RaiseEvent(new RatingChosenEventArgs(RatingChosenEvent, this, chosen));
    }

    public override void Render(DrawingContext context)
    {
        var shown = _hover > 0 && IsEnabled ? _hover : Value;
        var filled = !IsEnabled ? DisabledBrush : _hover > 0 ? HoverBrush : FilledBrush;
        var empty = IsEnabled ? EmptyBrush : DisabledBrush;
        var typeface = new Typeface(FontFamily.Default);
        var height = Bounds.Height;

        // Area trasparente su tutta la larghezza, così il puntatore viene rilevato anche tra le stelle.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        for (var i = 0; i < 5; i++)
        {
            var x = i * StarWidth;
            var full = shown >= (i + 1) * 2;
            var half = shown == i * 2 + 1;
            var glyph = new FormattedText("★", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, StarSize, full ? filled : empty);
            var origin = new Point(x + (StarWidth - glyph.Width) / 2, (height - glyph.Height) / 2);
            context.DrawText(glyph, origin);
            if (half)
            {
                var halfGlyph = new FormattedText("★", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, StarSize, filled);
                using (context.PushClip(new Rect(origin.X, 0, glyph.Width / 2, height)))
                    context.DrawText(halfGlyph, origin);
            }
        }
    }
}

public sealed class RatingChosenEventArgs(RoutedEvent routedEvent, object source, int value) : RoutedEventArgs(routedEvent, source)
{
    /// <summary>Nuovo voto in mezze stelle (0 = nessun voto).</summary>
    public int Value { get; } = value;
}
