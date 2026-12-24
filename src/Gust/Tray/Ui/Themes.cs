using System.Windows;
using System.Windows.Media;
using Gust.Core.Tray;
using Microsoft.Win32;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace Gust.Tray.Ui;

/// <summary>A soft patch of colour behind the glass: its middle as a part of the window's width and height.</summary>
internal sealed record Blob(Color Color, double X, double Y, double Reach);

/// <summary>
/// One look's colours. Every brush the windows use comes from here. The Mac looks are solid; the glass looks put see-through panels
/// over <see cref="Blobs"/>. <see cref="Page"/>, <see cref="Menu"/> and <see cref="Stage"/> are always solid.
/// </summary>
internal sealed record ThemeColors(
    Color Page, Color Side, Color Bar, Color Card, Color CardEnd, Color Edge, Color EdgeEnd, Color Menu, Color Stage,
    Color Raised, Color Control, Color SegmentBack, Color Segment, Color Line, Color Track,
    Color Text, Color Muted, Color Accent, Color Warm, Color Hot, Color Good, Color NavOn, Color NavOnText,
    IReadOnlyList<Blob> Blobs)
{
    public bool Glass => Blobs.Count > 0;
}

internal static class Themes
{
    private const string PrefsKey = @"Software\Gust";

    public static ThemeColors Colors(ThemeName t) => t switch
    {
        ThemeName.MacDark => new(
            Page: Hex("#1E1E20"), Side: Hex("#2A2A2D"), Bar: Hex("#242426"), Card: Hex("#2B2B2E"), CardEnd: Hex("#2B2B2E"),
            Edge: Hex("#1AFFFFFF"), EdgeEnd: Hex("#1AFFFFFF"), Menu: Hex("#323236"), Stage: Hex("#2B2B2E"),
            Raised: Hex("#3D3D41"), Control: Hex("#38383C"), SegmentBack: Hex("#17FFFFFF"), Segment: Hex("#636368"),
            Line: Hex("#1AFFFFFF"), Track: Hex("#24FFFFFF"), Text: Hex("#F5F5F7"), Muted: Hex("#B4B4BB"), Accent: Hex("#0A84FF"),
            Warm: Hex("#FF9F0A"), Hot: Hex("#FF453A"), Good: Hex("#30D158"), NavOn: Hex("#0A66D8"), NavOnText: Hex("#FFFFFF"), Blobs: []),

        ThemeName.MacLight => new(
            Page: Hex("#F6F6F7"), Side: Hex("#E9E8EC"), Bar: Hex("#FBFBFC"), Card: Hex("#FFFFFF"), CardEnd: Hex("#FFFFFF"),
            Edge: Hex("#17000000"), EdgeEnd: Hex("#17000000"), Menu: Hex("#FFFFFF"), Stage: Hex("#FFFFFF"),
            Raised: Hex("#E9E9EC"), Control: Hex("#FFFFFF"), SegmentBack: Hex("#11000000"), Segment: Hex("#FFFFFF"),
            Line: Hex("#17000000"), Track: Hex("#1A000000"), Text: Hex("#1D1D1F"), Muted: Hex("#646469"), Accent: Hex("#007AFF"),
            Warm: Hex("#A35200"), Hot: Hex("#D70015"), Good: Hex("#28A745"), NavOn: Hex("#0A66D8"), NavOnText: Hex("#FFFFFF"), Blobs: []),

        ThemeName.GlassDark => new(
            Page: Hex("#0B0B1C"), Side: Hex("#9E28283A"), Bar: Hex("#00000000"), Card: Hex("#B028283A"), CardEnd: Hex("#90161622"),
            Edge: Hex("#45FFFFFF"), EdgeEnd: Hex("#16FFFFFF"), Menu: Hex("#24243A"), Stage: Hex("#1B1B2C"),
            Raised: Hex("#2EFFFFFF"), Control: Hex("#1CFFFFFF"), SegmentBack: Hex("#9E28283A"), Segment: Hex("#47FFFFFF"),
            Line: Hex("#1FFFFFFF"), Track: Hex("#29FFFFFF"), Text: Hex("#FFFFFF"), Muted: Hex("#CFD0DE"), Accent: Hex("#0A84FF"),
            Warm: Hex("#FFB340"), Hot: Hex("#FF6961"), Good: Hex("#30D158"), NavOn: Hex("#47FFFFFF"), NavOnText: Hex("#FFFFFF"),
            Blobs: [new(Hex("#5B3DF5"), 0.12, 0.18, 0.40), new(Hex("#0AA5FF"), 0.82, 0.08, 0.36), new(Hex("#FF3D8B"), 0.70, 0.78, 0.38), new(Hex("#00C9A7"), 0.22, 0.92, 0.36)]),

        ThemeName.GlassLight => new(
            Page: Hex("#CFD8FF"), Side: Hex("#8CFFFFFF"), Bar: Hex("#00000000"), Card: Hex("#A8FFFFFF"), CardEnd: Hex("#6BFFFFFF"),
            Edge: Hex("#F2FFFFFF"), EdgeEnd: Hex("#8CFFFFFF"), Menu: Hex("#F4F5FF"), Stage: Hex("#EEF0FF"),
            Raised: Hex("#C0FFFFFF"), Control: Hex("#8CFFFFFF"), SegmentBack: Hex("#8CFFFFFF"), Segment: Hex("#FFFFFF"),
            Line: Hex("#17000000"), Track: Hex("#1F000000"), Text: Hex("#14141A"), Muted: Hex("#3F3F52"), Accent: Hex("#0070EB"),
            Warm: Hex("#9A4F00"), Hot: Hex("#C4000F"), Good: Hex("#229A3E"), NavOn: Hex("#FFFFFF"), NavOnText: Hex("#14141A"),
            Blobs: [new(Hex("#8E7BFF"), 0.12, 0.18, 0.42), new(Hex("#53C7FF"), 0.84, 0.10, 0.40), new(Hex("#FF8FB8"), 0.72, 0.82, 0.42), new(Hex("#FFD27A"), 0.20, 0.92, 0.40)]),

        _ => throw new ArgumentOutOfRangeException(nameof(t)),
    };

    /// <summary>The window's background: one colour, or the colour patches the glass sits over.</summary>
    public static Brush PageBrush(ThemeColors c)
    {
        if (!c.Glass) return Palette.Brush(c.Page);
        var drawing = new DrawingGroup();
        var all = new RectangleGeometry(new Rect(0, 0, 1, 1));
        drawing.Children.Add(new GeometryDrawing(Palette.Brush(c.Page), null, all));
        foreach (var b in c.Blobs)
        {
            var patch = new RadialGradientBrush
            {
                Center = new Point(b.X, b.Y), GradientOrigin = new Point(b.X, b.Y), RadiusX = b.Reach, RadiusY = b.Reach * 1.4,
            };
            patch.GradientStops.Add(new GradientStop(b.Color, 0));
            patch.GradientStops.Add(new GradientStop(Color.FromArgb(0, b.Color.R, b.Color.G, b.Color.B), 1));
            drawing.Children.Add(new GeometryDrawing(patch, null, all));
        }
        var brush = new DrawingBrush(drawing) { Stretch = Stretch.Fill, Viewbox = new Rect(0, 0, 1, 1), ViewboxUnits = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }

    private static Brush Fade(Color from, Color to)
    {
        if (from == to) return Palette.Brush(from);
        var brush = new LinearGradientBrush(from, to, new Point(0, 0), new Point(0.35, 1));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Puts a look's brushes and shapes into <paramref name="resources"/> (the XAML reads them as DynamicResource, so the
    /// window repaints) and into <see cref="Palette"/> for the code-drawn parts.
    /// </summary>
    public static void Apply(ThemeName t, ResourceDictionary resources)
    {
        var c = Colors(t);
        Palette.Set(c);
        void Set(string key, Color color) => resources[key] = Palette.Brush(color);
        Color Faint(Color of, byte alpha) => Color.FromArgb(alpha, of.R, of.G, of.B);

        resources["Page"] = PageBrush(c);
        resources["Panel"] = Fade(c.Card, c.CardEnd);
        resources["PanelEdge"] = Fade(c.Edge, c.EdgeEnd);
        Set("Side", c.Side);
        Set("Bar", c.Bar);
        Set("Menu", c.Menu);
        Set("Raised", c.Raised);
        Set("Control", c.Control);
        Set("SegmentBack", c.SegmentBack);
        Set("SegmentOn", c.Segment);
        Set("Line", c.Line);
        Set("Track", c.Track);
        Set("Stage", c.Stage);
        Set("Text", c.Text);
        Set("Muted", c.Muted);
        Set("Ice", c.Accent);
        Set("AccentFill", Hex("#0A66D8")); // behind white words, where the brighter accent is too pale to read
        Set("OnAccent", System.Windows.Media.Colors.White);
        Set("Warm", c.Warm);
        Set("Hot", c.Hot);
        Set("Good", c.Good);
        Set("NavOn", c.NavOn);
        Set("NavOnText", c.NavOnText);
        Set("IceSoft", Faint(c.Accent, 0x30));
        Set("WarmSoft", Faint(c.Warm, 0x33));
        Set("HotSoft", Faint(c.Hot, 0x33));

        // Shapes: a Mac window is squared off with a flush sidebar; glass floats rounded pieces over the page.
        var glass = c.Glass;
        resources["CardRadius"] = new CornerRadius(glass ? 26 : 12);
        resources["WidgetRadius"] = new CornerRadius(glass ? 26 : 18);
        resources["ControlRadius"] = new CornerRadius(glass ? 17 : 7);
        resources["SegmentOuterRadius"] = new CornerRadius(glass ? 21 : 8);
        resources["SegmentRadius"] = new CornerRadius(glass ? 18 : 6);
        resources["NavRadius"] = new CornerRadius(glass ? 22 : 7);
        resources["SideRadius"] = new CornerRadius(glass ? 28 : 0);
        resources["SideMargin"] = glass ? new Thickness(12, 12, 0, 12) : new Thickness(0);
        resources["SideEdge"] = glass ? new Thickness(1) : new Thickness(0, 0, 1, 0);
        resources["SideEdgeBrush"] = Palette.Brush(glass ? c.Edge : c.Line);
        resources["NavHeight"] = glass ? 44d : 32d;
        resources["BarEdge"] = new Thickness(0, 0, 0, glass ? 0 : 1);
        resources["PillBack"] = glass ? Fade(c.Card, c.CardEnd) : System.Windows.Media.Brushes.Transparent;
        resources["PillEdge"] = new Thickness(glass ? 1 : 0);
        resources["ToolbarMargin"] = glass ? new Thickness(12, 12, 12, 0) : new Thickness(0);
        resources["BannerMargin"] = glass ? new Thickness(12, 12, 12, 0) : new Thickness(24, 12, 24, 0);
        resources["BannerListMargin"] = glass ? new Thickness(12, 0, 12, 0) : new Thickness(24, 0, 24, 0);
        resources["ToolbarPadding"] = glass ? new Thickness(0) : new Thickness(24, 0, 24, 0);
        resources["ToolbarHeight"] = glass ? 46d : 52d;
        resources["PillPadding"] = glass ? new Thickness(22, 0, 22, 0) : new Thickness(0);
        resources["ContentPadding"] = glass ? new Thickness(12) : new Thickness(24, 18, 24, 24);
        resources["GlassOnly"] = glass ? Visibility.Visible : Visibility.Collapsed;
        resources["ThumbWidth"] = glass ? 32d : 20d;
        resources["ThumbHeight"] = glass ? 22d : 20d;
        resources["SwitchWidth"] = glass ? 56d : 40d;
        resources["KnobWidth"] = glass ? 32d : 20d;
    }

    /// <summary>The saved look (per user, in the registry).</summary>
    public static ThemeName Load() => ThemeChoice.Parse(LoadPreference("Theme"));

    /// <summary>Saves a per-user preference; returns an error message or null.</summary>
    public static string? SavePreference(string name, string value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PrefsKey);
            key.SetValue(name, value, RegistryValueKind.String);
            return null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return ex.Message;
        }
    }

    public static string? LoadPreference(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PrefsKey);
            return key?.GetValue(name) as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private static Color Hex(string s) => (Color)System.Windows.Media.ColorConverter.ConvertFromString(s);
}
