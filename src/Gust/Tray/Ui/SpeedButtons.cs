using System.Windows;
using System.Windows.Controls;
using Gust.Core.Control;
using Gust.Core.Tray;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Gust.Tray.Ui;

/// <summary>The four <see cref="SpeedChoice"/> buttons, for the Overview and the 3D view.</summary>
internal sealed class SpeedButtons
{
    private readonly Dictionary<SpeedChoice, RadioButton> _buttons = [];
    private readonly Func<SpeedChoice, bool> _send;
    private SpeedChoice? _shown;
    private bool _showing;
    private bool _sent; // by Checked, so the Click that follows it does not send again

    /// <param name="send">Sends the choice; false when it was not sent, and the buttons then go back to the real one.</param>
    public SpeedButtons(System.Windows.Controls.Panel host, Style chip, Func<SpeedChoice, object> content, Func<SpeedChoice, bool> send)
    {
        _send = send;
        var radioGroup = "speed-" + Guid.NewGuid().ToString("N"); // radio groups are shared per window
        foreach (var choice in SpeedChoices.All)
        {
            var button = new RadioButton { Style = chip, Content = content(choice), GroupName = radioGroup };
            System.Windows.Automation.AutomationProperties.SetName(button, $"{choice}, {SpeedChoices.Hint(choice)}");
            // A screen reader only checks the button: no Click. A press on the lit button only clicks: no Checked. Both send.
            button.Checked += (_, _) => { if (!_showing) { _sent = true; Send(choice); } };
            button.Click += (_, _) => { if (!_sent) Send(choice); _sent = false; };
            button.PreviewMouseDown += (_, _) => _sent = false;
            button.PreviewKeyDown += (_, _) => _sent = false;
            _buttons[choice] = button;
            host.Children.Add(button);
        }
    }

    /// <summary>Lights the choice the service runs; null lights none.</summary>
    public void Show(SpeedChoice? choice)
    {
        _shown = choice;
        _showing = true;
        try { foreach (var (c, button) in _buttons) button.IsChecked = c == choice; }
        finally { _showing = false; }
    }

    private void Send(SpeedChoice choice)
    {
        if (!_send(choice)) Show(_shown);
    }
}
