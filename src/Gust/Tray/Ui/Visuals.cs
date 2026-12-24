using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Gust.Core.Control;
using Gust.Core.Ipc;
using Gust.Core.Time;
using Gust.Core.Tray;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;
using Color = System.Windows.Media.Color;
using FlowDirection = System.Windows.FlowDirection;
using FontFamily = System.Windows.Media.FontFamily;
using Pen = System.Windows.Media.Pen;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Gust.Tray.Ui;

/// <summary>The current theme's colours, for code-drawn visuals (<see cref="Themes.Apply"/> sets them).</summary>
internal static class Palette
{
    static Palette() => Set(Themes.Colors(Gust.Core.Tray.ThemeChoice.Default));

    public static Color Page { get; private set; }
    public static Color Menu { get; private set; }
    public static Color Raised { get; private set; }
    public static Color Line { get; private set; }
    public static Color Text { get; private set; }
    public static Color Muted { get; private set; }
    public static Color Ice { get; private set; }
    public static Color Warm { get; private set; }
    public static Color Hot { get; private set; }
    public static Color Good { get; private set; }
    public static Color Track { get; private set; }

    /// <summary>UI thread only, like every visual that reads these.</summary>
    public static void Set(ThemeColors c)
    {
        Page = c.Page; Menu = c.Menu; Raised = c.Raised; Line = c.Line; Text = c.Text; Muted = c.Muted;
        Ice = c.Accent; Warm = c.Warm; Hot = c.Hot; Good = c.Good; Track = c.Track;
    }

    public static readonly FontFamily Display = Inter();
    public static readonly FontFamily Body = Display;

    /// <summary>The embedded Inter, with Segoe UI for any character it lacks. Same family as Theme.xaml's.</summary>
    private static FontFamily Inter()
    {
        // Gust makes no WPF Application object. Reading Current runs its one-time setup, without which a font asked
        // for before the first window is not found and Segoe UI is silently used instead.
        _ = System.Windows.Application.Current;
        return new FontFamily(new Uri("pack://application:,,,/Tray/Ui/"), "./Fonts/#Inter, Segoe UI");
    }

    public static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    public static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static Pen Pen(Color c, double width)
    {
        var p = new Pen(Brush(c), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        p.Freeze();
        return p;
    }

    /// <summary>
    /// Temperature colour in clear steps: accent up to 60 C, amber from 60 C, blending to red between 80 C and
    /// 90 C. (Blending blue into amber gave a muddy brown in between.)
    /// </summary>
    public static Color ForTemp(double? c)
    {
        if (c is not { } t) return Muted;
        if (t < 60) return Ice;
        if (t < 80) return Warm;
        return Lerp(Warm, Hot, (t - 80) / 10);
    }

    public static Color Lerp(Color a, Color b, double f)
    {
        f = Math.Clamp(f, 0, 1);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));
    }

    public static Color FromHsv(double hue, double s = 0.65, double v = 1)
    {
        hue = ((hue % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = hue switch
        {
            < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x),
            < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    public static FormattedText Text_(string s, FontFamily family, double size, Color color, FontWeight weight, double dpi) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal),
            size, Brush(color), dpi);
}

/// <summary>
/// One fan, drawn as a rotor that spins at a rate tied to its real RPM (scaled down so 1,700 rpm reads as a calm
/// spin, not a blur). Empty ports draw as a dashed ring; a stalled fan draws red. Spinning stops when Windows
/// animations are turned off.
/// </summary>
internal sealed class Rotor : FrameworkElement
{
    private const int Blades = 7;
    private const double VisualScale = 0.12; // rendered revolutions per real revolution
    private double _angle;
    private Geometry? _blade;

    public int? Rpm { get; set; }
    public bool NoFan { get; set; }
    public bool Stalled { get; set; }
    public Color Tint { get; set; } = Palette.Ice;

    public void Advance(double seconds)
    {
        if (NoFan || Stalled || Rpm is not > 0) return;
        _angle = (_angle + Rpm.Value / 60.0 * 360 * VisualScale * seconds) % 360;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(64, availableSize.Width), Math.Min(64, availableSize.Height));

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        var r = size / 2 - 2;
        dc.DrawEllipse(Palette.Brush(Palette.Track), null, c, r, r);
        if (NoFan)
        {
            var dashed = new Pen(Palette.Brush(Palette.Line), 1.5) { DashStyle = new DashStyle([3, 3], 0) };
            dashed.Freeze();
            dc.DrawEllipse(null, dashed, c, r, r);
            return;
        }
        var tint = Stalled ? Palette.Hot : Tint;
        dc.DrawEllipse(null, Palette.Pen(tint, 2), c, r, r);
        _blade ??= BladeGeometry();
        var bladeBrush = Palette.Brush(Color.FromArgb(Stalled ? (byte)90 : (byte)200, tint.R, tint.G, tint.B));
        var scale = (r - 5) / 30.0;
        for (var i = 0; i < Blades; i++)
        {
            dc.PushTransform(new TranslateTransform(c.X, c.Y));
            dc.PushTransform(new RotateTransform(_angle + i * 360.0 / Blades));
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawGeometry(bladeBrush, null, _blade);
            dc.Pop(); dc.Pop(); dc.Pop();
        }
        dc.DrawEllipse(Palette.Brush(Palette.Raised), Palette.Pen(tint, 1.5), c, r * 0.24, r * 0.24);
    }

    /// <summary>A swept blade, from the hub (radius 7) to the rim (radius 30), drawn around the origin.</summary>
    private static Geometry BladeGeometry()
    {
        var g = Geometry.Parse("M 0,-7 C 8,-12 14,-22 10,-30 C 4,-26 -2,-17 -4,-7 Z");
        g.Freeze();
        return g;
    }
}

/// <summary>A temperature ring: filled clockwise from the top as far as the value out of 100, with the value in the middle.</summary>
internal sealed class TempGauge : FrameworkElement
{
    private const double Max = 100;
    private const double Thickness = 11;

    public string Label { get; set; } = "";
    public double? Value { get; set; }

    /// <summary>The graphics card's ring is green while cool, so the two are told apart at a glance.</summary>
    public bool Card { get; set; }

    protected override Size MeasureOverride(Size availableSize) => new(108, 108);

    protected override void OnRender(DrawingContext dc)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var size = Math.Min(ActualWidth, ActualHeight);
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        var r = size / 2 - Thickness / 2 - 1;
        var color = Card && Value < 60 ? Palette.Good : Palette.ForTemp(Value);
        dc.DrawEllipse(null, Palette.Pen(Palette.Track, Thickness), c, r, r);
        if (Value is { } v && v > 0)
            dc.DrawGeometry(null, Palette.Pen(color, Thickness), Arc(c, r, 360 * Math.Clamp(v / Max, 0.01, 0.999)));

        var number = Value is { } t ? Math.Round(t).ToString("0", CultureInfo.CurrentCulture) + "°" : "--";
        var big = Palette.Text_(number, Palette.Display, size * 0.26, Palette.Text, FontWeights.SemiBold, dpi);
        dc.DrawText(big, new Point(c.X - big.Width / 2 + (Value is null ? 0 : size * 0.025), c.Y - big.Height / 2));
    }

    private static Geometry Arc(Point c, double r, double sweep)
    {
        Point At(double d)
        {
            var rad = (d - 90) * Math.PI / 180; // 0 is the top
            return new Point(c.X + r * Math.Cos(rad), c.Y + r * Math.Sin(rad));
        }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(At(0), false, false);
            ctx.ArcTo(At(sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }
}

/// <summary>A small line of recent values, scaled to its own range with a little head room so a steady speed draws flat.</summary>
internal sealed class Sparkline : FrameworkElement
{
    private double[] _values = [];

    public void SetValues(IEnumerable<double> values)
    {
        _values = [.. values];
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_values.Length < 2) return;
        double low = _values.Min(), high = _values.Max();
        var span = Math.Max(high - low, 200); // 200 rpm: small jitter does not look like a swing
        var middle = (high + low) / 2;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            for (var i = 0; i < _values.Length; i++)
            {
                var p = new Point(i * ActualWidth / (_values.Length - 1), ActualHeight / 2 - (_values[i] - middle) / span * (ActualHeight - 4));
                if (i == 0) ctx.BeginFigure(p, false, false);
                else ctx.LineTo(p, true, true);
            }
        }
        g.Freeze();
        dc.DrawGeometry(null, Palette.Pen(Palette.Ice, 2.5), g);
    }
}

/// <summary>
/// The Auto curve, edited in place: drag a point, double-click empty space to add one (up to 8), right-click a
/// point to remove it (at least 2 stay); the keyboard does the same (<see cref="Describe"/>). A vertical marker shows the temperature Auto is following right now.
/// </summary>
internal sealed class CurveEditor : FrameworkElement
{
    private const double MinT = 20, MaxT = 100, MinS = 30, MaxS = 100;
    private const double PadL = 44, PadR = 16, PadT = 14, PadB = 30;
    private const double HitRadius = 12;
    private const int MinPoints = 2, MaxPoints = 8;
    private List<CurvePoint> _points = [];
    private int _drag = -1;
    private int _hover = -1;
    private int _picked; // the point the keyboard works on

    public event Action? Edited;

    public double? CurrentTemp { get; set; }

    /// <summary>The selected group's lowest allowed speed: a drag or a new point never goes below it.</summary>
    public int FloorPercent { get; set; } = (int)MinS;

    public IReadOnlyList<CurvePoint> Points => _points;

    public CurveEditor()
    {
        Focusable = true;
        Cursor = Cursors.Arrow;
        SetResourceReference(FocusVisualStyleProperty, "FocusRing");
        Describe();
    }

    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
        new System.Windows.Automation.Peers.FrameworkElementAutomationPeer(this);

    /// <summary>What a screen reader says: the point the keyboard is on, and the keys.</summary>
    private void Describe()
    {
        var at = _picked < _points.Count ? $": point {_picked + 1} of {_points.Count}, {_points[_picked].TempC} degrees, {_points[_picked].SpeedPercent}%" : "";
        System.Windows.Automation.AutomationProperties.SetName(this, "Fan curve" + at);
        System.Windows.Automation.AutomationProperties.SetHelpText(this,
            "Left and Right pick a point. Up and Down change its speed. Shift with Left or Right changes its temperature. Insert adds a point, Delete removes it.");
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); InvalidateVisual(); }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); InvalidateVisual(); }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_points.Count == 0 || _drag >= 0) return;
        _picked = Math.Clamp(_picked, 0, _points.Count - 1);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var p = _points[_picked];
        switch (e.Key)
        {
            case Key.Left or Key.Right when !shift:
                _picked = Math.Clamp(_picked + (e.Key == Key.Left ? -1 : 1), 0, _points.Count - 1);
                break;
            case Key.Left or Key.Right:
                Move(_picked, p.TempC + (e.Key == Key.Left ? -1 : 1), p.SpeedPercent);
                break;
            case Key.Up or Key.Down:
                Move(_picked, p.TempC, p.SpeedPercent + (e.Key == Key.Up ? 1 : -1));
                break;
            case Key.Insert when _points.Count < MaxPoints:
                // Halfway to the next point, or to the end of the graph after the last one.
                var next = _picked + 1 < _points.Count ? _points[_picked + 1] : new CurvePoint((int)MaxT, p.SpeedPercent);
                var from = Math.Max(p.TempC + 1, (int)MinT);
                var to = _picked + 1 < _points.Count ? Math.Min(next.TempC - 1, (int)MaxT) : (int)MaxT;
                if (from > to) break; // no room between them inside the graph
                var t = Math.Clamp((p.TempC + next.TempC) / 2, from, to);
                _points.Insert(++_picked, new CurvePoint(t, (p.SpeedPercent + next.SpeedPercent) / 2));
                Edited?.Invoke();
                break;
            case Key.Delete when _points.Count > MinPoints:
                _points.RemoveAt(_picked);
                _picked = Math.Min(_picked, _points.Count - 1);
                Edited?.Invoke();
                break;
            default:
                return; // Tab and the rest work as everywhere
        }
        e.Handled = true;
        Describe();
        InvalidateVisual();
    }

    /// <summary>Moves a point within the graph and the group's floor. Temperatures keep rising: a point cannot pass its neighbours.</summary>
    private void Move(int i, int t, int s)
    {
        // A saved point may lie outside the graph (0 to 110 is allowed): it is not pulled in, nor pushed further out. So the point's
        // own temperature is always between lo and hi.
        var now = _points[i].TempC;
        var lo = Math.Min((int)MinT, now);
        var hi = Math.Max((int)MaxT, now);
        if (i > 0) lo = Math.Max(lo, _points[i - 1].TempC + 1);
        if (i < _points.Count - 1) hi = Math.Min(hi, _points[i + 1].TempC - 1);
        var to = new CurvePoint(Math.Clamp(t, lo, Math.Max(lo, hi)), (int)Math.Clamp(s, Math.Clamp(FloorPercent, MinS, MaxS), MaxS));
        if (_points[i] == to) return;
        _points[i] = to;
        Edited?.Invoke();
    }

    public void SetPoints(IEnumerable<CurvePoint> points)
    {
        _points = points.OrderBy(p => p.TempC).ToList();
        _picked = Math.Clamp(_picked, 0, Math.Max(0, _points.Count - 1));
        Describe();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 520 : availableSize.Width, 230);

    private Rect Plot => new(PadL, PadT, Math.Max(10, ActualWidth - PadL - PadR), Math.Max(10, ActualHeight - PadT - PadB));

    private Point ToScreen(double t, double s)
    {
        var p = Plot;
        return new Point(p.Left + (t - MinT) / (MaxT - MinT) * p.Width, p.Bottom - (s - MinS) / (MaxS - MinS) * p.Height);
    }

    private (int T, int S) FromScreen(Point pt)
    {
        var p = Plot;
        var t = MinT + (pt.X - p.Left) / p.Width * (MaxT - MinT);
        var s = MinS + (p.Bottom - pt.Y) / p.Height * (MaxS - MinS);
        return ((int)Math.Round(Math.Clamp(t, MinT, MaxT)), (int)Math.Round(Math.Clamp(s, Math.Clamp(FloorPercent, MinS, MaxS), MaxS)));
    }

    private int HitTest(Point pt)
    {
        for (var i = 0; i < _points.Count; i++)
        {
            var sp = ToScreen(_points[i].TempC, _points[i].SpeedPercent);
            if ((sp - pt).Length <= HitRadius) return i;
        }
        return -1;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var p = Plot;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // hit area
        var grid = Palette.Pen(Palette.Line, 1);
        foreach (var t in new[] { 20, 40, 60, 80, 100 })
        {
            var x = ToScreen(t, MinS).X;
            dc.DrawLine(grid, new Point(x, p.Top), new Point(x, p.Bottom));
            var ft = Palette.Text_($"{t}°", Palette.Body, 11.5, Palette.Muted, FontWeights.Normal, dpi);
            dc.DrawText(ft, new Point(x - ft.Width / 2, p.Bottom + 8));
        }
        foreach (var s in new[] { 30, 50, 70, 100 })
        {
            var y = ToScreen(MinT, s).Y;
            dc.DrawLine(grid, new Point(p.Left, y), new Point(p.Right, y));
            var ft = Palette.Text_($"{s}%", Palette.Body, 11.5, Palette.Muted, FontWeights.Normal, dpi);
            dc.DrawText(ft, new Point(p.Left - ft.Width - 8, y - ft.Height / 2));
        }
        if (FloorPercent > MinS)
        {
            var fy = ToScreen(MinT, FloorPercent).Y; // the group's floor: points cannot go under this line
            dc.DrawLine(new Pen(Palette.Brush(Palette.Warm), 1) { DashStyle = new DashStyle([3, 3], 0) }, new Point(p.Left, fy), new Point(p.Right, fy));
        }
        if (_points.Count == 0) return;

        // The line, flat outside the first and last point (as FanCurve works), with a soft fill under it.
        var line = new StreamGeometry();
        var fill = new StreamGeometry();
        var first = ToScreen(MinT, _points[0].SpeedPercent);
        var last = ToScreen(MaxT, _points[^1].SpeedPercent);
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(first, false, false);
            foreach (var pt in _points) ctx.LineTo(ToScreen(pt.TempC, pt.SpeedPercent), true, true);
            ctx.LineTo(last, true, true);
        }
        using (var ctx = fill.Open())
        {
            ctx.BeginFigure(new Point(first.X, p.Bottom), true, true);
            ctx.LineTo(first, false, false);
            foreach (var pt in _points) ctx.LineTo(ToScreen(pt.TempC, pt.SpeedPercent), false, false);
            ctx.LineTo(last, false, false);
            ctx.LineTo(new Point(last.X, p.Bottom), false, false);
        }
        var fillBrush = new LinearGradientBrush(Color.FromArgb(70, Palette.Ice.R, Palette.Ice.G, Palette.Ice.B),
            Color.FromArgb(0, Palette.Ice.R, Palette.Ice.G, Palette.Ice.B), 90);
        fillBrush.Freeze();
        dc.DrawGeometry(fillBrush, null, fill);
        dc.DrawGeometry(null, Palette.Pen(Palette.Ice, 2.5), line);

        if (CurrentTemp is { } now && _points.Count >= 1)
        {
            var speed = new FanCurve(_points).SpeedFor(now);
            var x = ToScreen(Math.Clamp(now, MinT, MaxT), MinS).X;
            var color = Palette.ForTemp(now);
            var marker = new Pen(Palette.Brush(color), 1.5) { DashStyle = new DashStyle([4, 3], 0) };
            dc.DrawLine(marker, new Point(x, p.Top), new Point(x, p.Bottom));
            var at = ToScreen(Math.Clamp(now, MinT, MaxT), speed);
            dc.DrawEllipse(Palette.Brush(color), null, at, 5, 5);
            // Label sits at the foot of the marker on its own backing, so the line never runs through it.
            var tag = Palette.Text_($"Now {Math.Round(now)}°, fans {speed}%", Palette.Display, 13, color, FontWeights.SemiBold, dpi);
            var tx = Math.Clamp(x + 10, p.Left + 4, p.Right - tag.Width - 12);
            var ty = p.Bottom - tag.Height - 10;
            dc.DrawRoundedRectangle(Palette.Brush(Palette.Menu), Palette.Pen(Palette.Line, 1),
                new Rect(tx - 6, ty - 3, tag.Width + 12, tag.Height + 6), 6, 6);
            dc.DrawText(tag, new Point(tx, ty));
        }

        for (var i = 0; i < _points.Count; i++)
        {
            var sp = ToScreen(_points[i].TempC, _points[i].SpeedPercent);
            var active = i == _drag || i == _hover || (i == _picked && IsKeyboardFocused);
            dc.DrawEllipse(Palette.Brush(Palette.Menu), Palette.Pen(Palette.Ice, 2.5), sp, active ? 8 : 6, active ? 8 : 6);
            if (active)
            {
                var ft = Palette.Text_($"{_points[i].TempC}° {_points[i].SpeedPercent}%", Palette.Body, 12, Palette.Text, FontWeights.SemiBold, dpi);
                var lx = Math.Clamp(sp.X - ft.Width / 2, 0, Math.Max(0, ActualWidth - ft.Width));
                dc.DrawText(ft, new Point(lx, sp.Y - 28 < 0 ? sp.Y + 12 : sp.Y - 28));
            }
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var pt = e.GetPosition(this);
        if (e.ClickCount == 2 && HitTest(pt) < 0 && _points.Count < MaxPoints)
        {
            var (t, s) = FromScreen(pt);
            if (_points.All(q => q.TempC != t))
            {
                _points.Add(new CurvePoint(t, s));
                _points.Sort((a, b) => a.TempC.CompareTo(b.TempC));
                _picked = _points.FindIndex(q => q.TempC == t); // the keyboard goes on from the new point
                Describe();
                Edited?.Invoke();
                InvalidateVisual();
            }
            return;
        }
        _drag = HitTest(pt);
        if (_drag < 0) return;
        _picked = _drag; // the keyboard goes on from the point last touched
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pt = e.GetPosition(this);
        if (_drag >= 0)
        {
            var (t, s) = FromScreen(pt);
            Move(_drag, t, s);
            Describe();
            InvalidateVisual();
            return;
        }
        var hover = HitTest(pt);
        Cursor = hover >= 0 ? Cursors.Hand : Cursors.Arrow;
        if (hover != _hover) { _hover = hover; InvalidateVisual(); }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        _drag = -1;
        ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_hover < 0) return;
        _hover = -1;
        InvalidateVisual();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        var i = HitTest(e.GetPosition(this));
        if (i < 0 || _points.Count <= MinPoints) return;
        _points.RemoveAt(i);
        if (i < _picked) _picked--; // still the same point
        _picked = Math.Min(_picked, _points.Count - 1);
        Describe();
        Edited?.Invoke();
        InvalidateVisual();
        e.Handled = true;
    }
}

/// <summary>
/// The history graph (spec §8 Logs): CPU and GPU temperature and the chosen readings on the left axis, average RPM per group as
/// dashed lines on the right axis, over the picked range (live 5 minutes up to 24 hours). A gap between samples
/// longer than the range's gap break, or a missing reading, breaks a line. Hovering shows the readings at that
/// moment.
/// </summary>
internal sealed class HistoryChart : FrameworkElement
{
    // Never close to any theme's accent (GPU line) or amber (CPU line).
    private static readonly Color[] RpmColors =
        [Palette.Rgb(0x9B, 0x5C, 0xFF), Palette.Rgb(0xFF, 0x4F, 0xA3), Palette.Rgb(0x4C, 0x6E, 0xFF), Palette.Rgb(0xB8, 0xD8, 0x4A)];
    /// <summary>
    /// Reading lines, by column. Solid and thinner than CPU and GPU; no teal, blue or amber, which the themes' GPU line and the CPU line use.
    /// </summary>
    private static readonly Color[] ReadingColors =
    [
        Palette.Rgb(0xA3, 0xE6, 0x35), Palette.Rgb(0xE8, 0x79, 0xF9), Palette.Rgb(0xF8, 0x71, 0x71),
        Palette.Rgb(0xC4, 0xB5, 0xFD), Palette.Rgb(0x94, 0xA3, 0xB8), Palette.Rgb(0xD4, 0xA3, 0x73),
    ];
    private const double PadL = 36, PadR = 50, PadT = 22, PadB = 24;
    private const double Lo = 20, Hi = 110;
    private IReadOnlyList<HistoryChunkSample> _samples = [];
    private IReadOnlyList<SeriesInfo> _readings = [];
    private IReadOnlyList<SeriesInfo> _groups = [];
    private ChartChoice _choice = ChartChoice.Default;
    private ChartRange _range = ChartRange.Live;
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    private Point? _hover;

    public static Color ReadingColor(int column) => ReadingColors[column % ReadingColors.Length];

    /// <param name="samples">Oldest first, already cut to the range; rows indexed by <paramref name="readings"/> and <paramref name="groups"/>.</param>
    public void SetData(IReadOnlyList<HistoryChunkSample> samples, IReadOnlyList<SeriesInfo> readings, IReadOnlyList<SeriesInfo> groups, ChartChoice choice,
        ChartRange range, DateTimeOffset now)
    {
        _samples = samples;
        _readings = readings;
        _groups = groups;
        _choice = choice;
        _range = range;
        _now = now;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width, 240);

    private Rect Plot => new(PadL, PadT, Math.Max(10, ActualWidth - PadL - PadR), Math.Max(10, ActualHeight - PadT - PadB));

    private double X(DateTimeOffset t, Rect plot)
    {
        var span = ChartRanges.Span(_range);
        return plot.Left + (t - (_now - span)).TotalSeconds / span.TotalSeconds * plot.Width;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        _hover = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var plot = Plot;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // hover area
        var grid = Palette.Pen(Palette.Line, 1);
        var rpmMax = GraphScale.RpmAxisMax(_samples);
        foreach (var t in new[] { 40, 60, 80, 100 })
        {
            var y = YTemp(t, plot);
            dc.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            var ft = Palette.Text_($"{t}°", Palette.Body, 11, Palette.Muted, FontWeights.Normal, dpi);
            dc.DrawText(ft, new Point(plot.Left - ft.Width - 6, y - ft.Height / 2));
        }
        foreach (var f in new[] { 0.0, 0.5, 1.0 })
        {
            var y = plot.Bottom - f * plot.Height;
            var ft = Palette.Text_($"{rpmMax * f:N0}", Palette.Body, 11, Palette.Muted, FontWeights.Normal, dpi);
            dc.DrawText(ft, new Point(plot.Right + 6, y - ft.Height / 2));
        }
        var axis = new[] { (0.0, ChartRanges.StartLabel(_range)), (0.5, ""), (1.0, "now") };
        foreach (var (f, label) in axis)
        {
            if (label.Length == 0) continue;
            var x = plot.Left + f * plot.Width;
            var ft = Palette.Text_(label, Palette.Body, 11, Palette.Muted, FontWeights.Normal, dpi);
            dc.DrawText(ft, new Point(Math.Clamp(x - ft.Width / 2, plot.Left, plot.Right - ft.Width), plot.Bottom + 6));
        }
        if (_samples.Count < 2)
        {
            var text = _range == ChartRange.Live ? "Live readings appear here every second." : "Nothing recorded in this range yet.";
            var ft = Palette.Text_(text, Palette.Body, 12.5, Palette.Muted, FontWeights.Normal, dpi);
            dc.DrawText(ft, new Point(plot.Left + (plot.Width - ft.Width) / 2, plot.Top + plot.Height / 2 - ft.Height));
            return;
        }

        // RPM lines first, dashed, so the temperatures sit on top. A group that never reported a speed
        // (no fans, or none spinning) gets no line and no legend entry.
        var groups = _samples.Max(s => s.AvgRpm.Count);
        var lx = plot.Left;
        for (var i = 0; i < groups; i++)
        {
            var index = i;
            if (!_samples.Any(s => index < s.AvgRpm.Count && s.AvgRpm[index] > 0)) continue;
            var pen = new Pen(Palette.Brush(RpmColors[i % RpmColors.Length]), 1.4) { DashStyle = new DashStyle([4, 3], 0) };
            pen.Freeze();
            Draw(dc, plot, s => index < s.AvgRpm.Count ? s.AvgRpm[index] : null, v => plot.Bottom - Math.Clamp(v / rpmMax, 0, 1) * plot.Height, pen);
            dc.DrawLine(pen, new Point(lx, 6), new Point(lx + 14, 6));
            var ft = Palette.Text_(GroupName(i) + " rpm", Palette.Body, 11, Palette.Muted, FontWeights.Normal, dpi);
            dc.DrawText(ft, new Point(lx + 20, 6 - ft.Height / 2));
            lx += 20 + ft.Width + 16;
        }
        foreach (var col in ChosenReadings())
        {
            var index = col;
            Draw(dc, plot, s => index < s.Readings.Count ? s.Readings[index] : null, v => YTemp(v, plot), Palette.Pen(ReadingColor(index), 1.5));
        }
        if (_choice.Gpu) Draw(dc, plot, s => s.GpuC, v => YTemp(v, plot), Palette.Pen(Palette.Ice, 2));
        if (_choice.Cpu) Draw(dc, plot, s => s.CpuC, v => YTemp(v, plot), Palette.Pen(Palette.Warm, 2));

        if (_hover is { } h && plot.Contains(h)) DrawReadout(dc, plot, h.X, dpi);
    }

    private string GroupName(int i) => i < _groups.Count ? _groups[i].Name : $"Group {i + 1}";

    /// <summary>The chosen readings' columns, in column order.</summary>
    private IEnumerable<int> ChosenReadings() =>
        Enumerable.Range(0, _readings.Count).Where(i => _choice.Readings.Contains(_readings[i].Key));

    private static double YTemp(double v, Rect plot) => plot.Bottom - (Math.Clamp(v, Lo, Hi) - Lo) / (Hi - Lo) * plot.Height;

    /// <summary>A vertical line at the nearest sample, with its time and readings in a small card.</summary>
    private void DrawReadout(DrawingContext dc, Rect plot, double mouseX, double dpi)
    {
        var nearest = _samples.MinBy(s => Math.Abs(X(s.Utc, plot) - mouseX))!;
        var x = X(nearest.Utc, plot);
        dc.DrawLine(Palette.Pen(Palette.Muted, 1), new Point(x, plot.Top), new Point(x, plot.Bottom));
        var ago = _now - nearest.Utc;
        var when = ago < TimeSpan.FromSeconds(2) ? "now"
            : ago < TimeSpan.FromMinutes(1) ? $"{ago.TotalSeconds:0} s ago"
            : ago < TimeSpan.FromHours(1) ? $"{ago.TotalMinutes:0} min ago"
            : nearest.Utc.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);
        var lines = new List<(string Text, Color Color)> { (when, Palette.Muted) };
        if (_choice.Cpu) lines.Add(($"CPU {Deg(nearest.CpuC)}", Palette.Warm));
        if (_choice.Gpu) lines.Add(($"GPU {Deg(nearest.GpuC)}", Palette.Ice));
        var dots = new List<(double? Value, Color Color)>();
        if (_choice.Cpu) dots.Add((nearest.CpuC, Palette.Warm));
        if (_choice.Gpu) dots.Add((nearest.GpuC, Palette.Ice));
        foreach (var col in ChosenReadings())
        {
            var v = col < nearest.Readings.Count ? nearest.Readings[col] : null;
            lines.Add(($"{_readings[col].Name} {Deg(v)}", ReadingColor(col)));
            dots.Add((v, ReadingColor(col)));
        }
        for (var i = 0; i < nearest.AvgRpm.Count; i++)
            if (nearest.AvgRpm[i] > 0) lines.Add(($"{GroupName(i)} {nearest.AvgRpm[i]:N0} rpm", RpmColors[i % RpmColors.Length]));
        var texts = lines.Select(l => Palette.Text_(l.Text, Palette.Body, 12, l.Color, FontWeights.SemiBold, dpi)).ToList();
        var w = texts.Max(t => t.Width) + 20;
        var hgt = texts.Sum(t => t.Height + 2) + 14;
        var left = x + 12 + w > plot.Right ? x - 12 - w : x + 12;
        var top = plot.Top + 4;
        dc.DrawRoundedRectangle(Palette.Brush(Palette.Menu), Palette.Pen(Palette.Line, 1), new Rect(left, top, w, hgt), 8, 8);
        var y = top + 7;
        foreach (var t in texts)
        {
            dc.DrawText(t, new Point(left + 10, y));
            y += t.Height + 2;
        }
        foreach (var (value, color) in dots)
            if (value is { } v && double.IsFinite(v)) dc.DrawEllipse(Palette.Brush(color), Palette.Pen(Palette.Menu, 2), new Point(x, YTemp(v, plot)), 4.5, 4.5);
    }

    private static string Deg(double? c) => c is { } v && double.IsFinite(v) ? $"{Math.Round(v):0}°" : "no reading";

    private void Draw(DrawingContext dc, Rect plot, Func<HistoryChunkSample, double?> pick, Func<double, double> toY, Pen pen)
    {
        var gap = ChartRanges.GapBreak(_range);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            var open = false;
            DateTimeOffset? prev = null;
            foreach (var s in _samples)
            {
                if (pick(s) is not { } v || !double.IsFinite(v)) { open = false; prev = null; continue; }
                if (prev is { } p && s.Utc - p > gap) open = false; // a gap (PC asleep, service restarting)
                prev = s.Utc;
                var pt = new Point(X(s.Utc, plot), toY(v));
                if (!open) { ctx.BeginFigure(pt, false, false); open = true; }
                else ctx.LineTo(pt, true, true);
            }
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }
}

/// <summary>
/// Makes a slider report a value once: when a drag or click ends, or 300 ms after the last key or wheel step.
/// A value it reported is not overwritten by the service's older value for 2 s, so the thumb does not jump
/// back while the service catches up (same rules as the old window's SliderRow).
/// </summary>
internal sealed class CommitSlider
{
    private static readonly TimeSpan Hold = TimeSpan.FromSeconds(2);
    private readonly System.Windows.Controls.Slider _slider;
    private readonly IClock _clock;
    private readonly Action<int> _committed;
    private readonly System.Windows.Threading.DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool _programmatic;
    private bool _pointer;
    private TimeSpan? _heldUntil;
    private int? _stands; // what the service was last shown or sent as having

    public event Action<int>? Moving;

    /// <summary>
    /// Send only a value that differs: a press and release without a move says nothing. For a slider whose send does more than set
    /// its own value (the Overview's lighting also clears every group's and fan's own look).
    /// </summary>
    public bool OnlyChanges { get; init; }

    public CommitSlider(System.Windows.Controls.Slider slider, IClock clock, Action<int> committed)
    {
        _slider = slider;
        _clock = clock;
        _committed = committed;
        slider.IsSnapToTickEnabled = true;
        slider.TickFrequency = 1;
        slider.SmallChange = 1;
        slider.LargeChange = 5;
        _debounce.Tick += (_, _) => { _debounce.Stop(); Commit(); };
        slider.ValueChanged += (_, _) =>
        {
            if (_programmatic) return;
            Moving?.Invoke((int)slider.Value);
            if (!_pointer) { _debounce.Stop(); _debounce.Start(); }
        };
        // handledEventsToo: with move-to-point on, a click on the track is handled by the Slider itself before
        // a plain handler would see it. A press means "wait for the release"; the release sends exactly once.
        slider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) =>
        {
            _pointer = true;
            _debounce.Stop();
        }), handledEventsToo: true);
        slider.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => Release()), handledEventsToo: true);
        slider.LostMouseCapture += (_, _) => { if (_pointer) Release(); };
    }

    public int Value => (int)_slider.Value;

    public void ShowServiceValue(int value)
    {
        if (_pointer || _debounce.IsEnabled) return;
        if (_heldUntil is { } until && _clock.Now < until) return;
        _programmatic = true;
        _slider.Value = value;
        _programmatic = false;
        _stands = value;
    }

    /// <summary>Drops the hold after a send, so the next service value shows at once (the slider now stands for something else).</summary>
    public void ForgetHold() => _heldUntil = null;

    /// <summary>
    /// Raises or lowers the slider's lowest value. Moving the value to fit is not the user's change, so nothing is sent for it.
    /// </summary>
    public void SetFloor(int minimum)
    {
        if (_pointer || _debounce.IsEnabled) return;
        _programmatic = true;
        _slider.Minimum = minimum;
        _programmatic = false;
    }

    /// <summary>The slider now stands for something else: a change not yet sent is dropped, and the next service value shows at once.</summary>
    public void Retarget()
    {
        _debounce.Stop();
        _pointer = false;
        _heldUntil = null;
    }

    private void Release()
    {
        if (!_pointer) return;
        _pointer = false;
        _debounce.Stop(); // a value change during the press must not send again 300 ms later
        Commit();
    }

    private void Commit()
    {
        var value = (int)_slider.Value;
        if (OnlyChanges && value == _stands) return;
        _stands = value;
        _heldUntil = _clock.Now + Hold;
        _committed(value);
    }
}
