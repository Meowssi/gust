using System.Windows;
using System.Windows.Controls;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Tray;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace Gust.Tray.Ui;

/// <summary>
/// The 3D view's speed strip: the Overview's one speed choice, for every fan. It sends only the main page's own speed and hand-over
/// commands, so every floor and fail-safe applies unchanged. Compiled into the AI build only.
/// </summary>
internal sealed class CaseSpeed : Border
{
    private readonly Func<Func<State, IReadOnlyList<object>>, bool> _send;
    private readonly SpeedButtons _choices;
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
        _choices = new SpeedButtons(controls, chip, choice => choice.ToString(), choice => _send(s => TrayCommands.Speed(s, choice)));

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
        _choices.Show(now);
        _note.Text = $"{SpeedChoices.Explain(now)} {SpeedChoices.Now(s)}";
        _handOver.Visibility = CardFansLeftAlone(s).Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The fans Gust could control and does not, on the graphics cards that have a fan selected.</summary>
    private List<string> CardFansLeftAlone(State s) =>
        [.. s.Controllers.Where(c => !c.Gone && c.Source == FanSourceIds.GraphicsCard
                && _selected.Any(k => FanKey.TryParse(k, out var key) && key.Source == c.Source && key.Device == c.Key))
            .SelectMany(c => c.Ports.Where(p => p.CanControl && !p.NoFan && (!p.Controlled || p.Releasing)).Select(p => new FanKey(c.Source, c.Key, p.Port).ToString()))];
}
