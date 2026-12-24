using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Settings;
using Gust.Core.Tray;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using LightEffect = Gust.Core.Lighting.Effect;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Gust.Tray.Ui;

/// <summary>
/// The window's frame (spec "Window looks"): the sidebar's pages, the round window buttons, and the Overview page's own parts (the
/// temperature words, the average speed, the fan group list and the all-fans lighting box). They send the same commands as the pages
/// they stand for, so floors, fail-safes and refusals are the same.
/// </summary>
internal sealed partial class DashboardWindow
{
    internal enum Section
    {
        Overview,
        Fans,
        Lighting,
        Case,
        Settings,
    }

    private const int SparkPoints = 120;

    private readonly Dictionary<Section, RadioButton> _nav = [];
    private readonly Dictionary<string, OverviewRow> _overviewRows = new(StringComparer.Ordinal);
    private readonly List<Button> _overviewSwatches = [];
    private readonly List<double> _spark = [];
    private string _overviewLayout = "";
    private Section _section = Section.Overview;
    private CommitSlider? _overviewBrightness;
    private CommitSlider? _overviewSpeed;

    private static string SectionName(Section s) => s == Section.Case ? "Case in 3D" : s.ToString();

    private void SetUpShell()
    {
        foreach (var (section, icon, colour) in new[]
        {
            (Section.Overview, "OverviewIcon", "#007AFF"), (Section.Fans, "FanIcon", "#30B0C7"), (Section.Lighting, "LightIcon", "#FF9500"),
            (Section.Case, "CubeIcon", "#AF52DE"), (Section.Settings, "GearIcon", "#8E8E93"),
        })
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(Tile(icon, colour, 22));
            content.Children.Add(new TextBlock { Text = SectionName(section), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var item = new RadioButton { Style = (Style)FindResource("Nav"), Content = content, GroupName = "section", IsChecked = section == _section };
            System.Windows.Automation.AutomationProperties.SetName(item, SectionName(section));
            WindowChrome.SetIsHitTestVisibleInChrome(item, true);
            var s = section;
            // Checked, not Click: a screen reader selects an item without clicking it.
            item.Checked += (_, _) => { if (s != _section) ShowSection(s); };
            // The 3D view exists in the AI build only: SetUpCaseView shows its item.
            if (section == Section.Case) item.Visibility = Visibility.Collapsed;
            _nav[section] = item;
            NavList.Children.Add(item);
        }

        MaximiseButton.Click += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        // A window without the system frame hangs over the screen's edges while maximised: pull its content back in.
        StateChanged += (_, _) => Root.Margin = new Thickness(WindowState == WindowState.Maximized ? 8 : 0);

        BuildSpeedChoices();

        // The Overview's lighting box always means "All fans"; one group or one fan is set on the Lighting page.
        foreach (var choice in ColourDot.Choices)
        {
            var color = choice.Color;
            var dot = ColourDot.Make(choice, 20, new Thickness(7, 0, 0, 6), () => SendAllLighting(l => l with { Color = new Rgb(color.R, color.G, color.B) }));
            _overviewSwatches.Add(dot);
            OverviewSwatches.Children.Add(dot);
        }
        foreach (var effect in Enum.GetValues<LightEffect>()) OverviewEffect.Items.Add(new ComboBoxItem { Content = EffectName(effect), Tag = effect });
        // A closed list that has the keyboard changes its choice on the mouse wheel. Here that would restyle every fan while the user
        // only meant to scroll the page, so the wheel scrolls the page instead.
        OverviewEffect.PreviewMouseWheel += (_, e) =>
        {
            if (OverviewEffect.IsDropDownOpen) return;
            e.Handled = true;
            PageOverview.ScrollToVerticalOffset(PageOverview.VerticalOffset - e.Delta * 0.4);
        };
        // The same for the keyboard: a closed list also steps through its choices on the arrow keys and on typed letters. Here the
        // arrows open the list instead, so nothing is sent until a choice is made.
        OverviewEffect.IsTextSearchEnabled = false;
        OverviewEffect.PreviewKeyDown += (_, e) =>
        {
            if (OverviewEffect.IsDropDownOpen) return;
            if (e.Key is Key.Up or Key.Down or Key.Space or Key.Enter) OverviewEffect.IsDropDownOpen = true;
            else if (e.Key is not (Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)) return;
            e.Handled = true;
        };
        OverviewEffect.SelectionChanged += (_, _) =>
        {
            if (!_updating && OverviewEffect.SelectedItem is ComboBoxItem { Tag: LightEffect e }) SendAllLighting(l => l with { Effect = e });
        };
        _overviewBrightness = new CommitSlider(OverviewBrightness, _clock, v => SendAllLighting(l => l with { BrightnessPercent = v })) { OnlyChanges = true };
        _overviewSpeed = new CommitSlider(OverviewSpeed, _clock, v => SendAllLighting(l => l with { Speed = v })) { OnlyChanges = true };
    }

    /// <summary>A rounded colour square with a white icon, as in the sidebar and the fan list.</summary>
    private Border Tile(string icon, string colour, double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new Path
        {
            Data = (Geometry)FindResource(icon), Stroke = System.Windows.Media.Brushes.White, StrokeThickness = 1.9,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        });
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.28), VerticalAlignment = VerticalAlignment.Center,
            Background = Palette.Brush((Color)System.Windows.Media.ColorConverter.ConvertFromString(colour)),
            Child = new Viewbox { Width = size * 0.68, Height = size * 0.68, Child = canvas },
        };
    }

    /// <summary>Shows one page. The 3D view is made on the way in and dropped on the way out.</summary>
    internal void ShowSection(Section section)
    {
        if (section == Section.Case)
        {
            OpenCase();
            if (!CaseIsOpen) section = _section; // the standard build has no 3D view
        }
        else CloseCase();
        _section = section;
        foreach (var (s, item) in _nav) item.IsChecked = s == section;
        PageTitle.Text = SectionName(section);
        PageOverview.Visibility = Shown(section == Section.Overview);
        PageFans.Visibility = Shown(section == Section.Fans);
        PageLighting.Visibility = Shown(section == Section.Lighting);
        PageSettings.Visibility = Shown(section == Section.Settings);
        Page.Visibility = section == Section.Case ? Visibility.Hidden : Visibility.Visible;
        CaseHost.Visibility = Shown(section == Section.Case);
        // The mode buttons sit with the panel they change.
        ViewCase.Visibility = Shown(CaseAvailable && section is Section.Overview or Section.Fans);
        UpdateSpinning();
    }

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>True once the AI build has wired its 3D view.</summary>
    private bool CaseAvailable => _nav.TryGetValue(Section.Case, out var item) && item.Visibility == Visibility.Visible;

    // The 3D view: filled in by DashboardWindow.CaseView.cs, which only the AI build compiles.
    partial void OpenCase();
    partial void CloseCase();

    private bool CaseIsOpen => CaseSlotHost.Child is not null;

    private void SendAllLighting(Func<LightingSettings, LightingSettings> change) =>
        SendIfState(s => TrayCommands.LightingFor(s, LightTarget.All, change(TrayLighting.View(s, LightTarget.All).Look)));

    // ---- Overview ----

    private readonly Dictionary<SpeedChoice, RadioButton> _speedButtons = [];

    private void BuildSpeedChoices()
    {
        foreach (var choice in SpeedChoices.All)
        {
            var text = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            text.Children.Add(new TextBlock { Text = choice.ToString(), FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            text.Children.Add(new TextBlock { Text = SpeedChoices.Hint(choice), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 2) });
            var button = new RadioButton { Style = (Style)FindResource("Chip"), Content = text, GroupName = "speed" };
            System.Windows.Automation.AutomationProperties.SetName(button, $"{choice}, {SpeedChoices.Hint(choice)}");
            button.Click += (_, _) => { if (!SendIfState(s => TrayCommands.Speed(s, choice))) Render(); }; // not sent: show the real one again
            _speedButtons[choice] = button;
            SpeedChoicesRow.Children.Add(button);
        }
    }

    private void RenderSpeed(State s)
    {
        var now = SpeedChoices.Current(s);
        foreach (var (choice, button) in _speedButtons) button.IsChecked = choice == now;
        SpeedExplain.Text = SpeedChoices.Explain(now);
        SpeedNow.Text = SpeedChoices.Now(s);
    }

    private void ClearSpeed()
    {
        foreach (var button in _speedButtons.Values) button.IsChecked = false;
        SpeedExplain.Text = "Waiting for the Gust service…";
        SpeedNow.Text = "";
    }

    private void RenderOverview(State s)
    {
        var rpms = GroupView.FanSpeeds(s);
        AverageRpm.Text = rpms.Count == 0 ? "--" : rpms.Average().ToString("N0", CultureInfo.CurrentCulture);
        SpinningCount.Text = rpms.Count == 0 ? "No fan is reporting a speed yet" : $"{rpms.Count} {(rpms.Count == 1 ? "fan" : "fans")} spinning";
        RpmSpark.SetValues(_spark);

        CpuWord.Text = TempWord(Finite(s.CpuC));
        GpuWord.Text = TempWord(Finite(s.GpuC));

        RenderSpeed(s);

        var rows = GroupView.Rows(s).Select(r => (Row: r, Fans: StateView.SpinningFanCount(r.Group, s))).Where(x => x.Fans > 0).ToList();
        var layout = string.Join("|", rows.Select(x => $"{x.Row.Group.Id}:{x.Row.Group.Kind}"));
        if (layout != _overviewLayout || OverviewGroups.Children.Count == 0)
        {
            _overviewLayout = layout;
            OverviewGroups.Children.Clear();
            _overviewRows.Clear();
            foreach (var (row, _) in rows)
            {
                var line = new OverviewRow(this, row.Group.Kind);
                _overviewRows[row.Group.Id] = line;
                OverviewGroups.Children.Add(line.Root);
            }
            if (rows.Count == 0)
            {
                var none = new TextBlock { Text = "No fans found yet.", FontSize = 12.5, Margin = new Thickness(6, 4, 6, 4), Foreground = Palette.Brush(Palette.Muted) };
                OverviewGroups.Children.Add(none);
            }
        }
        foreach (var (row, fans) in rows) _overviewRows[row.Group.Id].Show(row, fans, StateView.RunsAny(s, row.Group));

        OverviewLighting.IsEnabled = _canSend;
        var look = TrayLighting.View(s, LightTarget.All).Look;
        var current = Color.FromRgb(look.Color.R, look.Color.G, look.Color.B);
        foreach (var dot in _overviewSwatches) dot.BorderBrush = Palette.Brush((Color)dot.Tag == current ? Palette.Text : Palette.Line);
        if (!OverviewEffect.IsDropDownOpen)
            OverviewEffect.SelectedItem = OverviewEffect.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (LightEffect)i.Tag == look.Effect);
        _overviewBrightness!.ShowServiceValue(look.BrightnessPercent);
        _overviewSpeed!.ShowServiceValue(look.Speed);
        var own = s.GroupLighting.Count + s.FanLighting.Count;
        OverviewLightNote.Text = own == 0 ? ""
            : $"{own} {(own == 1 ? "group or fan has" : "groups or fans have")} a look of their own. A change here sets every fan to this look.";
        OverviewLightNote.Visibility = Shown(own > 0);
    }

    private static string TempWord(double? c) => c switch
    {
        null => "No reading",
        < 60 => "Cool",
        < 80 => "Warm",
        _ => "Hot",
    };

    /// <summary>The average speed's little line: one point per state while the window is open.</summary>
    private void AddSparkPoint(State s)
    {
        var rpms = GroupView.FanSpeeds(s);
        if (rpms.Count == 0) return;
        _spark.Add(rpms.Average());
        if (_spark.Count > SparkPoints) _spark.RemoveAt(0);
    }

    /// <summary>Forgets the line once there is no state: an old one would look live.</summary>
    private void ClearSpark()
    {
        _spark.Clear();
        RpmSpark.SetValues(_spark);
    }

    /// <summary>One fan group in the Overview's list: its icon, name, size and speed. A click opens the Fans page.</summary>
    private sealed class OverviewRow
    {
        private readonly TextBlock _name = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold };
        private readonly TextBlock _detail = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _value = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };

        public Button Root { get; }

        public OverviewRow(DashboardWindow owner, GroupKind kind)
        {
            var (icon, colour) = kind switch
            {
                GroupKind.Pump => ("PumpIcon", "#007AFF"),
                GroupKind.Gpu => ("CardIcon", "#34C759"),
                GroupKind.Custom => ("FanIcon", "#AF52DE"),
                _ => ("FanIcon", "#30B0C7"),
            };
            var grid = new Grid();
            foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            grid.Children.Add(owner.Tile(icon, colour, 28));
            var text = new StackPanel { Margin = new Thickness(12, 0, 8, 0) };
            text.Children.Add(_name);
            text.Children.Add(_detail);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            Grid.SetColumn(_value, 2);
            grid.Children.Add(_value);
            var chevron = new TextBlock { Text = "›", FontSize = 18, Margin = new Thickness(10, -3, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            chevron.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Grid.SetColumn(chevron, 3);
            grid.Children.Add(chevron);
            Root = new Button { Style = (Style)owner.FindResource("ListRow"), Content = grid, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Root.Click += (_, _) => owner.ShowSection(Section.Fans);
        }

        public void Show(GroupRow row, int fanCount, bool run)
        {
            var g = row.Group;
            _name.Text = g.Name;
            _detail.Text = g.InputMissing ? $"No {GroupView.InputText(g.Input)} reading: running at 100%"
                : $"{fanCount} {(fanCount == 1 ? "fan" : "fans")}" + (row.AverageRpm is { } avg ? $" · {avg:N0} rpm" : "");
            _detail.SetResourceReference(TextBlock.ForegroundProperty, g.InputMissing ? "Hot" : "Muted");
            _value.Text = run ? $"{g.TargetPercent}%" : "Left alone";
            _value.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            System.Windows.Automation.AutomationProperties.SetName(Root, $"{_name.Text}, {_detail.Text}, {_value.Text}. Open Fans.");
        }
    }
}
