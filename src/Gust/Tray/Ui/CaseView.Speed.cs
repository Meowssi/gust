using System.Windows;
using System.Windows.Controls;
using Gust.Core.Control;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Time;
using Gust.Core.Tray;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Gust.Tray.Ui;

/// <summary>
/// The 3D view's speed strip (AI case spec): the main page's speed controls for "All fans" or a group. Gust sets speed by group,
/// so selecting a fan picks its group, and the strip says how many fans change with it. It sends only the main page's own speed and
/// hand-over commands, so every floor and fail-safe applies unchanged. Compiled into the AI build only.
/// </summary>
internal sealed class CaseSpeed : Border
{
    private const int LowestFloor = 30;

    private readonly Func<Func<State, IReadOnlyList<object>>, bool> _send;
    private readonly Style _chip;
    private readonly WrapPanel _targets = new();
    private readonly Dictionary<FanMode, RadioButton> _modes = [];
    private readonly Slider _slider = new() { Maximum = 100, Minimum = LowestFloor, Width = 240, VerticalAlignment = VerticalAlignment.Center };
    private readonly CommitSlider _commit;
    private readonly RadioButton _max;
    private readonly StackPanel _sliderRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _value = new() { FontSize = 13, Width = 56, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _note = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };
    private readonly Button _handOver = new() { Content = "Let Gust control the card's fans", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) };
    private readonly string _radioGroup = "case-speed-" + Guid.NewGuid().ToString("N"); // radio groups are shared per window

    private State? _state;
    private string? _chosen; // a group id; null is "All fans"
    private bool _useSelection;
    private IReadOnlyList<string> _selectedGroups = [];
    private string _selectionKey = "", _targetsKey = "";

    public CaseSpeed(Func<Func<State, IReadOnlyList<object>>, bool> send, IClock clock, Style chip, Style preset, Style panel)
    {
        _send = send;
        _chip = chip;
        Style = panel;
        Padding = new Thickness(14, 12, 14, 6);
        Margin = new Thickness(0, 10, 0, 0);
        _handOver.Style = preset;
        _note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        _value.SetResourceReference(TextBlock.ForegroundProperty, "Text");

        var top = new WrapPanel();
        var label = new TextBlock { Text = "Speed for", FontSize = 13, Margin = new Thickness(0, 0, 12, 8), VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        top.Children.Add(label);
        top.Children.Add(_targets);

        var controls = new WrapPanel();
        foreach (var (mode, name) in new[] { (FanMode.Auto, "Auto"), (FanMode.Manual, "Manual") })
        {
            var button = new RadioButton { Style = chip, Content = name, GroupName = _radioGroup + "-mode" };
            button.Click += (_, _) => SetMode(mode);
            _modes[mode] = button;
            controls.Children.Add(button);
        }
        // Max is Gust's "Max now", which is for every fan, so it shows for "All fans" only.
        _max = new RadioButton { Style = chip, Content = "Max", GroupName = _radioGroup + "-mode" };
        _max.Click += (_, _) => { _commit!.Retarget(); _send(s => TrayCommands.MaxNowSwitch(s, true)); };
        controls.Children.Add(_max);
        _sliderRow.Children.Add(_slider);
        _sliderRow.Children.Add(_value);
        controls.Children.Add(_sliderRow);

        var all = new StackPanel();
        all.Children.Add(top);
        all.Children.Add(controls);
        all.Children.Add(_note);
        all.Children.Add(_handOver);
        Child = all;

        _commit = new CommitSlider(_slider, clock, SetSpeed);
        _commit.Moving += v => _value.Text = $"{v}%";
        _handOver.Click += (_, _) => HandOver();
    }

    /// <summary>Shows the speed of what is chosen. A new selection in the view becomes the target at once.</summary>
    public void Update(State state, IReadOnlyList<string> selected)
    {
        _state = state;
        List<string> groups = [.. state.Groups.Where(g => g.FanKeys.Any(selected.Contains)).Select(g => g.Id)];
        var key = string.Join('|', selected);
        if (key != _selectionKey)
        {
            _selectionKey = key;
            _useSelection = selected.Count > 0;
            _commit.Retarget();
        }
        else if (_useSelection && !groups.SequenceEqual(_selectedGroups)) _commit.Retarget(); // a selected fan changed group
        _selectedGroups = groups;
        Render();
    }

    private bool IsAll => !_useSelection && _chosen is null;

    /// <summary>The target's groups; empty for "All fans", and also when the target has nothing to set (see <see cref="IsAll"/>).</summary>
    private List<GroupState> Targets(State s)
    {
        var ids = _useSelection ? _selectedGroups : _chosen is { } one ? [one] : [];
        return [.. s.Groups.Where(g => ids.Contains(g.Id))];
    }

    private void Render()
    {
        if (_state is not { } s) return;
        RenderTargets(s);
        var all = IsAll;
        var groups = Targets(s);
        // A target with no group left must not fall through to "All fans".
        var nothing = !all && groups.Count == 0;
        var modes = groups.Select(g => g.Mode).Distinct().ToList();
        var mode = all ? StateView.OverallMode(s) : modes.Count == 1 ? modes[0] : (FanMode?)null;
        foreach (var (m, button) in _modes)
        {
            button.IsEnabled = !nothing;
            button.IsChecked = !nothing && !s.MaxNow && mode == m;
        }
        _max.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
        _max.IsChecked = all && s.MaxNow;

        var covered = all ? [.. StateView.ControlGroups(s)] : groups;
        _commit.SetFloor(covered.Select(g => g.FloorPercent).DefaultIfEmpty(LowestFloor).Max());
        _commit.ShowServiceValue(covered.Select(g => g.ManualSpeed).DefaultIfEmpty(100).Max());
        _value.Text = $"{_commit.Value}%";
        _sliderRow.Visibility = !nothing && !s.MaxNow && mode == FanMode.Manual ? Visibility.Visible : Visibility.Collapsed;
        _note.Text = Note(s, all, groups, mode);
        _handOver.Visibility = CardFansLeftAlone(s, groups).Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private string Note(State s, bool all, IReadOnlyList<GroupState> groups, FanMode? mode)
    {
        if (s.MaxNow) return "Max now is on: every fan is at 100%. Picking Auto or Manual ends it.";
        if (all && mode == FanMode.Manual && StateView.SharedManualSpeed(s) is { Mixed: true })
            return "The groups run at different speeds; the slider shows the highest. A change sets them all, except the pump.";
        if (all)
            return mode switch
            {
                FanMode.Auto => "Each group follows its own curve. The pump keeps its own setting.",
                FanMode.Manual => "One speed for every group. The pump keeps its own setting.",
                _ => "The groups are set differently. A pick here sets them all, except the pump.",
            };
        if (groups.Count == 0) return "There is no speed to set for what is selected.";
        var fans = CaseFans.List(s);
        var lines = groups.Select(g =>
        {
            var count = fans.Count(f => g.FanKeys.Contains(f.Key));
            var line = $"{g.Name}: {(count == 0 ? "no fans" : count == 1 ? "1 fan" : $"{count} fans, which change together")}.";
            if (g.InputMissing) line += $" No {GroupView.InputText(g.Input)} reading: running at 100%.";
            else if (g.Mode == FanMode.Auto) line += $" Follows the {Following(g.Input)}, now {g.TargetPercent}%.";
            var alone = fans.Count(f => g.FanKeys.Contains(f.Key) && !f.Controlled);
            if (alone > 0) line += alone == count ? " Gust is not controlling it: switch that on first." : $" Gust is not controlling {alone} of them.";
            return line;
        });
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The temperature a group follows, as the middle of a sentence ("CPU" keeps its capitals).</summary>
    internal static string Following(GroupInput input) => input switch
    {
        GroupInput.Cpu => "CPU temperature",
        GroupInput.Gpu => "graphics card temperature",
        _ => "hotter of CPU and graphics card",
    };

    /// <summary>Graphics card fans in the target that Gust could control and does not.</summary>
    private static List<string> CardFansLeftAlone(State s, IReadOnlyList<GroupState> groups) =>
        [.. s.Controllers.Where(c => !c.Gone && c.Source == FanSourceIds.GraphicsCard)
            .SelectMany(c => c.Ports.Where(p => p.CanControl && !p.NoFan && (!p.Controlled || p.Releasing)).Select(p => new FanKey(c.Source, c.Key, p.Port).ToString()))
            .Where(k => groups.Any(g => g.FanKeys.Contains(k)))];

    private void RenderTargets(State s)
    {
        var groups = GroupView.Rows(s).Select(r => (r.Group.Id, r.Group.Name)).ToList();
        var several = _selectedGroups.Count > 1;
        var picked = IsAll ? null : _useSelection ? _selectedGroups.Count == 1 ? _selectedGroups[0] : null : _chosen;
        var key = $"{string.Join('|', groups.Select(g => g.Id + ":" + g.Name))}|{several}|{_useSelection}|{_chosen}|{picked}";
        if (key == _targetsKey) return;
        _targetsKey = key;
        _targets.Children.Clear();
        void Add(string name, bool on, Action pick)
        {
            var button = new RadioButton { Style = _chip, Content = name, GroupName = _radioGroup + "-target", IsChecked = on };
            button.Click += (_, _) => { pick(); _commit.Retarget(); Render(); };
            _targets.Children.Add(button);
        }
        Add(TrayLighting.AllFansName, IsAll, () => { _useSelection = false; _chosen = null; });
        foreach (var (id, name) in groups)
            Add(name, picked == id, () => { _useSelection = false; _chosen = id; });
        if (several) Add("Selected fans' groups", _useSelection, () => _useSelection = true);
    }

    private void SetMode(FanMode mode)
    {
        _commit.Retarget();
        if (IsAll) { _send(s => TrayCommands.Mode(s, mode)); return; }
        _send(s => [.. Targets(s).SelectMany(g => TrayCommands.GroupMode(s, g.Id, mode))]);
    }

    private void SetSpeed(int percent)
    {
        if (IsAll) { _send(s => TrayCommands.AllManual(s, percent)); return; }
        _send(s => [.. Targets(s).SelectMany(g => TrayCommands.GroupManual(s, g.Id, percent))]);
    }

    private void HandOver() =>
        _send(s => [.. CardFansLeftAlone(s, Targets(s)).SelectMany(k => TrayCommands.HandOver(s, k, true))]);
}
