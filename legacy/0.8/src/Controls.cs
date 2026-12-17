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
/// The place Settings opens in. One number, Progress, moves everything, so nothing can come apart: the window's height
/// glides (a short window has to grow to hold the panel), the panel unfolds from the middle of what is there, the screen
/// behind dims, and the rows come into view under a soft edge that sweeps down. Closing is the same way back.
/// </summary>
public sealed class Stage : Decorator
{
    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<Stage, double>(nameof(Progress));
    public double Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    /// <summary>What lies behind: its height is the window's when the panel is closed.</summary>
    public Control? Behind;
    /// <summary>The soft edge over the rows.</summary>
    public Sweep? Edge;
    public Control? Rows, Head;
    /// <summary>The height the place had when the panel was asked for, when that is not its own (an edge was dragged, the window was restored): the glide starts from there. 0 for its own.</summary>
    public double From;
    /// <summary>The part of the way by which the panel is solid.</summary>
    public const double Shown = 0.42;
    /// <summary>
    /// And by which, on the way out, it is gone: before the slow end of the motion, where a see-through outline over the
    /// link box would linger as boxes within boxes.
    /// </summary>
    private const double Gone = 0.14;
    /// <summary>Called for each step, with the progress.</summary>
    public Action<double>? Moved;
    private const double Below = 12;   // air under the panel
    private const double Above = 44;   // the title strip
    private bool ready;
    /// <summary>The way under way: where it set out (in progress and in height) and where it goes.</summary>
    private double setOut, height, goal = 1;
    private void SetOut(double to) { setOut = Progress; height = Progress <= 0 && From > 0 ? From : Progress <= 0 ? 0 : Bounds.Height; goal = to; }

    static Stage() => AffectsMeasure<Stage>(ProgressProperty);
    public Stage() { IsHitTestVisible = false; Background = Brushes.Transparent; }
    private IBrush Background { get; }
    public override void Render(DrawingContext context) => context.FillRectangle(Background, new Rect(Bounds.Size));   // always there, so it takes the clicks beside the panel from the very moment it is to

    /// <summary>The panel is measured and laid out, not yet in view: what that costs is paid before anything moves.</summary>
    public void Ready() { SetOut(1); ready = Moving = IsHitTestVisible = true; InvalidateVisual(); if (Child is { } c) { c.Opacity = 0; c.IsVisible = true; } InvalidateMeasure(); }
    public void Go(bool open)
    {
        // It takes the clicks until it is all the way back, so none lands on what is still behind it.
        ready = false; IsHitTestVisible = true; InvalidateVisual();
        turn++; Moving = true; SetOut(open ? 1 : 0);
        if (Reveal.Still || TopLevel.GetTopLevel(this) is not { } top) { Progress = open ? 1 : 0; Settle(); return; }
        // Out with a soft landing, back a little quicker. Turned around half-way, it takes half as long.
        double from = Progress, to = open ? 1 : 0, long_ = (open ? 480 : 420) * Math.Sqrt(Math.Abs(to - from)), at = 0;
        if (from == to) { Settle(); return; }
        var easing = new SplineEasing(0.38, 0.0, 0.2, 1.0);
        int mine = turn; TimeSpan? last = null;
        void Step(TimeSpan now)
        {
            if (mine != turn) return;
            // A frame that comes late (a busy PC) moves things no further than a frame should: the glide takes a moment
            // longer instead of jumping.
            at += last is { } before ? Math.Clamp((now - before).TotalMilliseconds, 0, 20) : 0;
            last = now;
            double t = Math.Min(1, at / long_);
            Progress = t >= 1 ? to : from + (to - from) * easing.Ease(t);
            if (t < 1) top.RequestAnimationFrame(Step); else { turn++; Settle(); }
        }
        top.RequestAnimationFrame(Step);
        // Frames stop coming when the window is minimized or covered up by the lock screen: it still gets where it was going.
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { if (mine == turn && Progress != to) { turn++; Progress = to; Settle(); } }, TimeSpan.FromMilliseconds(long_ * 2.5 + 100));
    }
    /// <summary>On its way: neither the panel nor what is behind it takes the keyboard.</summary>
    public bool Moving { get; private set; }
    private int turn;
    /// <summary>At rest, whichever way it came there (also when it was sent back before it had begun).</summary>
    private void Settle()
    {
        Moving = false;
        if (Progress <= 0) { From = 0; IsHitTestVisible = false; if (Child is { } child) child.IsVisible = false; }
        Moved?.Invoke(Progress); Rested?.Invoke(Progress);
    }
    public Action<double>? Rested;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ProgressProperty) return;
        double p = Progress;
        if (Child is { } child) { child.IsVisible = p > 0 || ready; child.Opacity = Math.Clamp((p - Gone) / (Shown - Gone), 0, 1); }
        // A fade here makes each thing drawn see-through by itself, not the panel as a whole: rows, card and the screen
        // behind would all show through one another (that was the flash). So the panel fades in empty, and its rows are
        // drawn only once it is solid, under the sweep.
        if (Rows is { } rows) rows.Opacity = p >= Shown ? 1 : 0;
        if (Head is { } head) head.Opacity = Math.Clamp((p - Shown * 0.8) / (Shown * 0.5), 0, 1);
        Edge?.Set(p);
        Moved?.Invoke(p);
    }

    protected override Size MeasureOverride(Size available)
    {
        if (Child is not { IsVisible: true } child) return default;
        child.Measure(new Size(available.Width, double.PositiveInfinity));
        // Open, it asks for its own height only, and the place takes the taller of the two: what is behind may change.
        if (Progress >= 1) { From = 0; return new Size(0, child.DesiredSize.Height + Below); }
        double rest = Behind?.DesiredSize.Height ?? 0, full = Math.Max(rest, child.DesiredSize.Height + Below);   // (the window keeps it on the screen)
        // Not past what the window may grow to, or it would stand still at that for part of the way.
        if (TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Normal } w) full = Math.Max(Math.Min(full, w.MaxHeight - Above), Math.Min(rest, full));
        // From the height it had when it set out to the one at the end of this way, whichever way: turned around, it does
        // not go back to where it came from but on to where it belongs.
        double end = goal > 0 ? full : rest, left = setOut == goal ? 0 : Math.Clamp((Progress - goal) / (setOut - goal), 0, 1);
        return new Size(0, end + ((height > 0 ? height : rest) - end) * left);
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (Child is not { IsVisible: true } child) return size;
        double p = Progress, rest = Behind?.DesiredSize.Height ?? 0, want = child.DesiredSize.Height;
        // How tall the place is when the panel is closed and when it is open. (A window that keeps its height has one answer.)
        double open = size.Height, closed = size.Height;
        if (TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Normal, SizeToContent: SizeToContent.Height } w2)
        {
            closed = Math.Min(From > 0 ? From : rest, size.Height);
            open = Math.Max(size.Height, Math.Min(want + Below, w2.MaxHeight - w2.ClientSize.Height + size.Height));
        }
        double tall = Math.Min(want, open - Below), small = Math.Max(72, Math.Min(tall * 0.62, closed - Below - 24));
        small = Math.Min(small, tall);
        double h = small + (tall - small) * p;
        double topOpen = (open - Below - tall) / 2, topClosed = Math.Max(0, (closed - Below - small) / 2);
        double y = topClosed + (topOpen - topClosed) * p;
        double w = Math.Min(child.DesiredSize.Width, size.Width);
        child.Arrange(new Rect(Math.Round((size.Width - w) / 2), y, w, Math.Max(0, Math.Min(h, size.Height - y))));
        return size;
    }
}

/// <summary>A sheet of the panel's own color with a soft upper edge: it slides down off the rows as the panel opens.</summary>
public sealed class Sweep : Control
{
    private const double Soft = 140;
    private static readonly Color Card = Color.Parse("#15171C");
    private static readonly IBrush Solid = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Card);
    private static readonly IBrush Fade = new Avalonia.Media.Immutable.ImmutableLinearGradientBrush(
        [new(0, Color.FromArgb(0, Card.R, Card.G, Card.B)), new(1, Card)], startPoint: new RelativePoint(0, 0, RelativeUnit.Relative), endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));
    private double at;
    public Sweep() { IsHitTestVisible = false; ClipToBounds = true; }
    public void Set(double p)
    {
        // It starts once there is a panel to see and is off the last row just as the panel comes to rest.
        at = Math.Clamp((p - Stage.Shown) / (1 - Stage.Shown), 0, 1);
        // Not while the panel is see-through: there are no rows to cover then, and the two would add up to a box in the box.
        IsVisible = p >= Stage.Shown && p < 1; InvalidateVisual();
    }
    public override void Render(DrawingContext context)
    {
        double h = Bounds.Height, y = at * (h + Soft) - Soft;
        context.FillRectangle(Fade, new Rect(0, y, Bounds.Width, Soft));
        if (y + Soft < h) context.FillRectangle(Solid, new Rect(0, y + Soft, Bounds.Width, h - y - Soft));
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
