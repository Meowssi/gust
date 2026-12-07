using System.Windows;
using System.Windows.Controls;
using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Time;
using Gust.Core.Tray;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using LightEffect = Gust.Core.Lighting.Effect;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Gust.Tray.Ui;

/// <summary>
/// The 3D view's lighting strip (AI case spec): the main page's lighting controls for "All fans", a group, or the fans selected in
/// the view. It sends lighting commands only, by the same rules as the main page. Compiled into the AI build only.
/// </summary>
internal sealed class CaseLighting : Border
{
    private readonly Func<Func<State, IReadOnlyList<object>>, bool> _send;
    private readonly WrapPanel _targets = new();
    private readonly TextBlock _note = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly Button _follow = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _controls = new();
    private readonly Dictionary<LightEffect, RadioButton> _effects = [];
    private readonly List<Border> _swatches = [];
    private readonly CommitSlider _brightness, _speed;
    private readonly TextBlock _brightnessValue = new(), _speedValue = new();
    private readonly string _radioGroup = "case-lighting-" + Guid.NewGuid().ToString("N"); // radio groups are shared per window

    private State? _state;
    private LightTarget _chosen = LightTarget.All;
    private bool _useSelection;
    private IReadOnlyList<string> _selected = [], _selectedLit = [];
    private string _selectionKey = "", _targetsKey = "";

    public CaseLighting(Func<Func<State, IReadOnlyList<object>>, bool> send, IClock clock, Style chip, Style preset, Style panel)
    {
        _send = send;
        Style = panel;
        Padding = new Thickness(14, 12, 14, 6);
        Margin = new Thickness(0, 10, 0, 0);
        _follow.Style = preset;
        _note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var top = new WrapPanel();
        top.Children.Add(Label("Lighting for", new Thickness(0, 0, 12, 8)));
        top.Children.Add(_targets);
        var second = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_follow, Dock.Right);
        second.Children.Add(_follow);
        second.Children.Add(_note);

        var effects = new WrapPanel();
        foreach (var effect in Enum.GetValues<LightEffect>())
        {
            var button = new RadioButton { Style = chip, Content = DashboardWindow.EffectName(effect), GroupName = _radioGroup + "-effect" };
            var e = effect;
            button.Click += (_, _) => Change(l => l with { Effect = e });
            _effects[effect] = button;
            effects.Children.Add(button);
        }

        var colours = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var color in DashboardWindow.SwatchColors) colours.Children.Add(Swatch(color));
        var custom = new Button { Content = "Custom…", Style = preset };
        custom.Click += (_, _) => PickCustom();
        colours.Children.Add(custom);

        var sliders = new WrapPanel();
        var brightness = new Slider { Minimum = 0, Maximum = 100, Width = 180 };
        var speed = new Slider { Minimum = 1, Maximum = 4, Width = 140 };
        sliders.Children.Add(SliderRow("Brightness", brightness, _brightnessValue));
        sliders.Children.Add(SliderRow("Effect speed", speed, _speedValue));
        _brightness = new CommitSlider(brightness, clock, v => Change(l => l with { BrightnessPercent = v }));
        _brightness.Moving += v => _brightnessValue.Text = $"{v}%";
        _speed = new CommitSlider(speed, clock, v => Change(l => l with { Speed = v }));
        _speed.Moving += v => _speedValue.Text = DashboardWindow.SpeedName(v);

        _controls.Children.Add(effects);
        _controls.Children.Add(colours);
        _controls.Children.Add(sliders);

        var all = new StackPanel();
        all.Children.Add(top);
        all.Children.Add(second);
        all.Children.Add(_controls);
        Child = all;

        _follow.Click += (_, _) => Follow();
    }

    /// <summary>Shows the look of what is chosen. A new selection in the view becomes the target at once.</summary>
    public void Update(State state, IReadOnlyList<string> selected)
    {
        _state = state;
        _selected = [.. selected];
        var lit = TrayLighting.LitFans(state).ToHashSet(StringComparer.Ordinal);
        _selectedLit = [.. _selected.Where(lit.Contains)];
        var key = string.Join('|', _selected);
        if (key != _selectionKey)
        {
            _selectionKey = key;
            _useSelection = _selected.Count > 0;
            ForgetHolds();
        }
        Render();
    }

    private void Render()
    {
        if (_state is not { } s) return;
        if (!TrayLighting.IsAvailable(s, _chosen)) _chosen = LightTarget.All;
        RenderTargets(s);

        // A selection with no lights leaves nothing to set: the controls must not fall through to "All fans".
        var nothing = _useSelection && _selectedLit.Count == 0;
        _controls.IsEnabled = !nothing;
        var looks = _useSelection
            ? [.. _selectedLit.Select(k => TrayLighting.LookOf(s, k))]
            : new List<LightingSettings> { TrayLighting.View(s, _chosen).Look };
        var shown = looks.Count > 0 ? looks[0] : s.Lighting;

        foreach (var (effect, button) in _effects) button.IsChecked = !nothing && looks.All(l => l.Effect == effect);
        foreach (var swatch in _swatches)
        {
            var c = (Color)swatch.Tag;
            var on = !nothing && looks.All(l => l.Color == new Rgb(c.R, c.G, c.B));
            swatch.SetResourceReference(Border.BorderBrushProperty, on ? "Text" : "Line");
        }
        _brightness.ShowServiceValue(shown.BrightnessPercent);
        _brightnessValue.Text = $"{_brightness.Value}%";
        _speed.ShowServiceValue(shown.Speed);
        _speedValue.Text = DashboardWindow.SpeedName(_speed.Value);

        var own = _useSelection
            ? _selectedLit.Any(k => TrayLighting.View(s, LightTarget.Fan(k)).Own)
            : TrayLighting.View(s, _chosen).Own;
        _follow.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        _follow.Content = !_useSelection ? $"Use the {TrayLighting.FollowName(s, _chosen)} look"
            : _selectedLit.Count == 1 ? $"Use the {TrayLighting.FollowName(s, LightTarget.Fan(_selectedLit[0]))} look"
            : "Drop their own looks";
        _note.Text = Note(s, nothing);
    }

    private string Note(State s, bool nothing)
    {
        if (nothing) return "Gust cannot set lights on what is selected. Pick All fans or a group to change those.";
        if (_useSelection)
            return _selectedLit.Count < _selected.Count ? "A change here gives each selected fan with lights a look of its own."
                : "A change here gives what is selected a look of its own.";
        if (_chosen.Kind == LookSource.Group)
            return TrayLighting.View(s, _chosen).Own ? "The group's own look." : $"Follows {TrayLighting.AllFansName}. A change here gives the group a look of its own.";
        var overrides = s.GroupLighting.Count + s.FanLighting.Count;
        return overrides == 0 ? "Every lit fan shows this look. Click a fan to light it on its own."
            : $"{overrides} {(overrides == 1 ? "group or fan has" : "groups or fans have")} a look of their own. A change here sets every fan to this look.";
    }

    private void RenderTargets(State s)
    {
        var groups = TrayLighting.LitGroups(s).Select(g => (Target: g.Id, g.Name)).ToList();
        if (_chosen.Kind == LookSource.Group && groups.All(g => g.Target != _chosen.Key))
            groups.Add((_chosen.Key!, s.Groups.First(g => g.Id == _chosen.Key).Name)); // a chosen group whose fans are gone for now
        var picked = _selected.Count == 0 ? null : _selected.Count == 1 ? "Selected fan" : $"{_selected.Count} selected fans";
        var key = $"{string.Join('|', groups.Select(g => g.Target + ":" + g.Name))}|{picked}|{_useSelection}|{_chosen.Kind}:{_chosen.Key}";
        if (key == _targetsKey) return;
        _targetsKey = key;
        _targets.Children.Clear();
        void Add(string name, bool on, Action pick)
        {
            var button = new RadioButton { Style = _effects.Values.First().Style, Content = name, GroupName = _radioGroup + "-target", IsChecked = on };
            button.Click += (_, _) => { pick(); ForgetHolds(); Render(); };
            _targets.Children.Add(button);
        }
        Add(TrayLighting.AllFansName, !_useSelection && _chosen == LightTarget.All, () => { _useSelection = false; _chosen = LightTarget.All; });
        foreach (var (id, name) in groups)
            Add(name, !_useSelection && _chosen == LightTarget.Group(id), () => { _useSelection = false; _chosen = LightTarget.Group(id); });
        if (picked is not null) Add(picked, _useSelection, () => _useSelection = true);
    }

    /// <summary>A slider's hold after a send is for the old target's value: a new target's look shows at once.</summary>
    private void ForgetHolds()
    {
        _brightness.ForgetHold();
        _speed.ForgetHold();
    }

    private void Change(Func<LightingSettings, LightingSettings> change)
    {
        if (_useSelection)
        {
            var keys = _selectedLit;
            if (keys.Count > 0) _send(s => TrayCommands.LightingForFans(s, keys, change));
            return;
        }
        var target = _chosen;
        _send(s => TrayCommands.LightingFor(s, target, change(TrayLighting.View(s, target).Look)));
    }

    private void Follow()
    {
        var targets = _useSelection ? [.. _selectedLit.Select(LightTarget.Fan)] : new List<LightTarget> { _chosen };
        _send(s => [.. targets.SelectMany(t => TrayCommands.FollowLook(s, t))]);
    }

    private void PickCustom()
    {
        if (_state is not { } s) return;
        var now = _useSelection && _selectedLit.Count > 0 ? TrayLighting.LookOf(s, _selectedLit[0]).Color : TrayLighting.View(s, _chosen).Look.Color;
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(now.R, now.G, now.B) };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        var picked = dialog.Color;
        Change(l => l with { Color = new Rgb(picked.R, picked.G, picked.B) });
    }

    private Border Swatch(Color color)
    {
        var dot = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 0, 8, 4), BorderThickness = new Thickness(2),
            Background = Palette.Brush(color), BorderBrush = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand, Tag = color,
            ToolTip = $"#{color.R:X2}{color.G:X2}{color.B:X2}",
        };
        // A click is a press and a release on the same swatch.
        dot.MouseLeftButtonDown += (_, e) => { dot.CaptureMouse(); e.Handled = true; };
        dot.MouseLeftButtonUp += (_, e) =>
        {
            var inside = dot.IsMouseCaptured && new Rect(dot.RenderSize).Contains(e.GetPosition(dot));
            dot.ReleaseMouseCapture();
            if (inside) Change(l => l with { Color = new Rgb(color.R, color.G, color.B) });
        };
        _swatches.Add(dot);
        return dot;
    }

    private static TextBlock Label(string text, Thickness margin)
    {
        var label = new TextBlock { Text = text, FontSize = 13, Margin = margin, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return label;
    }

    private static StackPanel SliderRow(string name, Slider slider, TextBlock value)
    {
        value.FontSize = 13;
        value.Width = 56;
        value.TextAlignment = TextAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        value.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 24, 6) };
        row.Children.Add(Label(name, new Thickness(0, 0, 10, 0)));
        row.Children.Add(slider);
        row.Children.Add(value);
        return row;
    }
}
