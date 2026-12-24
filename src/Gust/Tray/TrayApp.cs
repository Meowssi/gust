using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Gust.Core;
using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Ipc;
using Gust.Core.Logging;
using Gust.Core.Safety;
using Gust.Core.Time;
using Gust.Core.Tray;
using Gust.Install;
using Gust.Update;
using Microsoft.Win32;

namespace Gust.Tray;

/// <summary>
/// The Gust tray (spec §7, §8 Tray): one per logged-on user, unelevated. It owns the notification-area icon,
/// the pipe client, the tray watchdog and the window, and marshals every pipe and watchdog event onto the UI
/// thread with <c>BeginInvoke</c>. Quit, a session ending and the installer's <c>closeForUpdate</c> all
/// send <c>goodbye</c> first, so the service changes nothing; a tray that vanishes without it leaves the
/// service holding every fan at 100% until a tray says hello again.
/// </summary>
internal sealed class TrayApp : ApplicationContext
{
    public const string MutexName = @"Local\GustTray";
    public const string ShowEventName = @"Local\GustTrayShow";
    private static readonly TimeSpan GoodbyeWait = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LogKeep = TimeSpan.FromDays(7);
    private const int BalloonMs = 8000;
    private const string UpdateSeen = "UpdateSeen"; // the id of the last update result announced
    private static readonly TimeSpan UpdateLookFor = TimeSpan.FromMinutes(10);

    private static TrayApp? _current;
    private static FileLog? _fatalLog;
    private static int _fatalOnce;

    private readonly IClock _clock;
    private readonly FileLog _log;
    private readonly Control _ui = new();
    private readonly Icon _normalIcon;
    private readonly Icon _alarmIcon;
    private readonly NotifyIcon _notify;
    private readonly ContextMenuStrip _menu = new();
    private readonly ToolStripMenuItem _modeManual = new("Manual");
    private readonly ToolStripMenuItem _modeAuto = new("Auto");
    private readonly ToolStripMenuItem _mode = new("Mode");
    private readonly ToolStripMenuItem _maxNow = new("Max now");
    private readonly PipeClient _pipe;
    private readonly TrayWatchdog _watchdog;
    private readonly RegisteredWaitHandle _showWait;
    private Ui.DashboardWindow? _form;
    private State? _state;
    private bool _versionMismatch;
    private RescueStatus _rescue = RescueStatus.Idle;
    private IReadOnlyList<string> _shownAlarms = [];
    private bool _quitting;
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 5000 };
    private TimeSpan _updateUntil;
    private bool _awaitingUpdate;
    private string? _updateBefore; // the result that was there before this tray started an update

    /// <summary>
    /// Runs the tray if no other tray runs for this user; otherwise asks that one to show its window and
    /// returns 0 at once.
    /// </summary>
    public static int RunSingleInstance(IControllerDiscovery discovery, string logDirectory)
    {
        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            try
            {
                using var show = EventWaitHandle.OpenExisting(ShowEventName);
                show.Set();
            }
            catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
            {
                // the running tray is just starting or ending; nothing to show
            }
            return 0;
        }

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var clock = new SystemClock();
        var log = new FileLog(logDirectory, "tray", "[Gust tray]", clock);
        _fatalLog = log;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TrayApp(discovery, log, clock, showEvent));
        return 0;
    }

    /// <summary>The tray's log folder, <c>%LOCALAPPDATA%\Gust\logs</c>.</summary>
    public static string DefaultLogDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Gust", "logs");

    /// <summary>
    /// The tray's unhandled-error path (any thread): log, say goodbye if connected, exit with code 1. The service
    /// is unaffected.
    /// </summary>
    public static void Fatal(string where, Exception ex)
    {
        if (Interlocked.Exchange(ref _fatalOnce, 1) == 1) return;
        try
        {
            var log = _fatalLog ?? new FileLog(DefaultLogDirectory, "tray", "[Gust tray]", new SystemClock());
            log.Error($"Unhandled error ({where}); the tray exits: {ex}");
            _current?._pipe.SayGoodbye(GoodbyeWait);
        }
        finally
        {
            Environment.Exit(1);
        }
    }

    private TrayApp(IControllerDiscovery discovery, FileLog log, IClock clock, EventWaitHandle showEvent)
    {
        _clock = clock;
        _log = log;
        _log.PruneOlderThan(LogKeep);
        _log.Info($"Tray started (process {Environment.ProcessId}, version {BuildInfo.Version})");

        _ = _ui.Handle; // the marshalling target, created on this (the UI) thread

        // Drawn once; the icon only switches between them.
        _normalIcon = DrawIcon(Color.FromArgb(0, 120, 215));
        _alarmIcon = DrawIcon(Color.FromArgb(210, 30, 30));

        var open = new ToolStripMenuItem("Open", null, (_, _) => ShowWindow());
        _modeManual.Click += (_, _) => SendFromState(s => TrayCommands.Mode(s, FanMode.Manual));
        _modeAuto.Click += (_, _) => SendFromState(s => TrayCommands.Mode(s, FanMode.Auto));
        _mode.DropDownItems.AddRange([_modeManual, _modeAuto]);
        _maxNow.Click += (_, _) => SendFromState(s => TrayCommands.MaxNowSwitch(s, !s.MaxNow));
        var quit = new ToolStripMenuItem("Quit", null, (_, _) => Quit("Quit chosen from the tray menu"));
        _menu.Items.AddRange([open, _mode, _maxNow, new ToolStripSeparator(), quit]);
        _menu.Opening += (_, _) => UpdateMenu();

        _notify = new NotifyIcon
        {
            Icon = _normalIcon,
            Text = TrayText.Tooltip(null, false),
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notify.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };

        _pipe = new PipeClient(_log, _clock, Fatal);
        _watchdog = new TrayWatchdog(discovery, _log, _clock, Fatal);

        // The watchdog hears heartbeats and disconnects on the pipe's thread, not through the UI.
        _pipe.HeartbeatReceived += _watchdog.OnHeartbeat;
        _pipe.Disconnected += () =>
        {
            _watchdog.OnDisconnected();
            Post(OnDisconnected);
        };
        _pipe.StateReceived += s => Post(() => OnState(s));
        _pipe.HistoryReceived += h => Post(() => _form?.OnHistory(h));
        _pipe.CloseForUpdateReceived += () => Post(() => Quit("the installer is updating Gust"));
        _pipe.VersionMismatch += _ => Post(OnVersionMismatch);
        _watchdog.ReconnectNeeded += () => _pipe.RequestReconnect("no heartbeat for 5 s");
        _watchdog.StatusChanged += s => Post(() => OnRescue(s));

        SystemEvents.SessionEnding += OnSessionEnding;
        _showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => Post(ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);

        _current = this;
        _watchdog.Start();
        _pipe.Start();

        _updateTimer.Tick += (_, _) => LookAtUpdate();
        WatchUpdate(awaiting: false, before: null); // an update that has just run, or is still being checked
    }

    // ---- What became of an update ----

    /// <param name="awaiting">This tray has just handed an update over.</param>
    private void WatchUpdate(bool awaiting, string? before)
    {
        _awaitingUpdate = awaiting;
        _updateBefore = before;
        _updateUntil = _clock.Now + UpdateLookFor;
        _updateTimer.Start();
        LookAtUpdate();
    }

    private void LookAtUpdate()
    {
        if (_quitting) return;
        var result = UpdateResult.Load(UpdateTrust.Paths.Result);
        var seen = Ui.Themes.LoadPreference(UpdateSeen);
        if (ResultNotice.KeepLooking(result, _awaitingUpdate ? _updateBefore : seen, _awaitingUpdate) && _clock.Now < _updateUntil) return;
        _updateTimer.Stop();
        var line = ResultNotice.For(result, seen, UpdateTrust.InstalledNow());
        if (line is not null)
        {
            _log.Info($"Update result: {line}");
            Balloon("Gust", line, ToolTipIcon.Info);
            if (Ui.Themes.SavePreference(UpdateSeen, result!.Id) is { } error) _log.Error($"Could not save that the update was announced: {error}");
        }
        if (!_awaitingUpdate) return;
        _awaitingUpdate = false;
        Ui.DashboardWindow.UpdateIsOver(line is null ? PanelView.Idle : PanelView.Said(line));
    }

    // ---- Events, on the UI thread ----

    private void OnState(State state)
    {
        if (_quitting) return;
        _state = state;
        var fresh = TrayText.NewAlarms(_shownAlarms, state.Alarms).Where(TrayText.IsAlarm).ToList();
        _shownAlarms = state.Alarms;
        if (fresh.Count > 0) Balloon("Gust", string.Join("\n", fresh), ToolTipIcon.Warning);
        UpdateIndicators();
        _form?.OnState(state, _pipe.CanSendCommands);
    }

    private void OnDisconnected()
    {
        if (_quitting) return;
        _state = null;
        _versionMismatch = false;
        UpdateIndicators();
        _form?.OnDisconnected();
    }

    private void OnVersionMismatch()
    {
        if (_quitting) return;
        _versionMismatch = true;
        Balloon("Gust was updated", "Gust was updated — restart Gust", ToolTipIcon.Info);
        UpdateIndicators();
        _form?.OnVersionMismatch();
    }

    private void OnRescue(RescueStatus status)
    {
        if (_quitting) return;
        _rescue = status;
        if (status.Active)
        {
            var what = status.AllFans ? "every fan" : "the fans of controller(s) " + string.Join(", ", status.Keys);
            Balloon("Gust: fans at 100%", $"The Gust service is not protecting. The tray is writing 100% to {what} every 2 seconds.", ToolTipIcon.Error);
        }
        UpdateIndicators();
        _form?.OnRescue(status);
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        _log.Info($"Windows is ending the session ({e.Reason})");
        _pipe.SayGoodbye(GoodbyeWait);
        Post(() => Quit("the Windows session is ending"));
    }

    // ---- Indicators ----

    private void UpdateIndicators()
    {
        var red = _rescue.Active || (_state?.Alarms.Any(TrayText.IsAlarm) ?? false);
        var icon = red ? _alarmIcon : _normalIcon;
        if (!ReferenceEquals(_notify.Icon, icon)) _notify.Icon = icon;
        var tip = _versionMismatch ? "Gust was updated: restart Gust" : TrayText.Tooltip(_state, _rescue.Active);
        if (_notify.Text != tip) _notify.Text = tip;
    }

    private void UpdateMenu()
    {
        var s = _state;
        var canSend = s is not null && _pipe.CanSendCommands;
        _mode.Enabled = canSend;
        _maxNow.Enabled = canSend;
        var mode = s is null ? null : StateView.OverallMode(s); // null when the groups disagree: neither is ticked
        _modeManual.Checked = s is { MaxNow: false } && mode == FanMode.Manual;
        _modeAuto.Checked = s is { MaxNow: false } && mode == FanMode.Auto;
        _maxNow.Checked = s?.MaxNow ?? false;
    }

    private void Balloon(string title, string text, ToolTipIcon icon)
    {
        if (text.Length > 250) text = text[..250];
        _notify.ShowBalloonTip(BalloonMs, title, text, icon);
    }

    // ---- Commands and the window ----

    private void SendFromState(Func<State, IReadOnlyList<object>> build)
    {
        if (_state is not { } s || !_pipe.CanSendCommands) return;
        SendAll(build(s));
    }

    /// <summary>False when a command could not be queued; the ones after it are then not sent.</summary>
    private bool SendAll(IReadOnlyList<object> commands)
    {
        foreach (var command in commands)
        {
            if (!_pipe.Send(command))
            {
                _log.Error($"Could not send {command.GetType().Name}: not connected to the service");
                return false; // the rest depend on it (setMode comes before the speed)
            }
        }
        return true;
    }

    private void ShowWindow()
    {
        if (_quitting) return;
        if (_form is null)
        {
            var form = new Ui.DashboardWindow(SendAll, () => _pipe.Send(new GetHistory(MessageCodec.ProtocolVersion)), _log, _clock, _normalIcon);
            // A closed window is gone for good (its memory is freed); the next open makes a new one.
            form.Closed += (_, _) =>
            {
                if (ReferenceEquals(_form, form)) _form = null;
                // Once per close, not on a timer: hand the window's memory back now rather than at some later GC.
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
            };
            form.UpdateHandedOver = before => WatchUpdate(awaiting: true, before);
            _form = form;
            if (_versionMismatch) _form.OnVersionMismatch();
            if (_state is not null) _form.OnState(_state, _pipe.CanSendCommands);
            _form.OnRescue(_rescue);
        }
        _form.Show();
        if (_form.WindowState == System.Windows.WindowState.Minimized) _form.WindowState = System.Windows.WindowState.Normal;
        _form.Activate();
    }

    private void Quit(string reason)
    {
        if (_quitting) return;
        _quitting = true;
        _log.Info($"Tray quitting: {reason}");
        _pipe.SayGoodbye(GoodbyeWait);
        ExitThread();
    }

    /// <summary>Marshals onto the UI thread; dropped once the tray is shutting down.</summary>
    private void Post(Action action)
    {
        try
        {
            if (!_ui.IsDisposed && _ui.IsHandleCreated) _ui.BeginInvoke(action);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // the tray is closing
        }
    }

    protected override void ExitThreadCore()
    {
        _quitting = true;
        SystemEvents.SessionEnding -= OnSessionEnding;
        _showWait.Unregister(null);
        _watchdog.Dispose();
        _pipe.Dispose();
        _notify.Visible = false;
        _notify.Dispose();
        _updateTimer.Dispose();
        _form?.CloseForGood();
        _menu.Dispose();
        _ui.Dispose();
        _normalIcon.Dispose();
        _alarmIcon.Dispose();
        _log.Info("Tray stopped");
        _current = null;
        base.ExitThreadCore();
    }

    // ---- The icon ----

    /// <summary>A round fan badge in <paramref name="fill"/>: a disc with three white blades.</summary>
    private static Icon DrawIcon(Color fill)
    {
        var size = SystemInformation.SmallIconSize;
        using var bitmap = new Bitmap(size.Width, size.Height);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            var w = size.Width - 1f;
            var h = size.Height - 1f;
            using var disc = new SolidBrush(fill);
            using var blade = new SolidBrush(Color.White);
            g.FillEllipse(disc, 0, 0, w, h);
            var inset = w * 0.16f;
            for (var k = 0; k < 3; k++)
                g.FillPie(blade, inset, inset, w - 2 * inset, h - 2 * inset, k * 120f - 90f, 55f);
            g.FillEllipse(disc, w * 0.4f, h * 0.4f, w * 0.2f, h * 0.2f);
        }
        var handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            Native.DestroyIcon(handle);
        }
    }

    private static class Native
    {
        [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr icon);
    }
}

#if DEBUG
/// <summary>Debug builds only (<c>--tray-smoke</c>): a discovery that finds no controllers, so a smoke run of the tray can never write to a device.</summary>
internal sealed class NoControllersDiscovery : IControllerDiscovery
{
    public IReadOnlyList<ControllerInfo> Enumerate() => [];

    public IFanController Open(ControllerInfo info, bool sendInit) =>
        throw new IOException("smoke run: no controllers are opened");
}
#endif
