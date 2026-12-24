using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;

namespace Gust.Tray.Ui;

/// <summary>
/// The round colour buttons of every lighting box. Real buttons, so the keyboard and a screen reader reach them; the theme's "Dot"
/// style draws them, with a thin edge (<see cref="System.Windows.Controls.Control.BorderBrush"/>) that keeps white visible on a light page.
/// </summary>
internal static class ColourDot
{
    /// <summary>The colours offered, with the names a screen reader says.</summary>
    public static readonly (Color Color, string Name)[] Choices =
    [
        (Palette.Rgb(0x7F, 0xD8, 0xFF), "Light blue"), (Palette.Rgb(0x2F, 0x6B, 0xFF), "Blue"),
        (Palette.Rgb(0x9B, 0x5C, 0xFF), "Purple"), (Palette.Rgb(0xFF, 0x4F, 0xA3), "Pink"),
        (Palette.Rgb(0xFF, 0x5E, 0x57), "Red"), (Palette.Rgb(0xFF, 0xB5, 0x47), "Orange"),
        (Palette.Rgb(0x5E, 0xE6, 0xA8), "Green"), (Palette.Rgb(0xFF, 0xFF, 0xFF), "White"),
    ];

    /// <summary>One button; its <see cref="FrameworkElement.Tag"/> is the colour.</summary>
    public static Button Make((Color Color, string Name) choice, double size, Thickness margin, Action pick)
    {
        var (color, name) = choice;
        var dot = new Button
        {
            Width = size, Height = size, Margin = margin, Background = Palette.Brush(color), Tag = color,
            ToolTip = $"{name} (#{color.R:X2}{color.G:X2}{color.B:X2})",
        };
        dot.SetResourceReference(FrameworkElement.StyleProperty, "Dot");
        dot.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "Line");
        AutomationProperties.SetName(dot, name);
        dot.Click += (_, _) => pick();
        return dot;
    }
}
