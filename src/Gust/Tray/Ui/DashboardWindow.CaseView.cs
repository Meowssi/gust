using System.Windows;
using Gust.Ai;
using Gust.Core.Ipc;

namespace Gust.Tray.Ui;

/// <summary>The 3D case view over the dashboard (spec §10). Compiled into the AI build only.</summary>
internal sealed partial class DashboardWindow
{
    private CaseView? _caseView;
    private AiCaseWindow? _ai;

    /// <summary>
    /// Opens "Build my case with AI". One at a time. The dashboard owns it even when the wizard asked, so closing the wizard does
    /// not cancel a build the user is paying for.
    /// </summary>
    internal void OpenAiWindow(string pasted)
    {
        if (_ai is { } open) { open.UseList(pasted); open.Activate(); return; }
        var ai = new AiCaseWindow(new AiKeyStore(AiKeyStore.DefaultPath), SendIfState, Ask, Resources, _log, pasted) { Owner = this };
        ai.Closed += (_, _) => _ai = null;
        _ai = ai;
        ai.Show();
    }

    partial void SetUpCaseView()
    {
        _nav[Section.Case].Visibility = Visibility.Visible;
        ViewCase.Click += (_, _) => ShowSection(Section.Case);
        ShowSection(_section);
    }

    partial void OpenCase() => OpenCaseView();

    partial void CloseCase() => CloseCaseView();

    /// <summary>
    /// Makes the 3D view. It is made now, and dropped when another page is picked, so nothing 3D exists while it is closed.
    /// <see cref="ShowSection"/> puts it on screen.
    /// </summary>
    private void OpenCaseView()
    {
        if (_caseView is not null) return;
        _caseView = new CaseView(SendIfState, () => OpenAiWindow(""), _clock, Resources);
        CaseSlotHost.Child = _caseView;
        if (_state is { } s) _caseView.Update(s);
    }

    private void CloseCaseView()
    {
        CaseSlotHost.Child = null;
        _caseView?.Stage.Dispose(); // the engine goes now, not whenever the view is collected
        _caseView = null;
    }

    partial void UpdateCaseView(State s) => _caseView?.Update(s);

    partial void ClearCaseView() => _caseView?.OnDisconnected();

    partial void FindCloseQuestion(ref string? question) => question = _ai?.CloseQuestion;

    partial void LetAiWindowClose() => _ai?.CloseWithoutAsking();

#if DEBUG
    /// <summary>
    /// Debug builds only: the 3D view with nothing selected, one fan selected, and no case chosen. Each is two files, because the
    /// engine's picture is not part of the window's own drawing: the window, and "-3d" for the picture.
    /// </summary>
    static partial void SaveCaseViewSnapshots(string directory, DashboardWindow window, State state)
    {
        window.ShowSection(Section.Case);
        Shoot(window, directory, "case-view");
        window._caseView!.Select($"tt|{state.Controllers[1].Key}|3"); // the fan with its own look
        Shoot(window, directory, "case-detail");
        // No case chosen yet, with an alarm up: the banner sits above the view, and the side says to pick a case.
        window.OnState(state with { Case = null, Alarms = ["Emergency temperature: all fans 100%"] }, canSend: true);
        Shoot(window, directory, "case-nocase");
        window.ShowSection(Section.Overview);
        SaveAiSnapshots(directory, window, state);
    }

    /// <summary>Lets the window and the engine work until <paramref name="done"/>, or for at most <paramref name="seconds"/>.</summary>
    private static void Pump(Func<bool> done, double seconds)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) => { if (done() || watch.Elapsed.TotalSeconds > seconds) frame.Continue = false; };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static void Shoot(DashboardWindow window, string directory, string name, double? yaw = null, double pitch = 0)
    {
        var stage = window._caseView!.Stage;
        var drawn = false;
        void Done() => drawn = true;
        stage.Drawn += Done;
        window.UpdateLayout();
        Pump(() => drawn || stage.Failed, 20);
        stage.Drawn -= Done;
        window._log.Info($"[snapshot] {name}: " + (drawn ? "drawn" : stage.Failed ? "the 3D view failed" : "not redrawn"));
        if (yaw is { } turn) stage.Look(turn, pitch);
        Pump(() => false, 0.6);
        var capture = stage.SaveAsync(Path.Combine(directory, name + "-3d.png"));
        Pump(() => capture.IsCompleted, 10);
        Save(window.Root, window, Path.Combine(directory, name + ".png"));
    }

    /// <summary>
    /// Debug builds only: an AI model (an O11 Vision with a 360 side radiator, 3 bottom fans and 1 rear fan), from the default angle,
    /// from the side and from below; and the AI window with that model as its answer. Nothing is sent and no real key is touched.
    /// </summary>
    private static void SaveAiSnapshots(string directory, DashboardWindow window, State state)
    {
        const string o11 = """
            {"caseName":"Lian Li O11 Vision","widthMm":305,"heightMm":482,"depthMm":462,"dualChamber":true,"rearChamberWidthMm":105,
             "glass":["left","front","top"],"psuShroud":false,"motherboard":"atx","cooler":"aio",
             "radiator":{"face":"side","lengthMm":360,"fanSizeMm":120},"gpu":{"lengthMm":304,"heightMm":137,"thicknessMm":40,"fans":3},"ramSticks":4,
             "mounts":[{"face":"bottom","sizeMm":120,"x":90,"y":18,"z":340},{"face":"bottom","sizeMm":120,"x":90,"y":18,"z":215},
              {"face":"bottom","sizeMm":120,"x":90,"y":18,"z":90},{"face":"side","sizeMm":120,"x":154,"y":110,"z":392},
              {"face":"side","sizeMm":120,"x":154,"y":232,"z":392},{"face":"side","sizeMm":120,"x":154,"y":354,"z":392},
              {"face":"rear","sizeMm":120,"x":90,"y":380,"z":18}]}
            """;
        var design = Gust.Core.Cases.CaseDesignRules.Parse(o11, out var notes, out var error) ?? throw new InvalidOperationException(error);
        var fans = state.Controllers[1].Key;
        var other = state.Controllers[2].Key;
        var placed = new Dictionary<string, string>
        {
            [$"tt|{fans}|1"] = "side-1", [$"tt|{fans}|2"] = "side-2", [$"tt|{fans}|3"] = "side-3", [$"tt|{fans}|4"] = "bottom-1",
            [$"tt|{fans}|5"] = "bottom-2", [$"tt|{other}|1"] = "bottom-3", [$"tt|{other}|3"] = "rear-1",
        };
        var shown = state with { Case = new Gust.Core.Settings.CaseSetup("ai", "dual", "side", placed, design), Alarms = [] };
        window.OnState(shown, canSend: true);
        window.ShowSection(Section.Case);
        Shoot(window, directory, "ai-case");
        window._caseView!.Select($"tt|{fans}|2");
        Shoot(window, directory, "ai-case-side", yaw: 0, pitch: 0.05);
        window._caseView.Select();
        Shoot(window, directory, "ai-case-under", yaw: 0.6, pitch: -0.3);
        // Fans on both sides of the radiator, with a back fan, a front fan and the graphics card selected; then seen from behind.
        var both = new Dictionary<string, string>(placed) { [$"tt|{other}|2"] = "side-b1", [$"tt|{other}|4"] = "side-b2", [$"tt|{other}|5"] = "side-b3" };
        window.OnState(shown with { Case = shown.Case! with { Slots = both, BothSides = true } }, canSend: true);
        window._caseView.Select([$"tt|{other}|2", $"tt|{fans}|1", .. Gust.Core.Tray.CaseFans.List(state).Select(f => f.Key).Where(Gust.Core.Tray.CaseFans.OnCard)]);
        Shoot(window, directory, "ai-case-both", yaw: 0.38, pitch: 0.22);
        var (yaw, pitch) = CaseView.Behind("side");
        Shoot(window, directory, "ai-case-back", yaw, pitch);
        // The smallest the window goes: the picture must still have room above the lighting strip.
        var (wide, high) = (window.Width, window.Height);
        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        window._caseView.Select($"tt|{fans}|2");
        Shoot(window, directory, "ai-case-small", yaw: 0.38, pitch: 0.22);
        (window.Width, window.Height) = (wide, high);
        window.ShowSection(Section.Overview);

        var ai = new AiCaseWindow(new AiKeyStore(Path.Combine(directory, "no-such-key.bin")), _ => true, _ => true, window.Resources, window._log,
            "Case: Lian Li O11 Vision\nCPU Cooler: Thermaltake TH360 360 mm")
        {
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false,
        };
        ai.Height = 1000;
        ai.Show();
        ai.ShowResult(new AiCaseResult(design, notes, null));
        ai.UpdateLayout();
        ai.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
        Save((FrameworkElement)ai.Content, ai, Path.Combine(directory, "ai-window.png"));
        ai.Close();
    }
#endif
}
