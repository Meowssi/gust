using System.Windows;
using System.Windows.Controls;
using Gust.Core.Ipc;
using Gust.Core.Tray;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace Gust.Tray.Ui;

/// <summary>
/// "Which fan is which?": how to find a fan by lighting it up, then put it where it really sits. Shown above the fan list until the
/// user closes it (remembered per user), and reopened from a button there. Only text: it sends nothing. Not in the setup wizard,
/// whose view has no lighting controls, and not when Gust can light no fan.
/// </summary>
internal sealed partial class CaseView
{
    private const string HelpPreference = "CaseHelp", HelpClosed = "closed";

    private bool _helpOpen = Themes.LoadPreference(HelpPreference) != HelpClosed;

    private void AddFanHelp(State s)
    {
        if (_lighting is null || !TrayLighting.LitFans(s).Any()) return;
        if (!_helpOpen)
        {
            var open = new Button { Content = "Which fan is which?", Style = Res("Preset"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 8) };
            open.Click += (_, _) => SetHelp(true);
            _side.Children.Add(open);
            return;
        }

        var steps = new StackPanel();
        steps.Children.Add(Text("Which fan is which?", size: 14, bright: true));
        string[] lines =
        [
            "1. Click a fan in the list below.",
            "2. Under the picture, press Rainbow, or any look your other fans do not have. Only that fan changes.",
            "3. Look in your PC: the fan that changed is that one.",
            "4. Drag it from the list to the same spot on the picture.",
            "5. With it still selected, press “Use the … look” to put its lights back.",
        ];
        foreach (var line in lines) steps.Children.Add(Text(line, margin: new Thickness(0, 5, 0, 0)));
        steps.Children.Add(Text("Each spot is saved as soon as you place a fan. Only fans whose lights Gust can set can be found this way.",
            margin: new Thickness(0, 8, 0, 0)));
        var close = new Button { Content = "Got it", Style = Res("Preset"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        close.Click += (_, _) => SetHelp(false);
        steps.Children.Add(close);

        var box = new Border { Child = steps, Padding = new Thickness(12), Margin = new Thickness(0, 2, 0, 10), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        box.SetResourceReference(Border.BorderBrushProperty, "Ice");
        box.SetResourceReference(Border.BackgroundProperty, "IceSoft");
        _side.Children.Add(box);
    }

    private void SetHelp(bool open)
    {
        _helpOpen = open;
        // Only how the window looks: if it cannot be saved the box simply shows again next time.
        Themes.SavePreference(HelpPreference, open ? "open" : HelpClosed);
        Refresh(force: true);
    }
}
