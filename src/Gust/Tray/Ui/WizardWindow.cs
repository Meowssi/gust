using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Gust.Core.Cases;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Settings;
using LightEffect = Gust.Core.Lighting.Effect;
using Gust.Core.Tray;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Gust.Tray.Ui;

/// <summary>
/// The setup wizard (spec §11). It opens over the dashboard, can be skipped at every step, and only sends the commands the window
/// already knows (case, slot, group, hand over, lighting). This version has no "find this fan" step that lights or spins one fan: that
/// needs a service command that writes to devices, so fans are placed from what the user knows, in the 3D view.
/// Steps: found, parts, pumps, hand over, lighting; the AI build adds "your case" and "place your fans" (the 3D view) after parts,
/// from <c>WizardWindow.CaseView.cs</c>.
/// </summary>
internal sealed partial class WizardWindow : Window
{
    private enum Kind { Found, Parts, Case, Place, Pumps, HandOver, Lighting }

    private static readonly (Kind Kind, string Name)[] Steps =
    [
        (Kind.Found, "What we found"),
        (Kind.Parts, "Your parts"),
#if GUST_AI
        (Kind.Case, "Your case"),
        (Kind.Place, "Place your fans"),
#endif
        (Kind.Pumps, "Pumps"),
        (Kind.HandOver, "Hand fans to Gust"),
        (Kind.Lighting, "Lighting"),
    ];

    public static readonly string[] StepNames = [.. Steps.Select(s => s.Name)];

    private readonly Func<Func<State, IReadOnlyList<object>>, bool> _send;
    private readonly Func<string, bool> _ask;
    private readonly Action _done;
    private readonly ContentControl _body = new();
    private readonly TextBlock _title = new();
    private readonly TextBlock _stepText = new();
    private readonly Button _back = new() { Content = "Back" };
    private readonly Button _next = new() { Content = "Next" };
    private readonly Button _skip = new() { Content = "Skip setup" };
    private State? _state;
    private PartList _parts = PartList.Empty;
    private CaseMatch? _match;
    private readonly HashSet<string> _pumps = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenHeaders = new(StringComparer.Ordinal); // the headers Gust has made its pump guess for
    private readonly HashSet<string> _movedHeaders = new(StringComparer.Ordinal); // the headers the Pumps step has sent a move for
    private readonly HashSet<string> _switched = new(StringComparer.Ordinal); // the headers whose switch the user pressed: never guessed again
    private string _pasted = ""; // the list last read
    private string _draft = "";  // what is in the box, kept when the step is left

    public int Step { get; private set; }

    // The 3D view's two steps; empty in the standard build.
    partial void SaveShownCase();
    partial void DropCaseView();
    partial void UpdateCaseView(State s);

    public WizardWindow(Func<Func<State, IReadOnlyList<object>>, bool> send, Func<string, bool> ask, ResourceDictionary theme, Action done)
    {
        _send = send;
        _ask = ask;
        _done = done;
        Title = "Set up your fans";
        Width = 1040; Height = 780; MinWidth = 900; MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Resources.MergedDictionaries.Add(theme);
        SetResourceReference(BackgroundProperty, "Page");
        UseLayoutRounding = true;
        FontFamily = Palette.Body;

        var root = new Grid { Margin = new Thickness(14, 6, 14, 4) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new StackPanel();
        _title.FontSize = 22; _title.FontFamily = Palette.Display; _title.FontWeight = FontWeights.SemiBold;
        _title.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        _stepText.FontSize = 12.5; _stepText.Margin = new Thickness(0, 4, 0, 14);
        _stepText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        head.Children.Add(_title);
        head.Children.Add(_stepText);
        root.Children.Add(head);

        Grid.SetRow(_body, 1);
        root.Children.Add(_body);

        var buttons = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(_skip);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(_back);
        right.Children.Add(_next);
        buttons.Children.Add(left);
        buttons.Children.Add(right);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);
        // On a card, so the words read on the glass looks' colourful page too.
        var card = new Border { Child = root, Margin = new Thickness(12) };
        Content = card;

        Loaded += (_, _) =>
        {
            card.Style = (Style)FindResource("PanelBorder");
            _skip.Style = (Style)FindResource("Ghost");
            _back.Style = (Style)FindResource("Ghost");
            _next.Style = (Style)FindResource("Primary");
            _back.Margin = new Thickness(0, 0, 8, 0);
            ShowStep(0);
        };
        _back.Click += (_, _) => ShowStep(Step - 1);
        _next.Click += (_, _) =>
        {
            // Leaving the case step with the case not saved yet saves the one shown (placing fans needs it).
            if (Steps[Step].Kind == Kind.Case) SaveShownCase();
            // Next confirms the ticks, the ones Gust made too. Not sent: stay here, or a pump could later run as a case fan.
            if (Steps[Step].Kind == Kind.Pumps && _pumps.Count > 0 && !_send(st => TrayCommands.ConfirmPumps(st, _pumps)))
            {
                _stepText.Text = "Your pumps were not saved: Gust could not reach its service. Press Next to try again, or skip setup.";
                _stepText.SetResourceReference(TextBlock.ForegroundProperty, "Hot");
                return;
            }
            if (Steps[Step].Kind == Kind.Pumps) _movedHeaders.UnionWith(_pumps);
            if (Step == StepNames.Length - 1) Close(); else ShowStep(Step + 1);
        };
        _skip.Click += (_, _) => Close();
        Closed += (_, _) => { DropCaseView(); _done(); };
    }

    public void OnState(State s)
    {
        _state = s;
        UpdateCaseView(s);
        var sig = string.Join(';', s.Controllers.SelectMany(c => c.Ports.Select(x => $"{c.Key}{x.Port}{x.Controlled}{x.Releasing}{x.NoFan}{c.Gone}"))) + s.Case?.CaseId + s.Case?.Design?.CaseName;
        var changed = sig != _signature;
        _signature = sig;
        // The steps that show counts, the case or switches are redrawn when those change (not every second: that would eat a click).
        if (!changed || !IsLoaded || Steps[Step].Kind is not (Kind.Found or Kind.Case or Kind.Pumps or Kind.HandOver)) return;
        // The keyboard stays on the same switch.
        var key = (System.Windows.Input.Keyboard.FocusedElement as FrameworkElement)?.Tag as string;
        var at = (_body.Content as ScrollViewer)?.VerticalOffset ?? 0;
        ShowStep(Step);
        if (_body.Content is not ScrollViewer { Content: StackPanel step } scroll) return;
        scroll.ScrollToVerticalOffset(at);
        // Once it is on screen: before that nothing can take the keyboard.
        if (key is not null && step.Children.OfType<CheckBox>().FirstOrDefault(b => b.Tag as string == key) is { } same)
            same.Loaded += (_, _) => same.Focus();
    }

    private string _signature = "";

    /// <summary>Shows a step (clamped). Public so the snapshot can walk every step.</summary>
    public void ShowStep(int step)
    {
        Step = Math.Clamp(step, 0, StepNames.Length - 1);
        DropCaseView();
        _title.Text = StepNames[Step];
        _stepText.Text = $"Step {Step + 1} of {StepNames.Length}. You can skip at any step; skipping leaves motherboard and graphics card fans on their own control.";
        _stepText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        _back.IsEnabled = Step > 0;
        _next.Content = Step == StepNames.Length - 1 ? "Done" : "Next";
        _body.Content = Steps[Step].Kind switch
        {
            Kind.Found => Found(),
            Kind.Parts => Parts(),
#if GUST_AI
            Kind.Case => CaseStep(),
            Kind.Place => Place(),
#endif
            Kind.Pumps => Pumps(),
            Kind.HandOver => HandOver(),
            _ => Lighting(),
        };
        // A long list scrolls: every switch that Next confirms can be seen. "Place your fans" sizes itself to the window.
        if (_body.Content is StackPanel list)
        {
            _body.Content = null;
            _body.Content = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        }
        if (_state is { } s) UpdateCaseView(s);
    }

    // ---- Steps ----

    private UIElement Found()
    {
        var p = new StackPanel();
        if (_state is not { } s) { p.Children.Add(Note("Waiting for the Gust service…")); return p; }
        var fans = CaseFans.List(s);
        int Count(string src) => s.Controllers.Where(c => c.Source == src && !c.Gone).SelectMany(c => c.Ports).Count(x => !x.NoFan);
        var usb = fans.Count(f => f.HasLights);
        p.Children.Add(Big($"{fans.Count} fans"));
        p.Children.Add(Line($"USB controllers (Thermaltake): {usb} fans on {s.Controllers.Count(c => c.Source == FanSourceIds.Thermaltake && !c.Gone)} controllers"));
        p.Children.Add(Line($"Motherboard: {Count(FanSourceIds.Motherboard)} headers with a fan" + (s.BoardFansAvailable ? "" : " (the board's fans can't be read here)")));
        p.Children.Add(Line($"Graphics card: {Count(FanSourceIds.GraphicsCard)} fans"));
        if (s.PawnIoMissing) p.Children.Add(Note("CPU temperature and motherboard fans need the PawnIO driver. Run the Gust installer again to add it."));
#if GUST_AI
        p.Children.Add(Note("Gust reads this from your PC on its own. It cannot see your case, your cooler, or where each fan sits: the next steps ask."));
#else
        p.Children.Add(Note("Gust reads this from your PC on its own. It cannot see your cooler or which header has a pump: the next steps ask."));
#endif
        return p;
    }

    private UIElement Parts()
    {
        var p = new StackPanel();
#if GUST_AI
        p.Children.Add(Note("Optional. Paste the text of your PCPartPicker list (the list page's text export). \"Read my list\" sends nothing: Gust reads it on this PC, to guess your case and cooler. \"Build my case with AI\" sends the list to Anthropic with your own API key, and only after you press the button there."));
#else
        p.Children.Add(Note("Optional. Paste the text of your PCPartPicker list (the list page's text export). Nothing is sent anywhere: Gust only reads what you paste, to guess your cooler."));
#endif
        var box = new TextBox { AcceptsReturn = true, Height = 200, Margin = new Thickness(0, 12, 0, 0), Text = _draft, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 13, TextWrapping = TextWrapping.NoWrap };
        box.SetResourceReference(BackgroundProperty, "Raised");
        box.SetResourceReference(ForegroundProperty, "Text");
        box.SetResourceReference(Border.BorderBrushProperty, "Line");
        box.TextChanged += (_, _) => _draft = box.Text;
        System.Windows.Automation.AutomationProperties.SetName(box, "Parts list");
        p.Children.Add(box);
        var result = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        var read = new Button { Content = "Read my list", Style = (Style)FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        read.Click += (_, _) =>
        {
            _pasted = box.Text;
            // The guesses are made again; what the user switched stays.
            _pumps.RemoveWhere(k => !_switched.Contains(k));
            _seenHeaders.RemoveWhere(k => !_switched.Contains(k)); // a new list can change which headers look like pumps
            _parts = PartListParser.Parse(_pasted);
            _match = _parts.Case is { } c ? CaseFinder.Match(c.Name) : null;
            ShowResult(result);
        };
#if GUST_AI
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        read.Margin = new Thickness(0);
        row.Children.Add(read);
        var ai = new Button { Content = "Build my case with AI…", Style = (Style)FindResource("Ghost"), Margin = new Thickness(10, 0, 0, 0) };
        ai.Click += (_, _) => BuildWithAi();
        row.Children.Add(ai);
        p.Children.Add(row);
#else
        p.Children.Add(read);
#endif
        p.Children.Add(result);
        ShowResult(result);
        return p;
    }

    private void ShowResult(StackPanel result)
    {
        result.Children.Clear();
        if (_pasted.Trim().Length == 0) return;
        if (_parts.Case is null && _parts.Cooler is null && _parts.FanCount == 0)
        {
            result.Children.Add(Note("Nothing readable in that. You can skip this step."));
            return;
        }
#if GUST_AI
        if (_parts.Case is { } c)
            result.Children.Add(Line(_match is { Case: { } known } ? $"Case: {c.Name} (we know it: {known.Name})" : $"Case: {c.Name} (not in our table; the nearest shape is {CaseTemplates.Find(_match?.Template)?.Name.ToLowerInvariant()})"));
#else
        if (_parts.Case is { } c) result.Children.Add(Line($"Case: {c.Name}"));
#endif
        if (_parts.Cooler is { } cooler)
            result.Children.Add(Line($"Cooler: {cooler.Name}" + (_parts.CoolerIsLiquid ? " (liquid: its pump is probably on the CPU or pump header)" : "")));
        if (_parts.FanCount > 0)
        {
            var found = _state is { } s ? CaseFans.List(s).Count : 0;
            result.Children.Add(Line($"Case fans on the list: {_parts.FanCount}. Gust found {found} fans in total."));
        }
        if (_parts.NotUsed.Count > 0)
            result.Children.Add(Note($"Not used ({_parts.NotUsed.Count}): " + string.Join("; ", _parts.NotUsed.Take(6)) + (_parts.NotUsed.Count > 6 ? "; …" : "")));
#if GUST_AI
        result.Children.Add(Note("Nothing here changes how your fans are controlled. You confirm the case on the next step."));
#else
        result.Children.Add(Note("Nothing here changes how your fans are controlled."));
#endif
    }

    private UIElement Pumps()
    {
        var p = new StackPanel();
        p.Children.Add(Note("Tick the headers that have a pump on them. A pump never goes below 70% and sits in the Pump group. Headers whose name says pump or AIO are ticked for you, and so is the CPU header when your cooler is liquid. Gust never treats a header it is unsure about as a plain case fan, so check each one."));
        if (_state is not { } s) return p;
        var rows = StateView.BoardFans(s).Where(r => !r.Gone).ToList();
        if (rows.Count == 0) { p.Children.Add(Note("No motherboard fan headers found.")); return p; }
        // Each header is guessed once, also one that turns up while the step is open; after that the user's switch decides.
        var suspects = PumpGuess.Suspects(s, _parts.CoolerIsLiquid);
        foreach (var r in rows)
            if (_seenHeaders.Add(r.FanKey) && suspects.Contains(r.FanKey)) _pumps.Add(r.FanKey);
        foreach (var r in rows)
        {
            var box = new CheckBox { Content = $"{r.Name}" + (r.Rpm is { } rpm ? $"  ·  {rpm:N0} rpm" : "  ·  no reading"), Style = (Style)FindResource("Switch"), Margin = new Thickness(0, 12, 0, 0), IsChecked = _pumps.Contains(r.FanKey), Tag = r.FanKey };
            box.SetResourceReference(ForegroundProperty, "Text");
            var (key, name) = (r.FanKey, r.Name);
            // Ticking puts the header in the Pump group now (70% floor); unticking puts it back in Case fans. Nothing is handed over here.
            box.Click += (_, _) =>
            {
                var on = box.IsChecked == true;
                if (!on && _state is { } now
                    // A move just sent may not be in the state yet: a header named like a pump is then asked about all the same.
                    && (StateView.PumpLeavesPumpGroup(now, key, GustSettings.CaseId) || _movedHeaders.Contains(key) && PumpGuess.NamedLikePump(name))
                    && !_ask(TrayText.PumpMoveWarning)
                    || !_send(st => TrayCommands.SetPump(st, key, on, _movedHeaders.Contains(key))))
                {
                    box.IsChecked = !on; // kept, or not sent: the switch shows what is true
                    return;
                }
                _movedHeaders.Add(key);
                _switched.Add(key);
                if (on) _pumps.Add(key); else _pumps.Remove(key);
                // The step may have been drawn again behind the question, with the old choice.
                if (!box.IsLoaded && Steps[Step].Kind == Kind.Pumps) ShowStep(Step);
            };
            p.Children.Add(box);
        }
        p.Children.Add(Note("A ticked header goes in the Pump group. Nothing is handed to Gust until the next step."));
        return p;
    }

    private UIElement HandOver()
    {
        var p = new StackPanel();
        p.Children.Add(Note("Every motherboard and graphics card fan starts on its own hardware control. Switch a fan on here to let Gust run it. Off is the default."));
        if (_state is not { } s) return p;
        var rows = StateView.ChipFans(s, FanSourceIds.Motherboard).Concat(StateView.ChipFans(s, FanSourceIds.GraphicsCard)).Where(r => !r.Gone && r.CanControl).ToList();
        if (rows.Count == 0) { p.Children.Add(Note("No motherboard or graphics card fan can be controlled here.")); return p; }
        var all = new Button { Content = "Control them all with safe curves", Style = (Style)FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 4) };
        all.Click += (_, _) =>
        {
            var pumps = _pumps.ToList();
            _send(st => TrayCommands.HandOverAll(st, pumps));
        };
        p.Children.Add(all);
        p.Children.Add(Note("Pumps you ticked run at 100%, unless you changed their pump group: then they follow that group. The other fans follow their group's curve, and nothing runs below its floor."));
        foreach (var r in rows)
        {
            var on = r.Controlled && !r.Releasing;
            var box = new CheckBox { Content = $"{r.Name}" + (_pumps.Contains(r.FanKey) ? "  (pump)" : ""), Style = (Style)FindResource("Switch"), Margin = new Thickness(0, 12, 0, 0), IsChecked = on, Tag = r.FanKey };
            box.SetResourceReference(ForegroundProperty, "Text");
            var key = r.FanKey;
            box.Click += (_, _) =>
            {
                var want = box.IsChecked == true;
                var pump = _pumps.Contains(key);
                // Giving a fan back asks first, as the main window does.
                if (!want && _state is { } now && TrayText.HandBackQuestion(StateView.ChipFan(now, key)) is { } question && !_ask(question)
                    || !_send(st => want && pump ? [.. TrayCommands.SetPump(st, key, true), .. TrayCommands.HandOver(st, key, true)] : TrayCommands.HandOver(st, key, want)))
                    box.IsChecked = !want;
            };
            p.Children.Add(box);
        }
        p.Children.Add(Note("If another fan app (MSI Afterburner, FanControl…) drives the same fans, the window will say so. Closing it is always your choice."));
        return p;
    }

    private UIElement Lighting()
    {
        var p = new StackPanel();
        if (_state is { } s && CaseFans.List(s).All(f => !f.HasLights))
        {
            p.Children.Add(Note("None of your fans have lights Gust can drive. Nothing to set here."));
            return p;
        }
#if GUST_AI
        p.Children.Add(Note("Pick one colour for every fan, or close this window and use the 3D view. Your lighting is not changed unless you pick one here."));
#else
        p.Children.Add(Note("Pick one colour for every fan, or close this window and set lighting on the main page. Your lighting is not changed unless you pick one here."));
#endif
        var row = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        foreach (var choice in ColourDot.Choices)
        {
            var c = choice.Color;
            row.Children.Add(ColourDot.Make(choice, 34, new Thickness(0, 0, 12, 0),
                () => _send(st => TrayCommands.Lighting(st, st.Lighting with { Effect = LightEffect.Solid, Color = new Rgb(c.R, c.G, c.B) }))));
        }
        p.Children.Add(row);
        return p;
    }

    // ---- Small text helpers ----

    private TextBlock Note(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return t;
    }

    private TextBlock Line(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        return t;
    }

    private TextBlock Big(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 40, FontFamily = Palette.Display, FontWeight = FontWeights.SemiBold };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        return t;
    }
}
