using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Logging;
using Gust.Core.Safety;
using Gust.Core.Settings;
using Gust.Core.Telemetry;
using Gust.Core.Time;
using Gust.Core.Tray;
using Gust.Install;
using Gust.Update;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using LightEffect = Gust.Core.Lighting.Effect;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Icon = System.Drawing.Icon;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using Size = System.Windows.Size;

namespace Gust.Tray.Ui;

/// <summary>
/// The tray's window, with a sidebar: Overview (temperatures, the fan mode and speed or the Auto curve, the fan groups,
/// lighting and a history graph, live 5 minutes up to 24 hours), Fans (every fan as a live rotor), Lighting, the 3D view
/// (AI build) and Settings, in the theme the user picked. It only shows
/// what the service sends and sends commands built by <see cref="TrayCommands"/>; closing it closes the window
/// (the tray keeps running).
/// </summary>
internal sealed partial class DashboardWindow : Window
{
    private static readonly TimeSpan GraphAppendEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RefusedShownFor = TimeSpan.FromSeconds(10);
    private readonly Func<IReadOnlyList<object>, bool> _send;
    private readonly Action _requestHistory;
    private readonly FileLog _log;
    private readonly IClock _clock;
    private readonly CommitSlider _all;
    private readonly CommitSlider _brightness;
    private readonly CommitSlider _speed;
    private readonly Dictionary<string, ControllerRow> _rows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GroupSection> _groupSections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BoardFanLine> _boardLines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BoardFanLine> _gpuLines = new(StringComparer.Ordinal);
    private string _gpuLayout = "";
    private string _boardLayout = "";
    private string _fanAppLayout = "";
    private string _menuAppLayout = "";
    private string _hiddenApps = ""; // the fighting apps when "Hide" was pressed; the banner returns when that set changes
    private bool _showEmptyHeaders;
    private string? _refused;
    private readonly System.Windows.Threading.DispatcherTimer _refusedTimer = new() { Interval = RefusedShownFor };
    private readonly Dictionary<string, RadioButton> _curveGroupChips = new(StringComparer.Ordinal);
    private readonly Dictionary<GroupInput, RadioButton> _inputChips = [];
    private string _curveGroup = GustSettings.CaseId;
    private string _curveChoicesKey = "";
    private readonly Dictionary<LightEffect, RadioButton> _effectChips = [];
    private readonly List<Button> _swatches = [];
    private LightTarget _lightTarget = LightTarget.All;
    private string _lightTargetsLayout = "";
    private readonly Dictionary<LightTarget, RadioButton> _lightTargetChips = [];
    private readonly TrayHistory _history = new();
    private readonly LiveHistory _live = new();
    private readonly ChartColumns _columns = new();
    private ChartChoice _choice = ChartChoice.Default;
    private string _seriesLayout = "";
    private readonly Dictionary<ChartRange, RadioButton> _rangeButtons = [];
    private readonly Dictionary<ThemeName, RadioButton> _themeButtons = [];
    private ChartRange _range = ChartRange.Live;
    private ThemeName _theme = ThemeChoice.Default;
    private readonly Stopwatch _frame = new();
    private string _layout = "";
    private TimeSpan? _lastGraphAppend;
    private State? _state;
    private bool _canSend;
    private bool _connected;
    private bool _versionMismatch;
    private RescueStatus _rescue = RescueStatus.Idle;
    private bool _updating;
    private TimeSpan? _stateStreamStart; // when the first state after (re)connecting arrived: the board search time counts from here
    private bool _curveDirty;
    private readonly string _curveHelp;
    private bool _spinning;

    public DashboardWindow(Func<IReadOnlyList<object>, bool> send, Action requestHistory, FileLog log, IClock clock, Icon icon)
    {
        _send = send;
        _requestHistory = requestHistory;
        _log = log;
        _clock = clock;
        InitializeComponent();
        ElementHost.EnableModelessKeyboardInterop(this); // keyboard input works inside the WinForms tray's message loop
        Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        _theme = Themes.Load();
        ApplyTheme(_theme);
        if (ChartRanges.TryParse(Themes.LoadPreference("ChartRange"), out var savedRange)) _range = savedRange;
        _choice = ChartChoice.Parse(Themes.LoadPreference("ChartCpu"), Themes.LoadPreference("ChartGpu"), Themes.LoadPreference("ChartReadings"));
        BuildThemeOptions();
        BuildRangePicker();
        SetUpShell();
        BoardTitle.Text = TrayText.BoardSectionTitle;
        GpuTitle.Text = TrayText.GpuSectionTitle;
        _refusedTimer.Tick += (_, _) => ClearRefused();

        _all = new CommitSlider(AllSlider, clock, v => SendIfState(s => TrayCommands.AllManual(s, v)));
        _all.Moving += v => ManualValue.Text = v.ToString(CultureInfo.CurrentCulture);
        _brightness = new CommitSlider(BrightnessSlider, clock, v => SendLighting(l => l with { BrightnessPercent = v }));
        _brightness.Moving += v => BrightnessValue.Text = $"{v}%";
        _speed = new CommitSlider(SpeedSlider, clock, v => SendLighting(l => l with { Speed = v }));
        _speed.Moving += v => SpeedValue.Text = SpeedName(v);

        ModeManual.Click += (_, _) => SendIfState(s => TrayCommands.Mode(s, FanMode.Manual));
        ModeAuto.Click += (_, _) => SendIfState(s => TrayCommands.Mode(s, FanMode.Auto));
        ModeMax.Click += (_, _) => SendIfState(s => TrayCommands.MaxNowSwitch(s, true));
        PresetQuiet.Click += (_, _) => SendIfState(s => TrayCommands.AllManual(s, 40));
        PresetNormal.Click += (_, _) => SendIfState(s => TrayCommands.AllManual(s, 70));
        PresetFull.Click += (_, _) => SendIfState(s => TrayCommands.AllManual(s, 100));

        Curve.Edited += OnCurveEdited;
        CurveApply.Click += (_, _) => ApplyCurve();
        _curveHelp = CurveMessage.Text;
        CurveReset.Click += (_, _) => { _curveDirty = false; ShowCurveHelp(); Render(); };
        foreach (var input in Enum.GetValues<GroupInput>())
        {
            var chip = new RadioButton { Style = (Style)FindResource("Chip"), Content = GroupView.InputText(input), GroupName = "curveinput" };
            var i = input;
            chip.Click += (_, _) => SendIfState(s => TrayCommands.GroupInput(s, _curveGroup, i));
            _inputChips[input] = chip;
            CurveInputs.Children.Add(chip);
        }

        foreach (var effect in Enum.GetValues<LightEffect>())
        {
            var chip = new RadioButton { Style = (Style)FindResource("Chip"), Content = EffectName(effect), GroupName = "effect" };
            var e = effect;
            chip.Click += (_, _) => SendLighting(l => l with { Effect = e });
            _effectChips[effect] = chip;
            Effects.Children.Add(chip);
        }
        foreach (var choice in ColourDot.Choices)
        {
            var c = choice.Color;
            var dot = ColourDot.Make(choice, 30, new Thickness(0, 0, 10, 0), () => SendLighting(l => l with { Color = new Rgb(c.R, c.G, c.B) }));
            _swatches.Add(dot);
            Swatches.Children.Add(dot);
        }
        var custom = new Button { Style = (Style)FindResource("Preset"), Content = "Custom…", VerticalAlignment = VerticalAlignment.Center };
        custom.SetResourceReference(ForegroundProperty, "Text");
        custom.Click += (_, _) => PickCustomColour();
        Swatches.Children.Add(custom);
        LightFollowButton.Click += (_, _) => SendIfState(s => TrayCommands.FollowLook(s, _lightTarget));

        Startup.IsChecked = StartupEntry.IsOn();
        Startup.Click += (_, _) => ToggleStartup();
        OpenLog.Click += (_, _) => OpenServiceLog();
        SetUpCaseView(); // the 3D view: AI build only
        RunWizard.Click += (_, _) => OpenWizard();
        MenuWizard.Click += (_, _) => OpenWizard();
        BoardEmptyToggle.Click += (_, _) => { _showEmptyHeaders = !_showEmptyHeaders; _boardLayout = ""; Render(); };
        BoardGiveBack.Click += (_, _) => SendIfState(TrayCommands.GiveBackEmpty);
        OpenTempLog.Click += (_, _) => OpenTemperatureLog();
#if GUST_AI
        VersionText.Text = $"Gust AI {Gust.Core.BuildInfo.Version}";
#else
        VersionText.Text = $"Gust {Gust.Core.BuildInfo.Version}";
#endif
        SetUpUpdates();
        MinimiseButton.Click += (_, _) => WindowState = WindowState.Minimized;
        CloseButton.Click += (_, _) => Close();
        // Keep the window buttons on screen: never bigger than the primary work area.
        var work = SystemParameters.WorkArea;
        if (Height > work.Height - 16) Height = Math.Max(MinHeight, work.Height - 16);
        if (Width > work.Width - 16) Width = Math.Max(MinWidth, work.Width - 16);
        ShowSection(Section.Overview);
        IsVisibleChanged += (_, _) => OnVisibleChanged();
        StateChanged += (_, _) =>
        {
            UpdateSpinning(); // the 3D view stops itself the same way
            if (!OnScreen) return;
            Render(); // nothing was drawn while minimised
            RenderChart();
        };
        Render();
    }

    // ---- Called by the tray ----

    public void OnState(State state, bool canSend)
    {
        var newlyConnected = canSend && !_canSend;
        _state = state;
        _stateStreamStart ??= _clock.Now;
        _connected = true;
        _canSend = canSend;
        // Opened before the service was there. A window that has a history keeps it: a restarted service would send an empty one.
        if (newlyConnected && IsVisible && _history.Samples.Count == 0) _requestHistory();
        if (IsVisible)
        {
            AddSparkPoint(state);
            var sample = _columns.SampleFrom(state, DateTimeOffset.UtcNow);
            _live.Append(sample);
            if (_lastGraphAppend is not { } last || _clock.Now - last >= GraphAppendEvery)
            {
                _lastGraphAppend = _clock.Now;
                _history.Append(sample);
                if (OnScreen && _range != ChartRange.Live) RenderChart(); // the longer ranges move every 10 s, not every second
            }
            if (!OnScreen) return; // minimised: the samples above are kept, and restoring draws them
            if (_range == ChartRange.Live) RenderChart();
            Render();
        }
    }

    private bool OnScreen => IsVisible && WindowState != WindowState.Minimized;

    public void OnDisconnected()
    {
        _state = null;
        _stateStreamStart = null;
        _connected = false;
        _canSend = false;
        _versionMismatch = false;
        if (IsVisible) Render();
    }

    public void OnVersionMismatch()
    {
        _versionMismatch = true;
        _canSend = false;
        if (IsVisible) Render();
    }

    public void OnRescue(RescueStatus status)
    {
        _rescue = status;
        if (IsVisible) Render();
    }

    public void OnHistory(HistoryReply reply)
    {
        _history.Replace(_columns.Map(reply));
        RenderChart();
    }

    /// <summary>
    /// Closes the window (the tray is quitting). A user close also really closes it, so nothing of the window
    /// (visuals, history, timers) stays in memory while nobody looks; the tray keeps running and makes a new
    /// window on the next open (spec §2 goals 8 and 9).
    /// </summary>
    public void CloseForGood()
    {
        _closeNow = true;
        Close();
    }

    private bool _closeNow, _askingToClose;

    /// <summary>
    /// Closing this window also closes the AI window over it. While that would stop a paid request or lose its answer, the user is
    /// asked first. The question is put after this close has been called off, so that <see cref="CloseForGood"/> still works meanwhile.
    /// </summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        string? question = null;
        if (!_closeNow) FindCloseQuestion(ref question);
        if (question is null) { LetAiWindowClose(); return; }
        e.Cancel = true;
        if (_askingToClose) return;
        _askingToClose = true;
        Dispatcher.BeginInvoke(() =>
        {
            var yes = Ask(question);
            _askingToClose = false;
            if (yes) CloseForGood();
        });
    }

    // The AI window: filled in by DashboardWindow.CaseView.cs, which only the AI build compiles.
    partial void FindCloseQuestion(ref string? question);
    partial void LetAiWindowClose();
    partial void ClearCaseView();

    private void OnVisibleChanged()
    {
        if (IsVisible)
        {
            Render();
            if (_canSend) _requestHistory();
        }
        UpdateSpinning();
    }

    // ---- Rendering ----

    private void Render()
    {
        _updating = true;
        try
        {
            RenderStatus();
            var s = _state;
            ControlPanel.IsEnabled = _canSend;
            SpeedSegment.IsEnabled = _canSend;
            OverviewLighting.IsEnabled = _canSend;
            MaxSwitch.IsEnabled = _canSend;
            LightingPanel.IsEnabled = _canSend;
            GroupRows.IsEnabled = _canSend;
            BoardRows.IsEnabled = _canSend;
            GpuRows.IsEnabled = _canSend;
            FanAppBanners.IsEnabled = _canSend;
            if (s is null)
            {
                CpuGauge.Value = null; GpuGauge.Value = null;
                CpuGauge.InvalidateVisual(); GpuGauge.InvalidateVisual();
                CpuWord.Text = GpuWord.Text = "No reading";
                AverageRpm.Text = "--";
                SpinningCount.Text = "";
                OverviewGroups.Children.Clear();
                ClearSpark();
                MaxSwitch.IsChecked = false; // Max ends when the service does
                FanAppBanners.Children.Clear();
                _fanAppLayout = "";
                MenuFanAppsSection.Visibility = Visibility.Collapsed;
                _menuAppLayout = "";
                ClearFans();
                ClearCaseView();
                return;
            }

            CpuGauge.Value = Finite(s.CpuC); CpuGauge.InvalidateVisual();
            GpuGauge.Value = Finite(s.GpuC); GpuGauge.InvalidateVisual();
            RenderBoardFans(s);
            RenderFanApps(s);
            RenderMenuFanApps(s);
            // The global controls stand for every control group (every non-pump group with a controlled fan).
            var mode = StateView.OverallMode(s);
            ModeManual.IsChecked = !s.MaxNow && mode == FanMode.Manual;
            ModeAuto.IsChecked = !s.MaxNow && mode == FanMode.Auto;
            ModeMax.IsChecked = s.MaxNow;
            ManualPanel.Visibility = ModeManual.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            // Mixed modes (neither button lit) still show the curve, so a group's curve stays reachable.
            AutoPanel.Visibility = !s.MaxNow && mode != FanMode.Manual ? Visibility.Visible : Visibility.Collapsed;
            MaxPanel.Visibility = s.MaxNow ? Visibility.Visible : Visibility.Collapsed;
            // Control groups with different speeds: the slider shows the highest, and the label says so.
            var shared = StateView.SharedManualSpeed(s);
            if (shared is { } sp) _all.ShowServiceValue(sp.Percent);
            ManualValue.Text = _all.Value.ToString(CultureInfo.CurrentCulture);
            AllLabel.Text = shared is { Mixed: true } ? "Mixed" : "every fan";

            RenderCurveChoices(s);
            CurveApply.IsEnabled = _curveDirty && _canSend && CurveErrorMessage(Curve.Points) is null;
            CurveReset.IsEnabled = _curveDirty;

            RenderGroups(s);
            RenderLighting(s);
            RenderOverview(s);
            RenderCaseParts(s);
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>Empties the Fans page: speeds from before the service went away would look live. The next state builds it again.</summary>
    private void ClearFans()
    {
        GroupRows.Children.Clear();
        BoardRows.Children.Clear();
        GpuRows.Children.Clear();
        _rows.Clear();
        _groupSections.Clear();
        _boardLines.Clear();
        _gpuLines.Clear();
        _layout = _boardLayout = _gpuLayout = "";
        FanSummary.Text = "Waiting for the Gust service…";
        foreach (var part in new UIElement[] { EmptyControllers, BoardEmpty, BoardDriven, BoardNote, GpuNote }) part.Visibility = Visibility.Collapsed;
    }

    private void RenderStatus()
    {
        string status;
        if (_versionMismatch) status = "Gust was updated. Quit Gust from the icon by the clock and start it again.";
        else if (!_connected) status = "Not connected to the Gust service. Trying again every second.";
        else status = "";
        if (_rescue.Active)
        {
            var what = _rescue.AllFans ? "every fan" : "the fans of " + string.Join(", ", _rescue.Keys);
            status = (status.Length > 0 ? status + "\n" : "") + $"The service is not protecting the fans, so this window's app is holding {what} at 100%.";
        }
        if (_refused is { } refused) status = (status.Length > 0 ? status + "\n" : "") + refused;
        StatusText.Text = status;
        StatusBanner.Visibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var alarms = _state is null ? "" : string.Join("\n", _state.Alarms);
        AlarmText.Text = alarms;
        AlarmBanner.Visibility = alarms.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var (dot, text) = (_versionMismatch, _connected, _rescue.Active) switch
        {
            (true, _, _) => ("Warm", "Restart Gust to finish the update"),
            (_, false, _) => ("Hot", "Not connected"),
            (_, _, true) => ("Hot", "Holding fans at 100%"),
            _ when _state?.Alarms.Count > 0 => ("Warm", "Connected, with alerts"),
            _ => ("Good", "Connected"),
        };
        ConnectionDot.Fill = (Brush)FindResource(dot);
        ConnectionText.Text = text;
    }

    /// <summary>The group and input pickers and the curve, for the selected group.</summary>
    private void RenderCurveChoices(State s)
    {
        var choices = GroupView.CurveChoices(s);
        if (choices.All(g => g.Id != _curveGroup))
        {
            _curveGroup = GustSettings.CaseId; // the selected group is gone, or has no fans any more
            _curveDirty = false;
            ShowCurveHelp();
        }
        var key = string.Join("|", choices.Select(g => g.Id + "=" + g.Name));
        if (key != _curveChoicesKey)
        {
            _curveChoicesKey = key;
            CurveGroups.Children.Clear();
            _curveGroupChips.Clear();
            foreach (var g in choices)
            {
                var id = g.Id;
                var chip = new RadioButton { Style = (Style)FindResource("Chip"), Content = g.Name, GroupName = "curvegroup" };
                chip.Click += (_, _) => SelectCurveGroup(id);
                _curveGroupChips[id] = chip;
                CurveGroups.Children.Add(chip);
            }
        }
        foreach (var (id, chip) in _curveGroupChips) chip.IsChecked = id == _curveGroup;
        var group = choices.FirstOrDefault(g => g.Id == _curveGroup);
        foreach (var (input, chip) in _inputChips) chip.IsChecked = group is not null && input == group.Input;
        CurveExplain.Text = group is null ? "" : GroupView.CurveSentence(s, group);
        Curve.CurrentTemp = group is null ? null : GroupView.CurveTemp(s, group);
        if (group is null) { Curve.InvalidateVisual(); return; }
        Curve.FloorPercent = group.FloorPercent;
        if (!_curveDirty) Curve.SetPoints(group.Curve);
        else Curve.InvalidateVisual();
    }

    private void SelectCurveGroup(string id)
    {
        if (id == _curveGroup) return;
        _curveGroup = id;
        _curveDirty = false; // unapplied edits belong to the group they were made on
        ShowCurveHelp();
        Render();
    }

    /// <summary>The line under the curve says how to edit it, until there is something else to say.</summary>
    private void ShowCurveHelp()
    {
        CurveMessage.Text = _curveHelp;
        CurveMessage.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
    }

    private void RenderGroups(State s)
    {
        var rows = GroupView.Rows(s);
        // Controller cards are for USB controllers only: motherboard fans show in the "Motherboard fans" panel instead (the group
        // cards still count them). A controller with no card is also left out of the spinning summary below.
        var groupOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in s.Controllers.Where(IsUsbController)) groupOf.TryAdd(c.Key, StateView.GroupIdOf(s, c.Key)); // a duplicate key: the first wins
        var layout = string.Join("|", rows.Select(r => $"{r.Group.Id}:{r.Group.FloorPercent}"))
            + "||" + string.Join("|", s.Controllers.Where(IsUsbController).Select(c => $"{c.Key}>{groupOf[c.Key]}"));
        var names = ControllerNames(s);
        if (layout != _layout)
        {
            _layout = layout;
            GroupRows.Children.Clear();
            _rows.Clear();
            _groupSections.Clear();
            foreach (var r in rows)
            {
                var section = new GroupSection(this, r.Group.Id, r.Group.Name, r.Group.FloorPercent);
                _groupSections[r.Group.Id] = section;
                GroupRows.Children.Add(section.Root);
                for (var i = 0; i < s.Controllers.Count; i++)
                {
                    var key = s.Controllers[i].Key;
                    if (!IsUsbController(s.Controllers[i]) || groupOf[key] != r.Group.Id) continue;
                    var row = new ControllerRow(names[i], PickLightFan);
                    _rows[key] = row;
                    section.Controllers.Children.Add(row.Root);
                }
            }
        }
        foreach (var r in rows) _groupSections[r.Group.Id].Show(r, StateView.SpinningFanCount(r.Group, s), s.MaxNow);

        var tints = Tints(s);
        var index = 0;
        var spinning = 0;
        var rpms = new List<int>();
        var emptyNames = new List<string>();
        for (var ci = 0; ci < s.Controllers.Count; ci++)
        {
            var c = s.Controllers[ci];
            if (!_rows.TryGetValue(c.Key, out var row)) { index += c.Ports.Count; continue; }
            // A controller with nothing plugged in gets one line under the fans, not a row of its own.
            var empty = c.Ports.Count > 0 && c.Ports.All(p => p.NoFan) && !c.Gone && !c.Stuck;
            row.Root.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            if (empty) emptyNames.Add($"{names[ci]} (0x{c.ProductId:X4}{(c.Tested ? "" : ", untested")})");
            row.Show(c, tints.Skip(index).Take(c.Ports.Count).ToList());
            index += c.Ports.Count;
            if (c.Gone || c.Stuck) continue;
            foreach (var p in c.Ports.Where(p => !p.NoFan && p.Rpm is > 0))
            {
                spinning++;
                rpms.Add(p.Rpm!.Value);
            }
        }
        EmptyControllers.Text = emptyNames.Count == 0 ? "" : "No fans plugged in: " + string.Join(", ", emptyNames);
        EmptyControllers.Visibility = emptyNames.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FanSummary.Text = rpms.Count == 0
            ? "No fan is reporting a speed yet"
            : $"{spinning} spinning, averaging {rpms.Average():N0} rpm";
    }

    private static bool IsUsbController(ControllerState c) => c.Source == FanSourceIds.Thermaltake;

    private void RenderLighting(State s)
    {
        if (!TrayLighting.IsAvailable(s, _lightTarget)) _lightTarget = LightTarget.All;
        RenderLightTargets(s);
        var view = TrayLighting.View(s, _lightTarget);
        var l = view.Look;
        foreach (var (effect, chip) in _effectChips) chip.IsChecked = effect == l.Effect;
        var current = Color.FromRgb(l.Color.R, l.Color.G, l.Color.B);
        foreach (var sw in _swatches)
        {
            var c = (Color)sw.Tag;
            sw.BorderBrush = (Brush)FindResource(c == current ? "Text" : "Line");
        }
        _brightness.ShowServiceValue(l.BrightnessPercent);
        BrightnessValue.Text = $"{_brightness.Value}%";
        _speed.ShowServiceValue(l.Speed);
        SpeedValue.Text = SpeedName(_speed.Value);

        var overrides = s.GroupLighting.Count + s.FanLighting.Count;
        LightFollows.Text = _lightTarget.Kind switch
        {
            LookSource.AllFans => overrides == 0 ? "Every lit fan shows this look."
                : $"{overrides} {(overrides == 1 ? "group or fan has" : "groups or fans have")} a look of their own. A change here sets every fan to this look.",
            _ when view.Follows is { } from => $"Follows {from}. A change here gives it a look of its own.",
            LookSource.Group => "Its own look. Its fans show it unless a fan has a look of its own.",
            _ => "Its own look.",
        };
        LightFollowButton.Content = $"Use the {TrayLighting.FollowName(s, _lightTarget)} look";
        LightFollowButton.Visibility = view.Own ? Visibility.Visible : Visibility.Collapsed;
        LightFollowButton.IsEnabled = _canSend;
    }

    /// <summary>The "Lighting for" chips: All fans, each group with lit fans, and the clicked fan while it is chosen.</summary>
    private void RenderLightTargets(State s)
    {
        var targets = new List<(LightTarget Target, string Name)> { (LightTarget.All, TrayLighting.AllFansName) };
        targets.AddRange(TrayLighting.LitGroups(s).Select(g => (LightTarget.Group(g.Id), g.Name)));
        if (_lightTarget.Kind == LookSource.Group && targets.All(t => t.Target != _lightTarget))
            targets.Add((_lightTarget, s.Groups.First(g => g.Id == _lightTarget.Key).Name)); // a chosen group whose fans are gone for now
        if (_lightTarget.Kind == LookSource.Fan) targets.Add((_lightTarget, TrayLighting.FanName(s, ControllerNames(s), _lightTarget.Key!)));
        var layout = string.Join("|", targets.Select(t => $"{t.Target.Kind}:{t.Target.Key}:{t.Name}"));
        if (layout != _lightTargetsLayout)
        {
            _lightTargetsLayout = layout;
            LightTargets.Children.Clear();
            _lightTargetChips.Clear();
            foreach (var (target, name) in targets)
            {
                var chip = new RadioButton { Style = (Style)FindResource("Chip"), Content = name, GroupName = "lighttarget" };
                chip.Click += (_, _) => PickLightTarget(target);
                _lightTargetChips[target] = chip;
                LightTargets.Children.Add(chip);
            }
        }
        foreach (var (target, chip) in _lightTargetChips) chip.IsChecked = target == _lightTarget;
    }

    private void PickLightTarget(LightTarget target)
    {
        if (_lightTarget == target) return;
        _lightTarget = target;
        // A slider's hold after a send is for the old target's value: the new target's look shows at once.
        _brightness.ForgetHold();
        _speed.ForgetHold();
        Render();
    }

    /// <summary>A click on a lit fan in the Fans list opens the Lighting page set to that fan's look.</summary>
    private void PickLightFan(string fanKey)
    {
        if (_state is not { } s || !TrayLighting.LitFans(s).Contains(fanKey)) return;
        PickLightTarget(LightTarget.Fan(fanKey));
        ShowSection(Section.Lighting);
    }

    /// <summary>
    /// Rotor tints follow each fan's look (its own, its group's, or All fans): one colour, a rainbow across the wall, or grey when
    /// its lights are off. One tint per port, in the window's order.
    /// </summary>
    private static List<Color> Tints(State s)
    {
        var count = s.Controllers.Sum(c => c.Ports.Count);
        var tints = new List<Color>(count);
        foreach (var c in s.Controllers)
            foreach (var p in c.Ports)
                tints.Add(Tint(TrayLighting.IsLit(c, p) ? TrayLighting.LookOf(s, TrayLighting.FanKeyOf(c, p)) : s.Lighting, tints.Count, count));
        return tints;
    }

    private static Color Tint(LightingSettings l, int i, int count)
    {
        var color = Color.FromRgb(l.Color.R, l.Color.G, l.Color.B);
        return l.Effect switch
        {
            LightEffect.Off => Palette.Muted,
            LightEffect.Rainbow or LightEffect.Flow or LightEffect.Wave => Palette.FromHsv(i * 360.0 / Math.Max(1, count)),
            _ => NearPage(color) ? Palette.Muted : color, // a colour close to the page (black on dark, white on Light) would vanish
        };
    }

    private static bool NearPage(Color c)
    {
        var bg = Palette.Page;
        return Math.Abs(c.R - bg.R) + Math.Abs(c.G - bg.G) + Math.Abs(c.B - bg.B) < 120;
    }

    // ---- Spinning ----

    /// <summary>The rotors turn only while the Fans page is on screen: any other time it would be work nobody sees, on every frame.</summary>
    private void UpdateSpinning()
    {
        if (!OnScreen || _section != Section.Fans || !SystemParameters.ClientAreaAnimation) // respects Windows' "show animations" setting
        {
            StopSpinning();
            return;
        }
        if (_spinning) return;
        _spinning = true;
        _frame.Restart();
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopSpinning()
    {
        if (!_spinning) return;
        _spinning = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var dt = _frame.Elapsed.TotalSeconds;
        _frame.Restart();
        if (dt > 0.25) dt = 0.25;
        foreach (var row in _rows.Values) row.Advance(dt);
    }

    // ---- Sending ----

    /// <summary>
    /// Builds the commands from the latest state and sends them. False when not everything was sent: no state, not connected, or the change
    /// was refused (logged and shown in the status line and on the curve message line, so a refused change never crashes the tray).
    /// The status line's message goes on the next change that is not refused, or after 10 s.
    /// </summary>
    private bool SendIfState(Func<State, IReadOnlyList<object>> build)
    {
        if (_updating || !_canSend || _state is not { } s) return false;
        IReadOnlyList<object> commands;
        try { commands = build(s); }
        catch (ArgumentException ex)
        {
            var reason = ex.ParamName is { } p ? ex.Message.Replace($" (Parameter '{p}')", "", StringComparison.Ordinal) : ex.Message;
            _log.Error($"Could not send a change: {reason}");
            CurveMessage.Text = $"Not applied: {reason}.";
            CurveMessage.SetResourceReference(TextBlock.ForegroundProperty, "Hot");
            _refused = $"Not applied: {reason}.";
            _refusedTimer.Stop();
            _refusedTimer.Start();
            RenderStatus();
            return false;
        }
        ClearRefused();
        // Anything that would undo a fan layout, the AI case model or own colours is asked about first, whatever was clicked.
        if (LossWarning.For(s, commands) is { } warning && (!Ask(warning) || !_canSend)) return false;
        return commands.Count == 0 || _send(commands);
    }

    /// <summary>A yes-or-no question over whichever Gust window is in front (this one, the setup or the AI window). No is the default.</summary>
    private bool Ask(string question)
    {
        System.Windows.Input.Mouse.Capture(null); // a slider still holding the mouse would stay "dragging" behind the question
        return MessageBox.Show(OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this, question, "Gust",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void ClearRefused()
    {
        _refusedTimer.Stop();
        if (_refused is null) return;
        _refused = null;
        RenderStatus();
    }

    /// <summary>Changes the chosen target's look (All fans, a group or a fan), starting from the look it shows now.</summary>
    private void SendLighting(Func<LightingSettings, LightingSettings> change) =>
        SendIfState(s => TrayCommands.LightingFor(s, _lightTarget, change(TrayLighting.View(s, _lightTarget).Look)));

    private void OnCurveEdited()
    {
        _curveDirty = true;
        var error = CurveErrorMessage(Curve.Points);
        CurveMessage.Text = error ?? "Not applied yet. Apply sends it to the service.";
        CurveMessage.SetResourceReference(TextBlock.ForegroundProperty, error is null ? "Muted" : "Hot");
        CurveApply.IsEnabled = error is null && _canSend;
        CurveReset.IsEnabled = true;
    }

    private void ApplyCurve()
    {
        if (CurveErrorMessage(Curve.Points) is not null) return;
        if (_updating || !_canSend || _state is null) return; // nothing would be sent: keep the edit
        var points = Curve.Points.ToArray();
        var groupId = _curveGroup;
        if (!SendIfState(s => TrayCommands.GroupCurve(s, groupId, points))) return; // refused: keep the edit and its message
        _curveDirty = false;
        CurveMessage.Text = "Curve applied.";
        CurveMessage.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        CurveApply.IsEnabled = false;
        CurveReset.IsEnabled = false;
    }

    /// <summary>The curve check for the selected group, with that group's floor, the same check TrayCommands.GroupCurve makes.</summary>
    private string? CurveErrorMessage(IReadOnlyList<CurvePoint> points)
    {
        var floor = _state?.Groups.FirstOrDefault(g => g.Id == _curveGroup)?.FloorPercent ?? Curve.FloorPercent;
        var bad = Gust.Core.Settings.SettingsValidator.ValidateCurve(points, floor);
        return bad is null ? null : char.ToUpperInvariant(bad[0]) + bad[1..] + ".";
    }

    private void PickCustomColour()
    {
        if (!_canSend || _state is null) return;
        var c = TrayLighting.View(_state, _lightTarget).Look.Color;
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(c.R, c.G, c.B) };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        var picked = dialog.Color;
        SendLighting(l => l with { Color = new Rgb(picked.R, picked.G, picked.B) });
    }

    // ---- Settings actions ----

    private void ToggleStartup()
    {
        var on = Startup.IsChecked == true;
        if (StartupEntry.Set(on) is { } error)
        {
            _log.Error($"Could not {(on ? "add" : "remove")} the Start with Windows entry: {error}");
            MessageBox.Show(this, $"Could not change Start with Windows: {error}", "Gust", MessageBoxButton.OK, MessageBoxImage.Warning);
            Startup.IsChecked = StartupEntry.IsOn();
            return;
        }
        _log.Info(on ? "Start with Windows turned on" : "Start with Windows turned off");
    }

    /// <summary>Opens today's temperature log (the service's <see cref="TempLog"/> naming) in the user's spreadsheet app.</summary>
    private void OpenTemperatureLog()
    {
        var path = new TempLog(DataFolder.LogsPath).PathFor(DateTime.Now);
        if (!File.Exists(path))
        {
            MessageBox.Show(this,
                $"Today's temperature log does not exist yet:\n{path}\n\nThe service writes a row every 10 seconds while it runs. It may not be running, or it is not writing logs because its data folder could not be secured.",
                "Gust", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using var _ = Process.Start(new ProcessStartInfo(explorer) { ArgumentList = { path }, UseShellExecute = false });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _log.Error($"Could not open the temperature log: {ex.Message}");
            MessageBox.Show(this, $"Could not open {path}: {ex.Message}", "Gust", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenServiceLog()
    {
        // The service's own naming (FileLog "gust" in DataFolder.LogsPath); only the path is computed, nothing is written.
        var path = new FileLog(DataFolder.LogsPath, "gust", "[Gust]", _clock).TodayPath;
        if (!File.Exists(path))
        {
            MessageBox.Show(this,
                $"Today's service log does not exist:\n{path}\n\nThe service may not be running, or it is not writing logs because its data folder could not be secured.",
                "Gust", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using var _ = Process.Start(new ProcessStartInfo(explorer) { ArgumentList = { path }, UseShellExecute = false });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _log.Error($"Could not open the service log: {ex.Message}");
            MessageBox.Show(this, $"Could not open {path}: {ex.Message}", "Gust", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---- Text ----

    /// <summary>
    /// The motherboard's fan headers, from the "mb" device in <see cref="State.Controllers"/>: each one handed over to Gust or left
    /// alone, with its group when Gust controls it. The PawnIO line sits under the temperatures (the CPU reading needs it).
    /// </summary>
    private void RenderBoardFans(State s)
    {
        PawnIoLine.Visibility = s.PawnIoMissing ? Visibility.Visible : Visibility.Collapsed;
        var since = _clock.Now - (_stateStreamStart ?? _clock.Now);
        // Empty headers (nothing ever spun, and Gust does not drive them) are hidden behind one line; a click shows them.
        var (board, hidden) = StateView.ShownChipFans(s, FanSourceIds.Motherboard, _showEmptyHeaders);
        RenderChipSection(s, board, TrayText.BoardNote(s, since), BoardRows, BoardNote, _boardLines, ref _boardLayout);
        var emptyLine = TrayText.EmptyHeadersLine(hidden, _showEmptyHeaders && StateView.BoardFans(s).Any(r => r.NoFan && !r.Controlled));
        BoardEmpty.Visibility = emptyLine is null ? Visibility.Collapsed : Visibility.Visible;
        BoardEmptyText.Text = emptyLine ?? "";
        BoardEmptyToggle.Content = _showEmptyHeaders ? "Hide them" : "Show";
        // Headers an older setup handed over with nothing on them: one click gives them back, and they join the hidden ones.
        var driven = TrayCommands.GiveBackEmpty(s).Count;
        var drivenLine = TrayText.EmptyDrivenLine(driven);
        BoardDriven.Visibility = drivenLine is null ? Visibility.Collapsed : Visibility.Visible;
        BoardDrivenText.Text = drivenLine ?? "";
        BoardGiveBack.Content = TrayText.GiveBack(driven);
        var (gpu, _) = StateView.ShownChipFans(s, FanSourceIds.GraphicsCard, showEmpty: true);
        RenderChipSection(s, gpu, TrayText.GpuNote(s, since), GpuRows, GpuNote, _gpuLines, ref _gpuLayout);
    }

    /// <summary>One fan-chip section (motherboard or graphics card): its rows, rebuilt only when the fans or groups change, and its note.</summary>
    private void RenderChipSection(State s, IReadOnlyList<BoardFanRow> rows, string? note, StackPanel panel, TextBlock noteBlock,
        Dictionary<string, BoardFanLine> lines, ref string lastLayout)
    {
        noteBlock.Text = note ?? "";
        noteBlock.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;

        var layout = string.Join("|", rows.Select(r => $"{r.FanKey}:{r.CanControl}:{r.Gone}"))
            + "||" + string.Join("|", s.Groups.Select(g => $"{g.Id}={g.Name}"));
        if (layout != lastLayout)
        {
            lastLayout = layout;
            panel.Children.Clear();
            lines.Clear();
            foreach (var r in rows)
            {
                var line = new BoardFanLine(this, r.FanKey, r.CanControl, r.Gone, s.Groups);
                lines[r.FanKey] = line;
                panel.Children.Add(line.Root);
            }
        }
        foreach (var r in rows) lines[r.FanKey].Show(r);
    }

    /// <summary>
    /// The switch was flipped. Handing over sends at once; handing back asks first (the pump drops to the board's own speed), and a
    /// No puts the switch back.
    /// </summary>
    private void OnBoardSwitch(CheckBox box, string fanKey)
    {
        var on = box.IsChecked == true;
        if (!on && _state is { } s && TrayText.HandBackQuestion(StateView.ChipFan(s, fanKey)) is { } question && !Ask(question))
        {
            ShowSwitch(box, true, fanKey);
            return;
        }
        var releasing = _state is { } now && StateView.ChipFan(now, fanKey) is { Releasing: true };
        var shown = SendIfState(st => TrayCommands.HandOver(st, fanKey, on)) ? on : !on;
        ShowSwitch(box, shown, fanKey, releasing && !shown);
    }

    private bool _revertingPicker;

    /// <summary>
    /// A group was picked for a board fan. Moving a fan named like a pump out of a pump group asks first (its lowest speed drops from
    /// 70% to 30%; No is the default), and a No puts the picker back on the fan's current group.
    /// </summary>
    private void OnBoardGroupPicked(ComboBox picker, string fanKey, string groupId)
    {
        if (_updating || _revertingPicker || _state is not { } s) return; // a render or our own revert: nothing to send
        if (StateView.PumpLeavesPumpGroup(s, fanKey, groupId) && !Ask(TrayText.PumpMoveWarning))
        {
            var current = StateView.ChipFan(s, fanKey)?.GroupId;
            _revertingPicker = true;
            try { picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current); }
            finally { _revertingPicker = false; }
            return;
        }
        SendIfState(st => TrayCommands.MoveFan(st, fanKey, groupId));
    }

    /// <param name="releasing">Handed back, not yet given to the board: shown off, with its own text; turning it on cancels the release.</param>
    private static void ShowSwitch(CheckBox box, bool on, string fanKey, bool releasing = false)
    {
        box.IsChecked = on;
        box.Content = on ? TrayText.SwitchOn : releasing ? TrayText.Releasing(fanKey) : TrayText.SwitchOff;
    }

    /// <summary>
    /// One banner, only while other fan apps run that may fight Gust (it controls a motherboard or graphics card fan). It names every
    /// such app, closes them on a click, and can be hidden until the set of apps changes.
    /// </summary>
    private void RenderFanApps(State s)
    {
        var names = StateView.FightingApps(s);
        var key = string.Join("|", names);
        if (key != _hiddenApps) _hiddenApps = ""; // a new app (or one fewer) brings the banner back
        var layout = names.Count == 0 || key == _hiddenApps ? "" : key;
        if (layout == _fanAppLayout) return;
        _fanAppLayout = layout;
        FanAppBanners.Children.Clear();
        if (layout.Length == 0) return;

        var ids = s.FanApps.Where(a => a.Running).Select(a => a.Id).ToList();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new TextBlock { Text = TrayText.FanAppsBanner(names), FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        grid.Children.Add(text);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        var close = new Button { Style = (Style)FindResource("Ghost"), Content = names.Count == 1 ? TrayText.CloseApp : TrayText.CloseApps, Margin = new Thickness(0, 0, 4, 0) };
        close.Click += (_, _) => SendIfState(_ => [.. ids.SelectMany(TrayCommands.CloseFanApp)]);
        actions.Children.Add(close);
        var hide = new Button { Style = (Style)FindResource("Ghost"), Content = TrayText.HideBanner };
        hide.Click += (_, _) => { _hiddenApps = key; _fanAppLayout = ""; FanAppBanners.Children.Clear(); };
        actions.Children.Add(hide);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        var banner = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 6, 8, 6), Margin = new Thickness(0, 8, 0, 0), Child = grid };
        banner.SetResourceReference(Border.BackgroundProperty, "WarmSoft");
        banner.SetResourceReference(Border.BorderBrushProperty, "Warm");
        FanAppBanners.Children.Add(banner);
    }

    /// <summary>The settings menu's "Other fan apps": one "Always close it" switch per app the service lists.</summary>
    private void RenderMenuFanApps(State s)
    {
        var layout = string.Join("|", s.FanApps.Select(a => $"{a.Id}:{a.Name}:{a.AutoClose}"));
        if (layout == _menuAppLayout) return;
        _menuAppLayout = layout;
        MenuFanApps.Children.Clear();
        MenuFanAppsSection.Visibility = s.FanApps.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var app in s.FanApps)
        {
            var id = app.Id;
            var box = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = app.AutoClose, Content = $"Always close {app.Name}", Margin = new Thickness(0, 8, 0, 0) };
            box.SetResourceReference(ForegroundProperty, "Text");
            box.Click += (_, _) =>
            {
                var on = box.IsChecked == true;
                if (!SendIfState(st => TrayCommands.FanAppAutoClose(st, id, on))) box.IsChecked = !on;
            };
            MenuFanApps.Children.Add(box);
        }
    }

    // ---- History graph ----

    private void BuildRangePicker()
    {
        foreach (var r in ChartRanges.All)
        {
            var range = r;
            var b = new RadioButton { Style = (Style)FindResource("SmallSegment"), Content = ChartRanges.Label(r), GroupName = "range", IsChecked = r == _range };
            b.Click += (_, _) => SetRange(range);
            _rangeButtons[r] = b;
            RangePicker.Children.Add(b);
        }
    }

    private void SetRange(ChartRange r)
    {
        _range = r;
        if (Themes.SavePreference("ChartRange", r.ToString()) is { } error) _log.Error($"Could not save the graph range: {error}");
        RenderChart();
    }

    /// <summary>Live reads the per-second samples kept while the window is open; the others read the service's history.</summary>
    private void RenderChart()
    {
        var now = DateTimeOffset.UtcNow;
        var source = _range == ChartRange.Live ? _live.Samples : _history.Samples;
        var visible = ChartRanges.Visible(source, now, _range);
        RenderSeriesChips();
        // Only CPU and GPU temperature and the groups' speeds: every other reading stays in the temperature log, not the graph.
        History.SetData(visible, _columns.Readings.Snapshot(), _columns.Groups.Snapshot(), _choice with { Readings = new HashSet<string>() }, _range, now);
        var (cpu, gpu) = ChartRanges.Peak(visible);
        var span = _range switch
        {
            ChartRange.Live => "the last 5 minutes",
            ChartRange.Minutes30 => "the last 30 minutes",
            ChartRange.Hour1 => "the last hour",
            _ => "the last 24 hours",
        };
        ChartPeak.Text = cpu is null && gpu is null
            ? (_range == ChartRange.Live ? "Live: fills in second by second while this window is open." : "No readings in this range yet.")
            : $"Hottest in {span}: CPU {Deg(cpu)}, GPU {Deg(gpu)}";
    }

    private static string Deg(double? c) => c is { } v ? $"{Math.Round(v):0}°" : "no reading";

    /// <summary>The chips under the graph: CPU and GPU only, in their lines' colours. A click turns the line on or off and saves the choice.</summary>
    private void RenderSeriesChips()
    {
        if (_seriesLayout == "cpu-gpu" && SeriesChips.Children.Count > 0) return;
        _seriesLayout = "cpu-gpu";
        SeriesChips.Children.Clear();
        SeriesChips.Children.Add(SeriesChip("CPU", Palette.Warm, _choice.Cpu, on => _choice = _choice with { Cpu = on }));
        SeriesChips.Children.Add(SeriesChip("GPU", Palette.Ice, _choice.Gpu, on => _choice = _choice with { Gpu = on }));
    }

    private CheckBox SeriesChip(string name, Color color, bool on, Action<bool> set)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = Palette.Brush(color), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        var chip = new CheckBox { Style = (Style)FindResource("ToggleChip"), Content = content, IsChecked = on, ToolTip = $"Show {name} on the graph" };
        chip.Click += (_, _) =>
        {
            set(chip.IsChecked == true);
            SaveChartChoice();
            RenderChart();
        };
        return chip;
    }

    private void SaveChartChoice()
    {
        var error = Themes.SavePreference("ChartCpu", ChartChoice.Flag(_choice.Cpu))
            ?? Themes.SavePreference("ChartGpu", ChartChoice.Flag(_choice.Gpu))
            ?? Themes.SavePreference("ChartReadings", _choice.ReadingsText);
        if (error is not null) _log.Error($"Could not save the graph's lines: {error}");
    }

    // ---- Themes ----

    private void BuildThemeOptions()
    {
        foreach (var t in ThemeChoice.All)
        {
            var theme = t;
            var content = new StackPanel();
            content.Children.Add(Preview(Themes.Colors(t)));
            var label = new TextBlock { Text = ThemeChoice.Label(t), Margin = new Thickness(0, 7, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            content.Children.Add(label);
            var b = new RadioButton { Style = (Style)FindResource("ThemeOption"), Content = content, GroupName = "theme", IsChecked = t == _theme };
            System.Windows.Automation.AutomationProperties.SetName(b, ThemeChoice.Label(t));
            b.Click += (_, _) => SetTheme(theme);
            _themeButtons[t] = b;
            ThemeOptions.Children.Add(b);
        }
    }

    /// <summary>A small picture of a look: its page, sidebar, window buttons and one card.</summary>
    private static Border Preview(ThemeColors c)
    {
        var side = new Border
        {
            Width = 34, Background = Palette.Brush(c.Side), CornerRadius = new CornerRadius(c.Glass ? 6 : 0),
            Margin = new Thickness(c.Glass ? 4 : 0), Padding = new Thickness(4, 5, 0, 0),
        };
        var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        foreach (var colour in new[] { Palette.Rgb(0xFF, 0x5F, 0x57), Palette.Rgb(0xFE, 0xBC, 0x2E), Palette.Rgb(0x28, 0xC8, 0x40) })
            dots.Children.Add(new System.Windows.Shapes.Ellipse { Width = 4, Height = 4, Fill = Palette.Brush(colour), Margin = new Thickness(0, 0, 2, 0) });
        side.Child = dots;
        var card = new Border
        {
            Background = Palette.Brush(c.Card), BorderBrush = Palette.Brush(c.Edge), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(c.Glass ? 7 : 3), Margin = new Thickness(5, 8, 6, 8), Padding = new Thickness(6),
            Child = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = Palette.Brush(c.Accent), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 14, 0) },
        };
        var inner = new DockPanel();
        DockPanel.SetDock(side, Dock.Left);
        inner.Children.Add(side);
        inner.Children.Add(card);
        return new Border
        {
            Width = 124, Height = 76, CornerRadius = new CornerRadius(8), Background = Themes.PageBrush(c),
            BorderBrush = Palette.Brush(c.Line), BorderThickness = new Thickness(1), Child = inner, ClipToBounds = true,
        };
    }

    /// <summary>Paints the window in a look. The glass toolbar is taller, so the draggable strip follows it.</summary>
    private void ApplyTheme(ThemeName t)
    {
        Themes.Apply(t, Resources);
        if (System.Windows.Shell.WindowChrome.GetWindowChrome(this) is { } chrome)
        {
            var own = (System.Windows.Shell.WindowChrome)chrome.Clone(); // the XAML's one may be frozen
            own.CaptionHeight = Themes.Colors(t).Glass ? 64 : 52;
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, own);
        }
    }

    private void SetTheme(ThemeName t, bool save = true)
    {
        if (t == _theme) return;
        _theme = t;
        foreach (var (name, b) in _themeButtons) b.IsChecked = name == t;
        ApplyTheme(t);
        if (save)
        {
            if (Themes.SavePreference("Theme", t.ToString()) is { } error) _log.Error($"Could not save the theme: {error}");
            _log.Info($"Theme set to {ThemeChoice.Label(t)}");
        }
        // Code-drawn parts read the palette when they paint; rebuilt rows pick up the new colours.
        _layout = "";
        _overviewLayout = "";
        OverviewGroups.Children.Clear();
        _seriesLayout = ""; // the CPU and GPU chips take the theme's colours
        _boardLayout = ""; // motherboard and graphics card rows were missed before: their text kept the old theme's colours
        _gpuLayout = "";
        _fanAppLayout = "";
        _menuAppLayout = "";
        CpuGauge.InvalidateVisual();
        GpuGauge.InvalidateVisual();
        RpmSpark.InvalidateVisual();
        Curve.InvalidateVisual();
        Render();
        RenderChart();
    }

    private static List<string> ControllerNames(State s)
    {
        var counts = s.Controllers.GroupBy(c => c.Family).ToDictionary(g => g.Key, g => g.Count());
        var seen = new Dictionary<ControllerFamily, int>();
        return s.Controllers.Select(c =>
        {
            var name = FamilyName(c.Family);
            if (counts[c.Family] == 1) return name;
            seen[c.Family] = seen.GetValueOrDefault(c.Family) + 1;
            return $"{name} {seen[c.Family]}";
        }).ToList();
    }

    private static string FamilyName(ControllerFamily f) => f switch
    {
        ControllerFamily.RiingQuad => "Riing Quad",
        ControllerFamily.RiingTrio => "Riing Trio",
        ControllerFamily.RiingPlus => "Riing Plus",
        ControllerFamily.Motherboard => "Motherboard",
        ControllerFamily.GraphicsCard => "Graphics card",
        _ => f.ToString(),
    };

    internal static string EffectName(LightEffect e) => e switch
    {
        LightEffect.Off => "Lights off",
        _ => e.ToString(),
    };

    internal static string SpeedName(int v) => v switch { 1 => "Slow", 2 => "Medium", 3 => "Fast", _ => "Fastest" };


    /// <summary>A reading that cannot be drawn (NaN or infinite) shows as no reading.</summary>
    private static double? Finite(double? v) => v is { } x && double.IsFinite(x) ? x : null;

    // ---- One group: name, fan count, its own speed, and the controllers whose first fan is in it ----

    private sealed class GroupSection
    {
        private readonly string _id;
        private readonly TextBlock _name;
        private readonly TextBlock _detail;
        private readonly TextBlock _right = new() { FontSize = 12.5, Foreground = Palette.Brush(Palette.Muted), HorizontalAlignment = HorizontalAlignment.Right };
        private readonly StackPanel _sliderPanel = new() { Width = 230, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _sliderValue;
        private readonly CommitSlider _commit;

        public StackPanel Root { get; } = new() { Margin = new Thickness(0, 14, 0, 0) };

        /// <summary>The controller cards of this group (read only).</summary>
        public StackPanel Controllers { get; } = new();

        public GroupSection(DashboardWindow owner, string id, string name, int floor)
        {
            _id = id;
            var header = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _name = new TextBlock { Text = name, FontFamily = Palette.Display, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Palette.Brush(Palette.Text) };
            label.Children.Add(_name);
            _detail = new TextBlock { FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
            label.Children.Add(_detail);
            header.Children.Add(label);

            var slider = new Slider { Minimum = floor, Maximum = 100 }; // never below the group's floor
            _sliderValue = new TextBlock { FontFamily = Palette.Display, FontSize = 15, Foreground = Palette.Brush(Palette.Text), HorizontalAlignment = HorizontalAlignment.Right };
            var top = new Grid();
            top.Children.Add(new TextBlock { Text = "This group", FontSize = 12, Foreground = Palette.Brush(Palette.Muted) });
            top.Children.Add(_sliderValue);
            _sliderPanel.Children.Add(top);
            _sliderPanel.Children.Add(slider);
            var right = new Grid { Width = 230, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(_sliderPanel);
            right.Children.Add(_right);
            Grid.SetColumn(right, 1);
            header.Children.Add(right);

            Root.Children.Add(new Border
            {
                Child = header, BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Palette.Brush(Palette.Line), Padding = new Thickness(0, 0, 0, 8),
            });
            Root.Children.Add(Controllers);

            _commit = new CommitSlider(slider, owner._clock, v => owner.SendIfState(s =>
                s.Groups.Any(g => g.Id == _id) ? TrayCommands.GroupManual(s, _id, v) : []));
            _commit.Moving += v => _sliderValue.Text = $"{v}%";
        }

        /// <param name="fanCount">The group's fans with something plugged in (<see cref="StateView.SpinningFanCount"/>).</param>
        public void Show(GroupRow row, int fanCount, bool maxNow)
        {
            var g = row.Group;
            _name.Text = g.Name; // a rename keeps the card, so its name is set on every update
            var detail = fanCount == 0 ? "No fans"
                : $"{fanCount} {(fanCount == 1 ? "fan" : "fans")}" + (row.AverageRpm is { } avg ? $", averaging {avg:N0} rpm" : "");
            // A group whose temperature is missing is held at 100% by the service: shown in the alarm colour.
            if (g.InputMissing) detail += $". No {GroupView.InputText(g.Input)} reading: running at 100%";
            _detail.Text = detail;
            var alarm = Palette.Brush(Palette.Hot);
            _detail.Foreground = g.InputMissing ? alarm : Palette.Brush(Palette.Muted);
            _name.Foreground = g.InputMissing ? alarm : Palette.Brush(Palette.Text);

            var slider = !maxNow && g.Mode == FanMode.Manual && row.SliderEnabled;
            _sliderPanel.Visibility = slider ? Visibility.Visible : Visibility.Collapsed;
            _right.Visibility = slider ? Visibility.Collapsed : Visibility.Visible;
            _right.Text = fanCount == 0 ? "" : maxNow ? "Max, 100%" : g.Mode == FanMode.Auto ? $"Auto, {g.TargetPercent}%" : $"Manual, {g.TargetPercent}%";
            _commit.ShowServiceValue(g.ManualSpeed);
            _sliderValue.Text = $"{_commit.Value}%";
        }
    }

    // ---- One motherboard fan header: name, speed, the hand-over switch, and its group while Gust controls it ----

    private sealed class BoardFanLine
    {
        private readonly TextBlock _name;
        private readonly TextBlock _sub;
        private readonly TextBlock _rpm;
        private readonly CheckBox? _switch;
        private readonly ComboBox? _group;
        private readonly TextBlock _otherWriter;

        public Grid Root { get; } = new() { Margin = new Thickness(0, 10, 0, 0), MinHeight = 34 };

        /// <param name="gone">Its device is gone: "not found", with no switch and no group picker.</param>
        public BoardFanLine(DashboardWindow owner, string fanKey, bool canControl, bool gone, IReadOnlyList<GroupState> groups)
        {
            foreach (var width in new[] { 180.0, 90, 200, 180 }) Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _name = new TextBlock { FontFamily = Palette.Display, FontSize = 15, Foreground = Palette.Brush(Palette.Text) };
            label.Children.Add(_name);
            _sub = new TextBlock { FontSize = 12, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(0, 2, 0, 0) };
            label.Children.Add(_sub);
            Root.Children.Add(label);

            _rpm = new TextBlock { FontFamily = Palette.Display, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_rpm, 1);
            Root.Children.Add(_rpm);

            if (canControl && !gone)
            {
                var box = new CheckBox { Style = (Style)owner.FindResource("Switch"), VerticalAlignment = VerticalAlignment.Center };
                box.SetResourceReference(ForegroundProperty, "Text");
                box.Click += (_, _) => owner.OnBoardSwitch(box, fanKey);
                _switch = box;
                Grid.SetColumn(box, 2);
                Root.Children.Add(box);

                var picker = new ComboBox { Style = (Style)owner.FindResource("Picker"), Width = 170, Height = 30, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
                foreach (var g in groups) picker.Items.Add(new ComboBoxItem { Content = g.Name, Tag = g.Id });
                picker.SelectionChanged += (_, _) =>
                {
                    if (picker.SelectedItem is ComboBoxItem { Tag: string id }) owner.OnBoardGroupPicked(picker, fanKey, id);
                };
                _group = picker;
                Grid.SetColumn(picker, 3);
                Root.Children.Add(picker);
            }
            else
            {
                var none = new TextBlock { Text = gone ? TrayText.BoardFanNotFound : TrayText.CannotControl, FontSize = 13, Foreground = Palette.Brush(Palette.Muted), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(none, 2);
                Root.Children.Add(none);
            }

            _otherWriter = new TextBlock { Text = TrayText.OtherWriter, FontSize = 12.5, Foreground = Palette.Brush(Palette.Warm), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(_otherWriter, 1);
            Grid.SetColumnSpan(_otherWriter, 5);
            Root.Children.Add(_otherWriter);
        }

        public void Show(BoardFanRow r)
        {
            _name.Text = r.Name;
            _sub.Text = r.InPumpGroup ? TrayText.PumpGroupNote : "";
            _sub.Visibility = r.InPumpGroup ? Visibility.Visible : Visibility.Collapsed;
            var nothing = !r.Gone && r.NoFan && r.Controlled && !r.Releasing; // Gust drives it, and nothing spins
            _rpm.Text = nothing ? TrayText.NoFanShort : !r.Gone && r.Rpm is { } v ? $"{v:N0} rpm" : "–"; // short: the column is narrow
            _rpm.Foreground = Palette.Brush(nothing ? Palette.Warm : !r.Gone && r.Rpm is > 0 ? Palette.Text : Palette.Muted);
            var tip = nothing ? TrayText.NothingSpinning : !r.Gone && r.Percent is { } p ? $"Running {p}%" : null;
            if (!Equals(_rpm.ToolTip as string, tip)) _rpm.ToolTip = tip; // set only on change, so an open tooltip stays open
            var on = r.Controlled && !r.Releasing; // a fan being given back shows off, with "Giving back to the board…"
            if (_switch is not null) ShowSwitch(_switch, on, r.FanKey, r.Releasing);
            if (_group is not null)
            {
                _group.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                if (!_group.IsDropDownOpen)
                    _group.SelectedItem = _group.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == r.GroupId);
            }
            _otherWriter.Visibility = on && !r.Gone && r.OtherWriter ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ---- One controller: name, status, five rotors (read only) ----

    private sealed class ControllerRow
    {
        private readonly TextBlock _status;
        private readonly TextBlock _detail;
        private readonly List<(Rotor Rotor, TextBlock Rpm)> _fans = [];
        private readonly StackPanel _fanPanel = new() { Orientation = Orientation.Horizontal };

        public Grid Root { get; } = new() { Margin = new Thickness(0, 12, 0, 0) };

        private readonly Action<string> _pickFan;
        private readonly List<string?> _fanKeys = [];

        public ControllerRow(string name, Action<string> pickFan)
        {
            _pickFan = pickFan;
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(new TextBlock { Text = name, FontFamily = Palette.Display, FontSize = 16, Foreground = Palette.Brush(Palette.Text) });
            _status = new TextBlock { FontSize = 12, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(0, 2, 0, 0) };
            label.Children.Add(_status);
            _detail = new TextBlock { FontSize = 11.5, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(0, 2, 0, 0), Opacity = 0.8 };
            label.Children.Add(_detail);
            Root.Children.Add(label);

            Grid.SetColumn(_fanPanel, 1);
            Root.Children.Add(_fanPanel);
        }

        public void Show(ControllerState c, IReadOnlyList<Color> tints)
        {
            while (_fans.Count < c.Ports.Count)
            {
                var cell = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
                var rotor = new Rotor { Width = 60, Height = 60 };
                var rpm = new TextBlock { FontFamily = Palette.Display, FontSize = 13, Foreground = Palette.Brush(Palette.Text), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
                cell.Children.Add(rotor);
                cell.Children.Add(rpm);
                _fanPanel.Children.Add(cell);
                var slot = _fans.Count;
                _fans.Add((rotor, rpm));
                _fanKeys.Add(null);
                // A click (press and release on the same fan) on a lit fan picks it in the lighting panel.
                cell.Background = Brushes.Transparent;
                cell.MouseLeftButtonDown += (_, e) => { if (_fanKeys[slot] is not null) { cell.CaptureMouse(); e.Handled = true; } };
                cell.MouseLeftButtonUp += (_, e) =>
                {
                    var inside = cell.IsMouseCaptured && new Rect(cell.RenderSize).Contains(e.GetPosition(cell));
                    cell.ReleaseMouseCapture();
                    if (inside && _fanKeys[slot] is { } key) _pickFan(key);
                };
            }

            // A port Gust leaves alone reports a target of 100 that means nothing: it is not part of the summary.
            var targets = c.Ports.Where(p => p.Controlled).Select(p => p.TargetPercent).Distinct().ToList();
            _status.Text = c.Gone ? "Disconnected"
                : c.Stuck ? "Not answering"
                : c.Ports.All(p => p.NoFan) ? "No fans plugged in"
                : targets.Count == 0 ? "Left alone"
                : targets.Count == 1 ? $"Running at {targets[0]}%" : "Mixed speeds";
            _status.Foreground = Palette.Brush(c.Gone || c.Stuck ? Palette.Hot : Palette.Muted);
            // Spec §5's product id now shows only on a controller family Gust has not been tried on, with "untested" (simpler window).
            _detail.Text = $"0x{c.ProductId:X4}, untested";
            _detail.Foreground = Palette.Brush(Palette.Warm);
            _detail.Visibility = c.Tested ? Visibility.Collapsed : Visibility.Visible;

            for (var i = 0; i < _fans.Count; i++)
            {
                var (rotor, rpm) = _fans[i];
                var p = i < c.Ports.Count ? c.Ports[i] : null;
                rotor.Visibility = p is null ? Visibility.Collapsed : Visibility.Visible;
                rpm.Visibility = rotor.Visibility;
                var lit = p is not null && TrayLighting.IsLit(c, p);
                _fanKeys[i] = lit ? TrayLighting.FanKeyOf(c, p!) : null;
                ((FrameworkElement)rotor.Parent).Cursor = lit ? System.Windows.Input.Cursors.Hand : null;
                if (p is null) continue;
                rotor.NoFan = p.NoFan;
                rotor.Stalled = p.Stalled;
                rotor.Rpm = c.Gone || c.Stuck ? null : p.Rpm;
                rotor.Tint = i < tints.Count ? tints[i] : Palette.Ice;
                rotor.ToolTip = (p.Controlled ? $"Port {p.Port}: target {p.TargetPercent}%" : $"Port {p.Port}: left alone")
                    + (p.ReportedPercent is { } r ? $", running {r}%" : "")
                    + (p.Rpm is { } x ? $", {x:N0} rpm" : "")
                    + (lit ? ". Click to set its lighting." : "");
                rotor.InvalidateVisual();
                rpm.Text = p.NoFan ? "empty" : p.Stalled ? "stalled" : p.Rpm is { } v ? $"{v:N0}" : "–";
                rpm.Foreground = Palette.Brush(p.Stalled ? Palette.Hot : p.NoFan ? Palette.Muted : Palette.Text);
            }

            // A controller with nothing plugged in shows one line, not a row of empty rings.
            var empty = c.Ports.Count > 0 && c.Ports.All(p => p.NoFan) && !c.Gone && !c.Stuck;
            _fanPanel.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        public void Advance(double seconds)
        {
            foreach (var (rotor, _) in _fans) rotor.Advance(seconds);
        }
    }

#if DEBUG
    /// <summary>
    /// Debug builds only (<c>--tray-snapshot</c>): renders the window with a made-up state to PNG files, off screen,
    /// with no pipe, no watchdog and no device, so the layout can be checked without touching anything.
    /// </summary>
    public static int SaveSnapshots(string directory)
    {
        Directory.CreateDirectory(directory);
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly; // off-screen 3D only renders to a bitmap this way
        var clock = new SystemClock();
        PortState P(int port, int? rpm, int target = 70, bool noFan = false, bool stalled = false) => new(port, rpm, rpm is null ? null : target, target, noFan, stalled, true, $"Port {port}", true, false, false);
        const string Trio = @"HID\VID_264A&PID_2137\7&3&0000", Quad1 = @"HID\VID_264A&PID_2260\7&1&0000", Quad2 = @"HID\VID_264A&PID_2261\7&2&0000";
        const string Board = "/lpc/nct6687d/0", Card = "/gpu-nvidia/0";
        // The board: CPU Fan left alone, Pump Fan handed over (in the pump group), System Fan #1 left alone with nothing plugged in.
        PortState B(int port, string name, int? rpm, bool controlled, bool noFan = false, bool otherWriter = false) =>
            new(port, rpm, rpm is null ? null : controlled ? 72 : 40, controlled ? 72 : 100, noFan, false, controlled, name, true, otherWriter, false);
        // The case group holds the Trio and the first Quad (10 fans), Controller 1 the second Quad (5 fans).
        string[] Keys(string device, int count) => [.. Enumerable.Range(1, count).Select(i => $"tt|{device}|{i}")];
        State Make(FanMode mode, bool maxNow, LightingSettings lighting, IReadOnlyList<string> alarms, bool otherWriter = false, bool autoClose = false,
            IReadOnlyList<KeyedLighting>? groupLooks = null, IReadOnlyList<KeyedLighting>? fanLooks = null) => new(
            MessageCodec.ProtocolVersion, 72, 46.6, false, true,
            [new Gust.Core.Sensors.BoardFan("CPU Fan", 0), new Gust.Core.Sensors.BoardFan("Pump Fan", 1807),
             .. Enumerable.Range(1, 6).Select(i => new Gust.Core.Sensors.BoardFan($"System Fan #{i}", 0))],
            [
                new ControllerState(Trio, 0x2137, ControllerFamily.RiingTrio, true, false, false,
                    [P(1, 0, noFan: true), P(2, 0, noFan: true), P(3, 0, noFan: true), P(4, 0, noFan: true), P(5, 0, noFan: true)], FanSourceIds.Thermaltake),
                new ControllerState(Quad1, 0x2260, ControllerFamily.RiingQuad, true, false, false,
                    [P(1, 1710), P(2, 1685), P(3, 1655), P(4, 1575), P(5, 1625)], FanSourceIds.Thermaltake),
                new ControllerState(Quad2, 0x2261, ControllerFamily.RiingQuad, true, false, false,
                    [P(1, 1751), P(2, 0, stalled: true), P(3, 1673), P(4, 1529), P(5, 1720)], FanSourceIds.Thermaltake),
                new ControllerState(Board, 0, ControllerFamily.Motherboard, true, false, false,
                    [B(0, "CPU Fan", 0, false), B(1, "Pump Fan", 1807, true, otherWriter: otherWriter), B(2, "System Fan #1", 0, false, noFan: true)],
                    FanSourceIds.Motherboard),
                // The graphics card: fan 1 handed over (graphics card group), fan 2 left alone on the card's own curve.
                new ControllerState(Card, 0, ControllerFamily.GraphicsCard, true, false, false,
                    [B(1, "GPU Fan 1", 1450, true), B(2, "GPU Fan 2", 1100, false)], FanSourceIds.GraphicsCard),
            ],
            [
                new GroupState(GustSettings.CaseId, "Case fans", GroupKind.Case, mode, 70, FanCurve.Default, GroupInput.CpuGpuHotter, FanFloors.Case, 70, false,
                    [.. Keys(Trio, 5), .. Keys(Quad1, 5), $"mb|{Board}|0", $"mb|{Board}|2"]),
                new GroupState(GustSettings.PumpId, "Pump", GroupKind.Pump, FanMode.Manual, 100, [new CurvePoint(50, 70), new CurvePoint(80, 100)], GroupInput.CpuGpuHotter, FanFloors.Pump, 100, false,
                    [$"mb|{Board}|1"]),
                new GroupState(GustSettings.GpuId, "Graphics card", GroupKind.Gpu, FanMode.Auto, 100, [new CurvePoint(50, 40), new CurvePoint(80, 100)], GroupInput.Gpu, FanFloors.Case, 100, false, [$"gpu|{Card}|1", $"gpu|{Card}|2"]),
                new GroupState("ctrl-1", "Controller 1", GroupKind.Custom, mode, 60, FanCurve.Default, GroupInput.Gpu, FanFloors.Case, 60, false, Keys(Quad2, 5)),
            ],
            maxNow, lighting, alarms, [new FanAppState("afterburner", "MSI Afterburner", true, autoClose)],
            [new ReadingState("lhm|/intelcpu/0/temperature/0", "CPU Package", 72), new ReadingState("lhm|/nvme/0/temperature/0", "Drive: Samsung SSD 990 PRO", 41)], new Gust.Core.Settings.CaseSetup("lian-li-o11-vision", "dual", "side", new()
            {
                [$"tt|{Quad1}|1"] = "side-1", [$"tt|{Quad1}|2"] = "side-2", [$"tt|{Quad1}|3"] = "side-3", [$"tt|{Quad1}|4"] = "bottom-1",
                [$"tt|{Quad1}|5"] = "bottom-2", [$"tt|{Quad2}|1"] = "bottom-3", [$"tt|{Quad2}|3"] = "rear-1",
            }), groupLooks ?? [], fanLooks ?? []);

        // Made-up speeds for the average line, so it is not flat in the picture.
        IReadOnlyList<ControllerState> Wobble(IReadOnlyList<ControllerState> controllers, int i) =>
            [.. controllers.Select(c => c with { Ports = [.. c.Ports.Select(p => p.Rpm is > 0 ? p with { Rpm = p.Rpm + (int)(60 * Math.Sin(i / 4.0)) + i * 2 } : p)] })];

        var log = new FileLog(directory, "snapshot", "[snapshot]", clock);
        // Controller 1 has a red look of its own; Riing Quad 1's port 3 an amber one.
        KeyedLighting[] groupLooks = [new("ctrl-1", LightingSettings.Default with { Effect = LightEffect.Solid, Color = new Rgb(255, 64, 64) })];
        KeyedLighting[] fanLooks = [new($"tt|{Quad1}|3", LightingSettings.Default with { Effect = LightEffect.Solid, Color = new Rgb(255, 176, 32) })];
        State AllManual(State s) => s with { Groups = [.. s.Groups.Select(g => g with { Mode = FanMode.Manual })] };
        var calm = Make(FanMode.Auto, false, LightingSettings.Default with { Effect = LightEffect.Solid, Color = new Rgb(0x2F, 0x6B, 0xFF) }, []) with { FanApps = [] };
        var busy = Make(FanMode.Auto, false, LightingSettings.Default with { Effect = LightEffect.Solid, Color = new Rgb(94, 230, 196) },
            ["Fan stalled: Riing Quad 2 port 2"], otherWriter: true, groupLooks: groupLooks, fanLooks: fanLooks);
        var shots = new (string Name, State State, ThemeName Theme, ChartRange Range, LightTarget Target)[]
        {
            ("mac-light", calm, ThemeName.MacLight, ChartRange.Live, LightTarget.All),
            ("mac-dark", calm, ThemeName.MacDark, ChartRange.Live, LightTarget.All),
            ("glass-light", calm, ThemeName.GlassLight, ChartRange.Hour1, LightTarget.All),
            ("glass-dark", calm, ThemeName.GlassDark, ChartRange.Hours24, LightTarget.All),
            ("busy", busy, ThemeName.MacDark, ChartRange.Hour1, LightTarget.Fan($"tt|{Quad2}|1")),
            ("manual", AllManual(Make(FanMode.Manual, false, LightingSettings.Default, [])), ThemeName.GlassLight, ChartRange.Live, LightTarget.All),
            ("max", Make(FanMode.Manual, true, LightingSettings.Default with { Effect = LightEffect.Breathing, Color = new Rgb(155, 92, 255) }, [], autoClose: true,
                groupLooks: groupLooks, fanLooks: fanLooks), ThemeName.MacLight, ChartRange.Hours24, LightTarget.Group("ctrl-1")),
        };
        foreach (var (name, state, theme, range, target) in shots)
        {
            var window = new DashboardWindow(_ => true, () => { }, log, clock, System.Drawing.SystemIcons.Application)
            {
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000,
                ShowActivated = false,
            };
            (window.Width, window.Height) = (1280, 900);
            window.SetTheme(theme, save: false); // never touches the saved preference
            window._range = range;
            window._lightTarget = target;
            foreach (var (r, b) in window._rangeButtons) b.IsChecked = r == range;
            window.Show();
            var now = DateTimeOffset.UtcNow;
            // Columns as the state gives them (readings: CPU package, drive; groups: case, pump, graphics card, Controller 1); the drive line shown.
            window._columns.SampleFrom(state, now.AddSeconds(-301));
            window._choice = ChartChoice.Default.WithReading("lhm|/nvme/0/temperature/0", true);
            for (var sec = 300; sec >= 1; sec--)
                window._live.Append(new HistoryChunkSample(now.AddSeconds(-sec), 70 + 8 * Math.Sin(sec / 23.0), 45 + 2 * Math.Cos(sec / 31.0),
                    [1660, 1810, 1450, 1650], [70 + 8 * Math.Sin(sec / 23.0), 41 + Math.Sin(sec / 40.0)]));
            window.OnState(state, canSend: true);
            window.OnHistory(new HistoryReply(Enumerable.Range(0, 8640).Select(i => new HistoryChunkSample(now.AddSeconds(-10 * (8640 - i)),
                62 + 12 * Math.Sin(i / 500.0) + 0.3 * (i % 5), 44 + 6 * Math.Cos(i / 350.0), [1600, 1800, 1500, 1640],
                [62 + 12 * Math.Sin(i / 500.0), 39 + 3 * Math.Sin(i / 900.0)])).ToList(),
                [.. window._columns.Readings.Items], [.. window._columns.Groups.Items]));
            for (var i = 0; i < 40; i++) window.AddSparkPoint(state with { Controllers = Wobble(state.Controllers, i) });
            window.OnState(state, canSend: true);

            void Snap(string file)
            {
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
                foreach (var row in window._rows.Values) row.Advance(1.3);
                window.UpdateLayout();
                Save((FrameworkElement)window.Content, window, Path.Combine(directory, file + ".png"));
            }

            foreach (var section in new[] { Section.Overview, Section.Fans, Section.Lighting, Section.Settings })
            {
                window.ShowSection(section);
                Snap($"{name}-{section.ToString().ToLowerInvariant()}");
            }
            if (name is "mac-light" or "glass-dark")
            {
                window.ShowSection(Section.Settings);
                foreach (var (key, view) in UpdateSnapshotViews())
                {
                    window.ShowUpdate(view);
                    Snap($"{name}-update-{key}");
                }
                window.ShowUpdate(PanelView.Idle);
            }
            // The whole of the two long pages, no scrolling; and the smallest the window goes.
            window.Height = 1700;
            foreach (var section in new[] { Section.Overview, Section.Fans })
            {
                window.ShowSection(section);
                Snap($"{name}-{section.ToString().ToLowerInvariant()}-all");
            }
            (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            window.ShowSection(Section.Overview);
            Snap($"{name}-small");
            window.CloseForGood();
        }
        SaveCaseSnapshots(directory, log, clock, busy); // the state with a group look and a fan look
        return 0;
    }
#endif
}
