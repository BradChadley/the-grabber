using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Grabber;

/// <summary>
/// The app's name, drawn: a small, light, wide-set THE over a very large, heavy GRABBER in one sweep of color, and
/// under it the bar from the app's icon. At launch the letters rise into place one after another. The bar is not
/// decoration only: while downloads run it fills with how far along they all are. When a link is in, the whole mark
/// steps down to a small size to give the room to the work.
/// </summary>
public sealed class Wordmark : Control
{
    /// <summary>A link is in: the mark is small.</summary>
    public static readonly StyledProperty<bool> IsSmallProperty = AvaloniaProperty.Register<Wordmark, bool>(nameof(IsSmall));
    /// <summary>1 = full size, 0 = small; glides between the two.</summary>
    public static readonly StyledProperty<double> BigProperty = AvaloniaProperty.Register<Wordmark, double>(nameof(Big), 1);
    /// <summary>The launch entrance, 0 to 1.</summary>
    public static readonly StyledProperty<double> IntroProperty = AvaloniaProperty.Register<Wordmark, double>(nameof(Intro));
    /// <summary>How far along all downloads are, 0 to 1; below 0 when nothing is downloading.</summary>
    public static readonly StyledProperty<double> ShareProperty = AvaloniaProperty.Register<Wordmark, double>(nameof(Share), -1);
    /// <summary>The bar's fill as drawn; glides after Share.</summary>
    public static readonly StyledProperty<double> FillProperty = AvaloniaProperty.Register<Wordmark, double>(nameof(Fill));
    public bool IsSmall { get => GetValue(IsSmallProperty); set => SetValue(IsSmallProperty, value); }
    public double Big { get => GetValue(BigProperty); set => SetValue(BigProperty, value); }
    public double Intro { get => GetValue(IntroProperty); set => SetValue(IntroProperty, value); }
    public double Share { get => GetValue(ShareProperty); set => SetValue(ShareProperty, value); }
    public double Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    private const string Word = "GRABBER", Lead = "THE";
    private const double LargeSize = 112, SmallSize = 34, LeadSize = 19;
    private static readonly Typeface Heavy = new("Segoe UI", FontStyle.Normal, FontWeight.Black);
    private static readonly Typeface Light = new("Segoe UI Variable Display, Segoe UI", FontStyle.Normal, FontWeight.Light);
    private static readonly Color From = Color.Parse("#FF9A4D"), Mid = Color.Parse("#FF6B4A"), To = Color.Parse("#FF4670");
    private static readonly Color LeadColor = Color.Parse("#ECEEF1");
    private static readonly IBrush LeadBrush = new SolidColorBrush(LeadColor).ToImmutable();
    private static readonly IBrush Track = new SolidColorBrush(Color.Parse("#23262E")).ToImmutable();

    static Wordmark()
    {
        AffectsMeasure<Wordmark>(BigProperty);
        AffectsRender<Wordmark>(IntroProperty, FillProperty, ShareProperty);
    }

    public Wordmark()
    {
        if (Reveal.Still) { Intro = 1; return; }
        Transitions =
        [
            new DoubleTransition { Property = BigProperty, Duration = TimeSpan.FromMilliseconds(340), Easing = new CubicEaseOut() },
            new DoubleTransition { Property = IntroProperty, Duration = TimeSpan.FromMilliseconds(950), Easing = new LinearEasing() },
            new DoubleTransition { Property = FillProperty, Duration = TimeSpan.FromMilliseconds(350), Easing = new CubicEaseOut() },
        ];
    }

    protected override void OnLoaded(RoutedEventArgs e) { base.OnLoaded(e); Intro = 1; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsSmallProperty) Big = IsSmall ? 0 : 1;
        else if (change.Property == ShareProperty) Fill = Math.Clamp(Share, 0, 1);
    }

    private static double Lerp(double small, double large, double t) => small + (large - small) * t;
    private static double Ease(double t) { t = Math.Clamp(t, 0, 1); return 1 - Math.Pow(1 - t, 3); }
    private static FormattedText Text(string s, Typeface face, double size, IBrush brush) => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush);

    /// <summary>Everything about one drawing of the mark at a given width: sizes, and where each letter sits.</summary>
    private readonly record struct Plan(double Size, double Width, double Height, double LeadHeight, double WordTop, double WordHeight, double BarTop, double BarHeight, double[] Starts, Geometry?[] Letters);

    // The letter shapes are built once for a given size and width and kept: the launch entrance and the bar redraw
    // the mark dozens of times without the size changing, and must not rebuild (and throw away) the shapes each time.
    private Plan kept; private double keptBig = -1, keptAvailable = -1;
    private IBrush? sweep; private double sweepLeft = -1, sweepWidth = -1, sweepHeight = -1;
    private static FormattedText[]? leadGlyphs;

    private Plan Lay(double available)
    {
        if (keptBig == Big && keptAvailable == available && kept.Letters is not null) return kept;
        keptBig = Big; keptAvailable = available;
        return kept = Build(available);
    }

    private Plan Build(double available)
    {
        double big = Math.Clamp(Big, 0, 1), size = Lerp(SmallSize, LargeSize, big);
        // Letters are set one by one, a touch closer than the font would set them: heavy capitals read as one block that way.
        double Advance(double at) { double w = 0; foreach (char c in Word) w += Text(c.ToString(), Heavy, at, Brushes.White).WidthIncludingTrailingWhitespace - at * 0.012; return w; }
        double width = Advance(size);
        // A narrow window gets a smaller mark instead of a clipped one.
        if (!double.IsInfinity(available) && available > 40 && width > available) { size *= available / width; width = Advance(size); }

        var starts = new double[Word.Length]; var letters = new Geometry?[Word.Length];
        double x = 0, top = double.MaxValue, bottom = 0;
        for (int i = 0; i < Word.Length; i++)
        {
            var glyph = Text(Word[i].ToString(), Heavy, size, Brushes.White);
            starts[i] = x; letters[i] = glyph.BuildGeometry(new Point(x, 0));
            if (letters[i] is { } shape) { top = Math.Min(top, shape.Bounds.Top); bottom = Math.Max(bottom, shape.Bounds.Bottom); }
            x += glyph.WidthIncludingTrailingWhitespace - size * 0.012;
        }
        if (top == double.MaxValue) top = 0;
        double wordHeight = bottom - top;
        double leadHeight = (LeadSize * 0.74 + 16) * big;             // THE and the air under it, gone when small
        double padTop = Lerp(10, 34, big), gap = Lerp(7, 16, big), bar = Lerp(3, 6, big), padBottom = Lerp(16, 34, big);
        double wordTop = padTop + leadHeight - top;                   // where a letter's own box must start for its ink to land right
        double barTop = padTop + leadHeight + wordHeight + gap;
        return new Plan(size, width, barTop + bar + padBottom, leadHeight, wordTop, wordHeight, barTop, bar, starts, letters);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var plan = Lay(availableSize.Width);
        return new Size(Math.Min(plan.Width, double.IsInfinity(availableSize.Width) ? plan.Width : availableSize.Width), plan.Height);
    }

    public override void Render(DrawingContext context)
    {
        var plan = Lay(Bounds.Width);
        double big = Math.Clamp(Big, 0, 1), intro = Math.Clamp(Intro, 0, 1);
        double left = Math.Round((Bounds.Width - plan.Width) / 2);
        // One sweep of color across the whole word, not one per letter. Made again only when the mark moves or resizes.
        if (sweep is null || sweepLeft != left || sweepWidth != plan.Width || sweepHeight != plan.Height)
        {
            sweepLeft = left; sweepWidth = plan.Width; sweepHeight = plan.Height;
            sweep = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(left, 0, RelativeUnit.Absolute), EndPoint = new RelativePoint(left + plan.Width, plan.Height, RelativeUnit.Absolute),
                GradientStops = { new GradientStop(From, 0), new GradientStop(Mid, 0.5), new GradientStop(To, 1) },
            }.ToImmutable();
        }

        // THE: light and wide-set, centered over the word; it fades as the mark steps down.
        double leadShow = Ease(intro / 0.45) * big;
        if (leadShow > 0.01)
        {
            double spacing = LeadSize * 0.62, total = 0;
            var glyphs = leadGlyphs ??= Lead.Select(c => Text(c.ToString(), Light, LeadSize, LeadBrush)).ToArray();
            foreach (var g in glyphs) total += g.WidthIncludingTrailingWhitespace + spacing;
            total -= spacing;
            double lx = (Bounds.Width - total) / 2, ly = Lerp(10, 34, big) - LeadSize * 0.3;
            // Faded through the color, not by drawing see-through (which costs a copy of what is drawn).
            var shade = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(LeadColor, leadShow * 0.9);
            foreach (var g in glyphs) { g.SetForegroundBrush(shade); context.DrawText(g, new Point(lx, ly)); lx += g.WidthIncludingTrailingWhitespace + spacing; }
        }

        // GRABBER: each letter rises into place a moment after the one before it.
        for (int i = 0; i < plan.Letters.Length; i++)
        {
            if (plan.Letters[i] is not { } shape) continue;
            double arrive = Ease((intro - 0.12 - i * 0.075) / 0.42);
            if (arrive <= 0.005) continue;
            // While a letter is still arriving it is drawn with a thinner version of the same sweep; once there, with the kept one.
            IBrush paint = arrive >= 0.995 ? sweep : new Avalonia.Media.Immutable.ImmutableLinearGradientBrush(
                [new Avalonia.Media.Immutable.ImmutableGradientStop(0, From), new Avalonia.Media.Immutable.ImmutableGradientStop(0.5, Mid), new Avalonia.Media.Immutable.ImmutableGradientStop(1, To)],
                arrive, startPoint: new RelativePoint(left, 0, RelativeUnit.Absolute), endPoint: new RelativePoint(left + plan.Width, plan.Height, RelativeUnit.Absolute));
            using (context.PushTransform(Matrix.CreateTranslation(left, plan.WordTop + (1 - arrive) * plan.Size * 0.32)))
                context.DrawGeometry(paint, null, shape);
        }

        // The bar from the icon. It draws itself in from the middle; while downloads run it is their progress.
        double drawn = Ease((intro - 0.55) / 0.45), barWidth = plan.Width * drawn;
        if (barWidth > 1)
        {
            double barLeft = left + (plan.Width - barWidth) / 2, radius = plan.BarHeight / 2;
            bool working = Share >= 0;
            if (working)
            {
                context.DrawRectangle(Track, null, new RoundedRect(new Rect(barLeft, plan.BarTop, barWidth, plan.BarHeight), radius));
                double filled = barWidth * Math.Clamp(Fill, 0, 1);
                if (filled > plan.BarHeight) context.DrawRectangle(sweep, null, new RoundedRect(new Rect(barLeft, plan.BarTop, filled, plan.BarHeight), radius));
            }
            else context.DrawRectangle(sweep, null, new RoundedRect(new Rect(barLeft, plan.BarTop, barWidth, plan.BarHeight), radius));
        }
    }
}
