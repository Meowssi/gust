using System.Windows;
using System.Windows.Controls;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Tray;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Gust.Tray.Ui;

/// <summary>
/// The 3D view's speed strip: the Overview's one speed choice, for every fan. It sends only the main page's own speed and hand-over
/// commands, so every floor and fail-safe applies unchanged. Compiled into the AI build only.
/// </summary>
internal sealed class CaseSpeed : Border
{
    private readonly Func<Func<State, IReadOnlyList<object>>, bool> _send;
    private readonly Dictionary<SpeedChoice, RadioButton> _choices = [];
    private readonly TextBlock _note = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };
    private readonly Button _handOver = new() { Content = "Let Gust control the card's fans", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) };

    private State? _state;
    private IReadOnlyList<string> _selected = [];

    public CaseSpeed(Func<Func<State, IReadOnlyList<object>>, bool> send, Style chip, Style preset, Style panel)
    {
        _send = send;
        Style = panel;
        Padding = new Thickness(14, 12, 14, 6);
        Margin = new Thickness(0, 10, 0, 0);
        _handOver.Style = preset;
        _note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var controls = new WrapPanel();
        var label = new TextBlock { Text = "Fan speed", FontSize = 13, Margin = new Thickness(0, 0, 12, 8), VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        controls.Children.Add(label);
        var radioGroup = "case-speed-" + Guid.NewGuid().ToString("N"); // radio groups are shared per window
        foreach (var choice in SpeedChoices.All)
        {
            var button = new RadioButton { Style = chip, Content = choice.ToString(), GroupName = radioGroup };
            button.Click += (_, _) => { if (!_send(s => TrayCommands.Speed(s, choice))) Render(); }; // not sent: show the real one again
            _choices[choice] = button;
            controls.Children.Add(button);
        }

        var all = new StackPanel();
        all.Children.Add(controls);
        all.Children.Add(_note);
        all.Children.Add(_handOver);
        Child = all;
        _handOver.Click += (_, _) => _send(s => [.. CardFansLeftAlone(s).SelectMany(k => TrayCommands.HandOver(s, k, true))]);
    }

    /// <summary>Shows the choice; the selection only decides whether the graphics card's hand-over is offered.</summary>
    public void Update(State state, IReadOnlyList<string> selected)
    {
        _state = state;
        _selected = [.. selected];
        Render();
    }

    private void Render()
    {
        if (_state is not { } s) return;
        var now = SpeedChoices.Current(s);
        foreach (var (choice, button) in _choices) button.IsChecked = choice == now;
        _note.Text = $"{SpeedChoices.Explain(now)} {SpeedChoices.Now(s)}";
        _handOver.Visibility = CardFansLeftAlone(s).Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>With a graphics card fan selected: the card's fans that Gust could control and does not.</summary>
    private List<string> CardFansLeftAlone(State s) =>
        !_selected.Any(k => k.StartsWith(FanSourceIds.GraphicsCard + "|", StringComparison.Ordinal)) ? [] :
        [.. s.Controllers.Where(c => !c.Gone && c.Source == FanSourceIds.GraphicsCard)
            .SelectMany(c => c.Ports.Where(p => p.CanControl && !p.NoFan && (!p.Controlled || p.Releasing)).Select(p => new FanKey(c.Source, c.Key, p.Port).ToString()))];
}
