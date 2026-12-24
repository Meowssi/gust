using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Gust.Core.Cases;
using Gust.Core.Control;
using Gust.Core.Ipc;
using Gust.Core.Settings;
using Gust.Core.Tray;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Cursors = System.Windows.Input.Cursors;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace Gust.Tray.Ui;

/// <summary>
/// The 3D case view (spec §10 and the AI case spec): the picture (<see cref="CaseStage"/>) beside the case choice and the fan list.
/// It is created only when the user opens it and dropped when closed. Drag the picture to turn the case, scroll to zoom. A click on a
/// fan selects it and opens its detail panel; Ctrl+click selects several. With one fan selected, a click on an empty position puts that
/// fan there. A fan can also be dragged from the list onto a position. Only fans Gust detects are drawn. Graphics card fans are part
/// of the card. The view sends only case, slot and lighting commands and the main page's own speed commands (see
/// <see cref="CaseSpeed"/>); the service applies every floor and fail-safe to them as usual.
/// </summary>
internal sealed partial class CaseView : Grid
{
    private const double MinPictureHeight = 300, MinStripHeight = 110; // the hint line counts with the picture

    private readonly Func<Func<State, IReadOnlyList<object>>, bool> _send;
    private readonly Action _buildWithAi;
    private readonly CaseStage _stage = new();
    private readonly CaseLighting? _lighting;
    private readonly CaseSpeed? _speed;
    private readonly TextBlock _hint = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8, 4, 0) };
    private readonly StackPanel _side = new() { Margin = new Thickness(0, 0, 14, 0) }; // room for the scroll bar, which would cover the right edge
    private readonly StackPanel _detail = new();
    private readonly Border _detailBox = new() { Margin = new Thickness(0, 18, 0, 0), Padding = new Thickness(12), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly DispatcherTimer _animate = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };

    private State? _state;
    private IReadOnlyList<CaseFan> _fans = [];
    private string _sceneKey = "", _sideKey = "";
    private readonly List<string> _selected = []; // fan keys, in the order they were picked
    private string? _hovered;
    private bool _lookingBehind;
    private Window? _hooked;
    private string _detailKey = "";
    private bool _updating;
    private System.Windows.Point _listDown;

    /// <param name="lightingClock">Given: the view has its speed and lighting strips (the dashboard's has, the setup wizard's has not).</param>
    public CaseView(Func<Func<State, IReadOnlyList<object>>, bool> send, Action buildWithAi, Gust.Core.Time.IClock? lightingClock = null, ResourceDictionary? resources = null)
    {
        _send = send;
        _buildWithAi = buildWithAi;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(334) });

        // The hint sits under the picture, not over it: nothing of Gust can be drawn on top of the engine's window.
        var picture = new Grid();
        picture.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        picture.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        picture.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        picture.Children.Add(_stage);
        if (lightingClock is not null && resources is not null)
        {
            // The styles come from the window's resources: this view is not in its tree yet.
            var (chip, preset, panel) = ((Style)resources["Chip"], (Style)resources["Preset"], (Style)resources["PanelBorder"]);
            _speed = new CaseSpeed(send, lightingClock, chip, preset, panel);
            _lighting = new CaseLighting(send, lightingClock, chip, preset, panel);
            var controls = new StackPanel();
            controls.Children.Add(_speed);
            controls.Children.Add(_lighting);
            // In a short window the strip scrolls, so that it never squeezes the picture away.
            var strip = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Content = controls };
            SizeChanged += (_, e) => strip.MaxHeight = Math.Max(MinStripHeight, e.NewSize.Height - MinPictureHeight);
            SetRow(strip, 2);
            picture.Children.Add(strip);
        }
        SetRow(_hint, 1);
        picture.Children.Add(_hint);
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        SetColumn(picture, 0);
        Children.Add(picture);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(16, 0, 0, 0), Focusable = false, Content = _side };
        SetColumn(scroll, 1);
        Children.Add(scroll);

        _detailBox.Child = _detail;
        _detailBox.SetResourceReference(Border.BorderBrushProperty, "Line");
        _detailBox.SetResourceReference(Border.BackgroundProperty, "Control");
        _stage.Clicked += Click;
        _stage.Hovered += slot => { _hovered = slot; ShowHint(); };
        _stage.Dropped += (slot, fan) => { if (slot != CaseScenes.CardId && !CaseFans.OnCard(fan) && _fans.Any(f => f.Key == fan)) PlaceFan(fan, slot); };
        _animate.Tick += (_, _) => Colour();

        IsVisibleChanged += (_, _) => UpdateRunning();
        Loaded += (_, _) =>
        {
            _hooked = Window.GetWindow(this);
            if (_hooked is not null) { _hooked.StateChanged += OnWindowState; _hooked.Closed += OnWindowClosed; }
            UpdateRunning();
        };
        // The window is kept from Loaded: after removal from the tree GetWindow returns null, and the handler would stay on the long-lived window.
        Unloaded += (_, _) => Unhook();
    }

    /// <summary>The picture, for the snapshot.</summary>
    internal CaseStage Stage => _stage;

    /// <summary>Selects these fans, as clicks would.</summary>
    public void Select(params string[] fanKeys)
    {
        _selected.Clear();
        _selected.AddRange(fanKeys);
        Refresh(force: true);
    }

    /// <summary>A plain click selects just these; with Ctrl they are added, or taken away when all are already selected.</summary>
    private void Pick(IReadOnlyList<string> keys, bool ctrl)
    {
        if (!ctrl) { Select([.. keys]); return; }
        var have = keys.Count > 0 && keys.All(_selected.Contains);
        _selected.RemoveAll(keys.Contains);
        if (!have) _selected.AddRange(keys);
        Refresh(force: true);
    }

    public void Update(State state)
    {
        _state = state;
        IsEnabled = true;
        Refresh(force: false);
    }

    /// <summary>The service is gone: the last speeds are not live, so the fans stop turning and nothing can be changed until the next state.</summary>
    public void OnDisconnected()
    {
        if (_state is null) return;
        _state = null;
        IsEnabled = false;
        _hint.Text = "Not connected to the Gust service. This is the last thing it said.";
        UpdateRunning();
    }

    // ---- Running only while on screen ----

    private void OnWindowState(object? sender, EventArgs e) => UpdateRunning();

    private void OnWindowClosed(object? sender, EventArgs e) => _stage.Dispose();

    private void Unhook()
    {
        if (_hooked is not null) { _hooked.StateChanged -= OnWindowState; _hooked.Closed -= OnWindowClosed; }
        _hooked = null;
        _animate.Stop();
    }

    private bool OnScreen => IsVisible && IsLoaded && Window.GetWindow(this) is { WindowState: not WindowState.Minimized };

    private void UpdateRunning()
    {
        var moving = OnScreen && _state is not null && SystemParameters.ClientAreaAnimation;
        _stage.SetRunning(moving);
        // Colours are re-sent between states only while a look moves.
        if (moving && _state is { } s && CaseColours.AnyAnimated(s)) _animate.Start(); else _animate.Stop();
    }

    // ---- Picture ----

    private void Refresh(bool force)
    {
        if (_state is not { } s) return;
        _fans = CaseFans.List(s);
        // A selected fan whose controller drops out for a moment stays selected: forgetting it would move the lighting strip to
        // "All fans" by itself, and the next colour would go to every fan.

        var described = s.Case?.Design is { } design ? CaseDesignRules.Serialize(design) : "";
        var sceneKey = $"{s.Case?.CaseId}|{s.Case?.Template}|{s.Case?.Radiator}|{s.Case?.BothSides}|{described}|{string.Join(',', _fans.Select(f => f.Key + "=" + f.Slot))}|{string.Join(',', _selected)}";
        if (force || sceneKey != _sceneKey)
        {
            _sceneKey = sceneKey;
            var background = ThemeBackground();
            var colour = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(background);
            _stage.Backdrop = System.Drawing.Color.FromArgb(colour.R, colour.G, colour.B);
            _stage.Show(CaseScenes.Build(s.Case, [.. _fans.Select(f => f.Key)], _selected, background));
        }
        var sideKey = $"{sceneKey}|{string.Join(',', _fans.Select(f => f.Name))}";
        if (force || sideKey != _sideKey)
        {
            _sideKey = sideKey;
            BuildSide(s);
        }
        Colour();
        UpdateRunning();
        BuildDetail(s);
        _speed?.Update(s, _selected);
        _lighting?.Update(s, _selected);
        ShowHint();
    }

    private string ThemeBackground() =>
        TryFindResource("Stage") is System.Windows.Media.SolidColorBrush { Color: var c } ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : "#2b2b2e";

    private void Colour()
    {
        if (_state is { } s) _stage.Colour(CaseScenes.Fans(s, _clock.Elapsed, SystemParameters.ClientAreaAnimation));
    }

    // ---- Mouse ----

    /// <summary>
    /// A click on a fan (or the graphics card) selects it; Ctrl+click adds or removes. A click on an empty position puts the one
    /// selected fan there (moving it out of its old one). Clicking nothing clears the selection.
    /// </summary>
    private void Click(string? slotId, bool ctrl)
    {
        if (slotId == CaseScenes.CardId)
        {
            Pick([.. _fans.Where(f => CaseFans.OnCard(f.Key)).Select(f => f.Key)], ctrl);
            return;
        }
        if (slotId is null || _state?.Case is not { } setup)
        {
            if (!ctrl) Select();
            return;
        }
        if (CaseSetupRules.FansBySlot(setup).TryGetValue(slotId, out var occupant) && _fans.Any(f => f.Key == occupant))
        {
            Pick([occupant], ctrl);
            return;
        }
        if (Movable() is { } one) PlaceFan(one, slotId);
    }

    /// <summary>The selected fan a click on an empty position would move: the only one selected, present, and not on the card.</summary>
    private string? Movable() => _selected is [var one] && !CaseFans.OnCard(one) && _fans.Any(f => f.Key == one) ? one : null;

    private void PlaceFan(string fanKey, string slotId)
    {
        _selected.Clear();
        _selected.Add(fanKey);
        if (!_send(s => TrayCommands.PlaceFan(s, fanKey, slotId))) Refresh(force: true);
    }

    /// <summary>
    /// Sends a choice made in a list, once the list has closed (the service may need to ask first). When nothing was sent, the side
    /// panel is rebuilt so the list shows what is really in use.
    /// </summary>
    private void SendOrPutBack(Func<State, IReadOnlyList<object>> build) =>
        Dispatcher.BeginInvoke(() => { if (!_send(build)) Refresh(force: true); });

    private void ShowHint()
    {
        if (_state?.Case is not { } setup)
        {
            _hint.Text = "Pick your case on the right, then put each fan in its place.";
            return;
        }
        if (_hovered == CaseScenes.CardId)
        {
            _hint.Text = _fans.Any(f => CaseFans.OnCard(f.Key)) ? "Graphics card: click to select its fans" : "Graphics card: Gust reads no fan on it";
            return;
        }
        if (_hovered is { } id && CaseSetupRules.SlotsOf(setup).FirstOrDefault(x => x.Id == id) is { } slot)
        {
            var occupant = CaseSetupRules.FansBySlot(setup).GetValueOrDefault(id);
            var fan = occupant is null ? null : _fans.FirstOrDefault(f => f.Key == occupant);
            var canPlace = Movable() is not null;
            _hint.Text = fan is null ? $"{slot.Label}: empty" + (canPlace ? ". Click to put the selected fan here" : "") : $"{slot.Label}: {fan.Name}";
            return;
        }
        _hint.Text = "Drag to turn the case, scroll to zoom. Click a fan to select it, Ctrl+click for several. With one selected, click an empty position to move it there.";
    }

    // ---- Side panel ----

    private Style? Res(string key) => TryFindResource(key) as Style;

    private TextBlock Text(string text, string style = "Note", double size = 12.5, Thickness? margin = null, bool bright = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(0) };
        if (Res(style) is { } st && style != "Note") t.Style = st;
        else t.SetResourceReference(TextBlock.ForegroundProperty, bright ? "Text" : "Muted");
        if (bright) t.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        return t;
    }

    private void BuildSide(State s)
    {
        _side.Children.Clear();
        _side.Children.Add(Text("Your case", "Heading", 17));

        var cases = new ComboBox { Style = Res("Picker"), Margin = new Thickness(0, 10, 0, 0), Height = 34 };
        // The line on show is the case in use; the built-in ones wait behind "Presets".
        var current = s.Case is not { } cs ? new CasePicker.Choice("", "", "Pick your case…")
            : cs.CaseId == CaseTemplates.DesignCaseId ? new CasePicker.Choice(cs.CaseId, cs.Template, "AI model: " + CaseSetupRules.Model(cs).Name)
            : CasePicker.Presets.FirstOrDefault(x => x.Id == cs.CaseId && x.Template == cs.Template)
                ?? new CasePicker.Choice(cs.CaseId, cs.Template, CaseSetupRules.Model(cs).Name);
        _updating = true;
        CasePicker.Fill(cases, current);
        _updating = false;
        cases.SelectionChanged += (_, e) =>
        {
            if (_updating || CasePicker.IsPutBack(e) || cases.SelectedItem is not ComboBoxItem { Tag: CasePicker.Choice it }) return;
            if (it.Id.Length == 0 || it.Id == CaseTemplates.DesignCaseId) return; // "Pick your case…", or the model already in use
            SendOrPutBack(st => TrayCommands.Case(st, it.Id, it.Template, ""));
        };
        _side.Children.Add(cases);
        var buildAi = new Button { Content = "Build my case with AI…", Style = Res("Preset"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        buildAi.Click += (_, _) => _buildWithAi();
        _side.Children.Add(buildAi);

        if (s.Case is { Design: { } design } described)
        {
            // The model's radiator spot is a guess, so it can be moved to any face that has room for it.
            if (design.Radiator is not null)
            {
                var faces = CaseDesignRules.RadiatorFaces(design).ToList();
                _side.Children.Add(RadiatorPicker(faces, design.Radiator.Face, TrayCommands.RadiatorFace));
            }
            var radiatorText = design.Radiator is { } r ? $" {r.LengthMm} mm radiator." : "";
            _side.Children.Add(Text($"{CaseSetupRules.SlotsOf(described).Count} fan slots.{radiatorText}", margin: new Thickness(0, 6, 0, 0)));
        }
        else if (s.Case is { } setup)
        {
            var model = CaseSetupRules.Model(setup);
            var faces = new List<string> { "" };
            faces.AddRange(model.RadiatorFaces);
            _side.Children.Add(RadiatorPicker(faces, setup.Radiator, (st, face) => TrayCommands.Case(st, setup.CaseId, setup.Template, face)));
            var count = CaseSetupRules.SlotsOf(setup).Count;
            _side.Children.Add(Text(model.Exact || model.Id == CaseTemplates.CustomCaseId ? $"{count} fan slots."
                : $"{count} fan slots (close to the maker's, not exact; pick a template if it is wrong).", margin: new Thickness(0, 6, 0, 0)));
        }

        AddRadiatorSides(s);

        _side.Children.Add(Text("Fans", "Heading", 17, new Thickness(0, 22, 0, 0)));
        _side.Children.Add(Text("Drag a fan onto a slot, or pick a fan and click the slot. Ctrl+click picks several.", margin: new Thickness(0, 4, 0, 6)));
        if (s.Case is null)
            _side.Children.Add(Text("Pick your case above, then “Place fans for me” fills its slots.", bright: true, margin: new Thickness(0, 2, 0, 10)));
        else if (TrayCommands.PlaceAll(s).Count > 0)
        {
            // One click instead of placing each fan by hand: every unplaced case fan goes into a free slot, and any can be dragged after.
            var place = new Button { Content = "Place fans for me", Style = Res("Primary"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 10) };
            place.Click += (_, _) => _send(st => TrayCommands.PlaceAll(st));
            _side.Children.Add(place);
        }
        AddFanHelp(s);
        AddNoRoomNote(s);
        var slotLabels = s.Case is { } c2 ? CaseSetupRules.SlotsOf(c2).ToDictionary(x => x.Id, x => x.Label, StringComparer.Ordinal) : [];
        foreach (var fan in _fans.OrderBy(f => f.Slot is null && !CaseFans.OnCard(f.Key) ? 0 : 1))
            _side.Children.Add(FanChip(fan, fan.Slot is { } sl && slotLabels.TryGetValue(sl, out var lb) ? lb : null));
        if (_fans.Count == 0) _side.Children.Add(Text("No fans found yet."));
        _side.Children.Add(_detailBox);
    }

    private ComboBox RadiatorPicker(IReadOnlyList<string> faces, string current, Func<State, string, IReadOnlyList<object>> commands)
    {
        var picker = new ComboBox { Style = Res("Picker"), Margin = new Thickness(0, 8, 0, 0), Height = 34 };
        foreach (var f in faces) picker.Items.Add(f.Length == 0 ? "No radiator" : $"Radiator: {f}");
        _updating = true;
        picker.SelectedIndex = Math.Max(0, faces.ToList().IndexOf(current));
        _updating = false;
        picker.SelectionChanged += (_, _) =>
        {
            if (_updating || picker.SelectedIndex < 0) return;
            var face = faces[picker.SelectedIndex];
            ShowTheFront(); // "behind the radiator" is about to be somewhere else
            SendOrPutBack(st => commands(st, face));
        };
        return picker;
    }

    /// <summary>With a radiator: the switch for fans on both sides, and a button that turns the case to see the back ones.</summary>
    private void AddRadiatorSides(State s)
    {
        if (s.Case is not { Radiator.Length: > 0 } setup) { ShowTheFront(); return; }
        var both = new System.Windows.Controls.CheckBox { Style = Res("Switch"), Content = "Fans on both sides of the radiator", IsChecked = setup.BothSides, Margin = new Thickness(0, 12, 0, 0) };
        both.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "Text");
        both.Click += (_, _) =>
        {
            var on = both.IsChecked == true;
            if (!_send(st => TrayCommands.RadiatorSides(st, on))) both.IsChecked = !on;
        };
        _side.Children.Add(both);
        if (!setup.BothSides) { ShowTheFront(); return; }
        var turn = new Button { Content = _lookingBehind ? "Show the front" : "Show the back of the radiator", Style = Res("Preset"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        turn.Click += (_, _) =>
        {
            _lookingBehind = !_lookingBehind;
            var (yaw, pitch) = _lookingBehind ? Behind(setup.Radiator) : (0.38, 0.22);
            _stage.Look(yaw, pitch);
            turn.Content = _lookingBehind ? "Show the front" : "Show the back of the radiator";
        };
        _side.Children.Add(turn);
    }

    /// <summary>Turns the camera back when there is no longer anything to see behind the radiator.</summary>
    private void ShowTheFront()
    {
        if (!_lookingBehind) return;
        _lookingBehind = false;
        _stage.Look(0.38, 0.22);
    }

    /// <summary>The camera's turn and height (radians) that looks at a radiator on that face from outside it.</summary>
    internal static (double Yaw, double Pitch) Behind(string face) => face switch
    {
        "top" => (0.38, 1.2),
        "bottom" => (0.38, -0.42),
        "front" => (1.9, 0.22),
        "rear" => (-1.9, 0.22),
        _ => (Math.PI - 0.38, 0.22),
    };

    /// <summary>Says why "Place fans for me" is not there when case fans are left over.</summary>
    private void AddNoRoomNote(State s)
    {
        if (s.Case is not { } setup) return;
        var left = _fans.Count(f => f.Slot is null && TrayCommands.IsCaseFan(f));
        if (left == 0 || TrayCommands.PlaceAll(s).Count > 0) return;
        var hint = !setup.BothSides && setup.Radiator.Length > 0 ? " Fans on both sides of the radiator? Switch that on above." : "";
        _side.Children.Add(Text($"{(left == 1 ? "1 fan has" : $"{left} fans have")} no free position.{hint}", bright: true, margin: new Thickness(0, 2, 0, 10)));
    }

    private Border FanChip(CaseFan fan, string? slotLabel)
    {
        var selected = _selected.Contains(fan.Key);
        var onCard = CaseFans.OnCard(fan.Key);
        var row = new DockPanel();
        var name = new TextBlock { Text = fan.Name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        var where = new TextBlock { Text = slotLabel ?? (onCard ? "on the graphics card" : "not placed"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        // "not placed" stands out only on a fan that belongs in a slot; a CPU or pump fan has no case slot.
        where.SetResourceReference(TextBlock.ForegroundProperty, slotLabel is null && TrayCommands.IsCaseFan(fan) ? "Warm" : "Muted");
        DockPanel.SetDock(where, Dock.Right);
        row.Children.Add(where);
        row.Children.Add(name);
        var chip = new Border { Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 4), BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Child = row, Tag = fan.Key, Focusable = true };
        chip.SetResourceReference(FocusVisualStyleProperty, "FocusRing");
        chip.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            Pick([fan.Key], Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            // Picking builds the list again: the keyboard stays on the same fan.
            _side.Children.OfType<Border>().FirstOrDefault(b => b.Tag as string == fan.Key)?.Focus();
        };
        chip.SetResourceReference(Border.BackgroundProperty, selected ? "IceSoft" : "Raised");
        chip.SetResourceReference(Border.BorderBrushProperty, selected ? "Ice" : "Line");
        // The outline lights up under the mouse, so a row reads as something to click.
        chip.MouseEnter += (_, _) => chip.SetResourceReference(Border.BorderBrushProperty, "Ice");
        chip.MouseLeave += (_, _) => chip.SetResourceReference(Border.BorderBrushProperty, selected ? "Ice" : "Line");
        // The press must not rebuild the list (that would remove the chip before a drag could start): a click selects on release,
        // and moving the mouse with the button down starts the drag.
        var pressed = false;
        chip.MouseLeftButtonDown += (_, e) => { _listDown = e.GetPosition(chip); pressed = true; };
        chip.MouseLeftButtonUp += (_, _) =>
        {
            if (!pressed) return;
            pressed = false;
            Pick([fan.Key], Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        };
        chip.MouseLeave += (_, _) => pressed = pressed && Mouse.LeftButton == MouseButtonState.Pressed;
        chip.MouseMove += (_, e) =>
        {
            if (onCard || !pressed || e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(chip) - _listDown).Length < 6) return;
            pressed = false;
            DragDrop.DoDragDrop(chip, new DataObject(DataFormats.UnicodeText, CaseStage.DragPrefix + fan.Key), DragDropEffects.Move);
        };
        return chip;
    }

    private void BuildDetail(State s)
    {
        var picked = _selected.Select(k => _fans.FirstOrDefault(f => f.Key == k)).OfType<CaseFan>().ToList();
        if (picked.Count > 1) { BuildSeveral(picked); return; }
        var fan = picked.FirstOrDefault();
        var lines = new List<string>();
        if (fan is not null)
        {
            var group = s.Groups.FirstOrDefault(g => g.Name == fan.GroupName);
            lines.Add($"Source: {fan.Source}");
            lines.Add(fan.Stalled ? "Stalled" : fan.Rpm is { } rpm ? $"Speed: {rpm.ToString("N0", CultureInfo.CurrentCulture)} rpm" + (fan.ReportedPercent is { } pc ? $" ({pc}%)" : "") : "Speed: no reading");
            lines.Add($"Group: {fan.GroupName}");
            lines.Add(fan.Controlled ? $"Gust controls it (target {fan.TargetPercent}%)" : "Left alone: its own hardware control runs it");
            if (group is not null) lines.Add("Curve: " + CurveText(group));
            lines.Add(fan.HasLights ? CaseColours.LightingLine(s, fan.Key) : "No lights");
        }
        // Rebuilt only when the text changes, so a press on "Take out" is not lost to the once-a-second refresh.
        var key = fan is null ? "" : fan.Key + "|" + fan.Name + "|" + fan.Slot + "|" + string.Join(";", lines);
        if (key == _detailKey && _detail.Children.Count > 0) return;
        _detailKey = key;
        _detail.Children.Clear();
        if (fan is null)
        {
            _detail.Children.Add(Text("Click a fan to see its speed, group and colour."));
            return;
        }
        _detail.Children.Add(Text(fan.Name, "Heading", 16));
        foreach (var l in lines) _detail.Children.Add(Text(l, bright: true, margin: new Thickness(0, 4, 0, 0)));
        if (fan.Slot is not null)
        {
            var take = new Button { Content = "Take out of its slot", Style = Res("Preset"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
            take.Click += (_, _) => _send(st => TrayCommands.PlaceFan(st, fan.Key, ""));
            _detail.Children.Add(take);
        }
    }

    private void BuildSeveral(IReadOnlyList<CaseFan> picked)
    {
        var key = "several|" + string.Join(";", picked.Select(f => f.Key + "=" + f.Name + "@" + f.Slot));
        if (key == _detailKey && _detail.Children.Count > 0) return;
        _detailKey = key;
        _detail.Children.Clear();
        _detail.Children.Add(Text($"{picked.Count} fans selected", "Heading", 16));
        foreach (var f in picked) _detail.Children.Add(Text(f.Name, bright: true, margin: new Thickness(0, 4, 0, 0)));
        var placed = picked.Where(f => f.Slot is not null).Select(f => f.Key).ToList();
        if (placed.Count == 0) return;
        var take = new Button { Content = "Take them out of their slots", Style = Res("Preset"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        take.Click += (_, _) => _send(st => [.. placed.SelectMany(k => TrayCommands.PlaceFan(st, k, ""))]);
        _detail.Children.Add(take);
    }

    private static string CurveText(GroupState g) => g.Mode switch
    {
        FanMode.Manual => $"manual {g.ManualSpeed}%",
        FanMode.Auto => "follows the " + CaseSpeed.Following(g.Input) + ", " + string.Join(", ", g.Curve.Select(p => $"{p.TempC}° → {p.SpeedPercent}%")),
        _ => "max",
    };
}
