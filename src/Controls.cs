using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Grabber;

/// <summary>
/// Holds one child and opens or folds it away smoothly: the height grows as the child fades in, and what lies below
/// slides with it. Until the control is first on screen, changes land at once, so a list read at start does not animate.
///
/// The fade is done with a veil, not with see-through drawing: a flat sheet of the color behind the child lies over
/// it and thins away. To the eye it is the same fade. But a see-through child has to be drawn into a copy of itself
/// first, as large as the child, on every frame, and the memory for those copies stays with the app afterward
/// (measured: 7 to 15 MB per large card). The veil is one flat rectangle.
/// </summary>
public sealed class Reveal : Decorator
{
    public static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<Reveal, bool>(nameof(IsOpen));
    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<Reveal, double>(nameof(Progress));
    /// <summary>The color behind the child, which the veil takes. The page's own color when not given; a card's color for things inside a card.</summary>
    public static readonly StyledProperty<IBrush?> VeilProperty = AvaloniaProperty.Register<Reveal, IBrush?>(nameof(Veil));
    public bool IsOpen { get => GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }
    public double Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public IBrush? Veil { get => GetValue(VeilProperty); set => SetValue(VeilProperty, value); }
    public static readonly TimeSpan Time = TimeSpan.FromMilliseconds(300);
    /// <summary>Set once at start when Windows has animations turned off: everything lands at once.</summary>
    public static bool Still;
    private static readonly Color Page = Color.Parse("#0D0E11");

    private sealed class Sheet : Control
    {
        public Color Color; public double Alpha;
        public Sheet() => IsHitTestVisible = false;
        public override void Render(DrawingContext context)
        {
            if (Alpha > 0.004) context.FillRectangle(new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color, Alpha), new Rect(Bounds.Size));
        }
    }
    private readonly Sheet veil = new() { Alpha = 1, Color = Page };

    static Reveal()
    {
        AffectsMeasure<Reveal>(ProgressProperty);
        ClipToBoundsProperty.OverrideDefaultValue<Reveal>(true);
    }

    public Reveal() { IsHitTestVisible = false; VisualChildren.Add(veil); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsOpenProperty) Progress = IsOpen ? 1 : 0;
        else if (change.Property == ProgressProperty)
        {
            double p = Progress;
            // The fade runs a little ahead of the fold on the way out and a little behind on the way in.
            veil.Alpha = 1 - Math.Clamp(p * 1.6 - 0.6, 0, 1);
            veil.IsVisible = veil.Alpha > 0.004 && p > 0;
            veil.InvalidateVisual();
            IsHitTestVisible = p > 0.9;
            if (Child is { } child) child.IsVisible = p > 0;
        }
        else if (change.Property == VeilProperty) { veil.Color = (Veil as ISolidColorBrush)?.Color ?? Page; veil.InvalidateVisual(); }
        else if (change.Property == ChildProperty)
        {
            if (Child is { } child) child.IsVisible = Progress > 0;
            // The veil lies over the child, so it has to come after it.
            VisualChildren.Remove(veil); VisualChildren.Add(veil);
        }
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (!Still) Transitions ??= [new DoubleTransition { Property = ProgressProperty, Duration = Time, Easing = new CubicEaseOut() }];
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        veil.Measure(default);
        if (Child is not { } child) return default;
        child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return new Size(child.DesiredSize.Width, child.DesiredSize.Height * Progress);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // The child keeps its full height and is cut by this control's edge, so it never squashes while moving.
        Child?.Arrange(new Rect(0, 0, finalSize.Width, Child.DesiredSize.Height));
        veil.Arrange(new Rect(finalSize));
        return finalSize;
    }
}

/// <summary>
/// The filling line on a download. It glides to each new value, unless Windows has animations turned off, in which
/// case it simply shows it.
/// </summary>
public sealed class FillBar : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<FillBar, double>(nameof(Value));
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    private static readonly IBrush Fill = new SolidColorBrush(Color.Parse("#FF6B4A")).ToImmutable();

    static FillBar() => AffectsRender<FillBar>(ValueProperty);
    public FillBar()
    {
        if (!Reveal.Still) Transitions = [new DoubleTransition { Property = ValueProperty, Duration = TimeSpan.FromMilliseconds(350), Easing = new CubicEaseOut() }];
    }

    public override void Render(DrawingContext context) =>
        context.FillRectangle(Fill, new Rect(0, 0, Bounds.Width * Math.Clamp(Value, 0, 1), Bounds.Height));
}

/// <summary>A line with two handles, for keeping only a part of a video. Lo and Hi run from 0 to 1.</summary>
public sealed class RangeBar : Control
{
    public static readonly StyledProperty<double> LoProperty = AvaloniaProperty.Register<RangeBar, double>(nameof(Lo), 0, defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<double> HiProperty = AvaloniaProperty.Register<RangeBar, double>(nameof(Hi), 1, defaultBindingMode: BindingMode.TwoWay);
    public double Lo { get => GetValue(LoProperty); set => SetValue(LoProperty, value); }
    public double Hi { get => GetValue(HiProperty); set => SetValue(HiProperty, value); }

    private static readonly IBrush Track = new SolidColorBrush(Color.Parse("#2C3039")).ToImmutable();
    private static readonly IBrush Fill = new SolidColorBrush(Color.Parse("#FF6B4A")).ToImmutable();
    /// <summary>The whole video's length in seconds, so the smallest part and each key press are one second, whatever the length.</summary>
    public static readonly StyledProperty<double> SpanProperty = AvaloniaProperty.Register<RangeBar, double>(nameof(Span));
    public double Span { get => GetValue(SpanProperty); set => SetValue(SpanProperty, value); }
    private const double Pad = 4;
    private double Second => Span > 1 ? 1 / Span : 0.01;
    private double Gap => Math.Min(0.5, Second);
    private int held;   // 0 none, 1 the low handle, 2 the high one

    static RangeBar()
    {
        AffectsRender<RangeBar>(LoProperty, HiProperty);
        FocusableProperty.OverrideDefaultValue<RangeBar>(true);
    }
    public RangeBar() { Height = 26; Cursor = new Cursor(StandardCursorType.SizeWestEast); }

    private double X(double part) => Pad + part * (Bounds.Width - Pad * 2);

    public override void Render(DrawingContext context)
    {
        double mid = Bounds.Height / 2, lo = X(Lo), hi = X(Hi);
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));   // the whole strip takes the pointer
        context.DrawRectangle(Track, null, new RoundedRect(new Rect(Pad, mid - 2, Bounds.Width - Pad * 2, 4), 2));
        context.DrawRectangle(Fill, null, new Rect(lo, mid - 2, Math.Max(0, hi - lo), 4));
        context.DrawRectangle(Brushes.White, null, new RoundedRect(new Rect(lo - 3, mid - 8, 6, 16), 3));
        context.DrawRectangle(Brushes.White, null, new RoundedRect(new Rect(hi - 3, mid - 8, 6, 16), 3));
    }

    private void MoveTo(double x)
    {
        double part = Math.Clamp((x - Pad) / Math.Max(1, Bounds.Width - Pad * 2), 0, 1);
        if (held == 1) Lo = Math.Min(part, Hi - Gap);
        else if (held == 2) Hi = Math.Max(part, Lo + Gap);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        double x = e.GetPosition(this).X;
        held = Math.Abs(x - X(Lo)) <= Math.Abs(x - X(Hi)) ? 1 : 2;
        e.Pointer.Capture(this); MoveTo(x); Focus(); e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); if (held != 0) MoveTo(e.GetPosition(this).X); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); held = 0; e.Pointer.Capture(null); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); held = 0; }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Arrows nudge the end by a second; with Shift, the start; with Ctrl, ten seconds at a time.
        double step = e.Key == Key.Left ? -Second : e.Key == Key.Right ? Second : 0;
        if (step == 0) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) step *= 10;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Lo = Math.Clamp(Lo + step, 0, Hi - Gap);
        else Hi = Math.Clamp(Hi + step, Lo + Gap, 1);
        e.Handled = true;
    }
}
