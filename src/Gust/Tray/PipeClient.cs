using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Channels;
using Gust.Core.Ipc;
using Gust.Core.Logging;
using Gust.Core.Time;
using Gust.Install;
using Gust.Service;
using Microsoft.Win32.SafeHandles;

namespace Gust.Tray;

/// <summary>
/// The tray end of <c>\\.\pipe\Gust</c> (spec §7 The pipe). While disconnected it tries to connect once a
/// second. Before trusting a pipe it checks that the pipe's server process is the Gust service
/// (<c>GetNamedPipeServerProcessId</c> equals the process id <c>QueryServiceStatusEx</c> reports for the
/// service named Gust); otherwise it disconnects, logs once, and tries again. On connect it sends
/// <c>hello</c> first.
/// <para>
/// All I/O runs on background tasks, never the UI thread. Lines are read with
/// <see cref="BoundedLineReader"/> at <see cref="MessageCodec.MaxLineBytes"/>, and writes go through a
/// bounded queue, so nothing is buffered without limit. Events are raised on the reader's thread: the
/// heartbeat goes straight to the watchdog, and the UI marshals the rest with <c>BeginInvoke</c>.
/// </para>
/// <para>
/// A <c>state</c> whose version is not <see cref="MessageCodec.ProtocolVersion"/> raises
/// <see cref="VersionMismatch"/>; from then on, for that connection, no command is sent (heartbeats are
/// still used, and hello and goodbye, being frozen, still go out).
/// </para>
/// </summary>
internal sealed class PipeClient : IDisposable
{
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);
    private const int ConnectTimeoutMs = 50; // one try per second: the pipe is either there or not
    private const int OutboxLimit = 64;
    private const int V = MessageCodec.ProtocolVersion;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly FileLog _log;
    private readonly IClock _clock;
    private readonly Action<string, Exception> _fatal;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private Session? _session; // under _gate: the trusted connection that said hello
    private Task? _loop;

    public PipeClient(FileLog log, IClock clock, Action<string, Exception> fatal)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(fatal);
        _log = log;
        _clock = clock;
        _fatal = fatal;
    }

    public event Action<Heartbeat>? HeartbeatReceived;
    public event Action<State>? StateReceived;
    /// <summary>One whole <c>getHistory</c> reply, oldest first.</summary>
    public event Action<HistoryReply>? HistoryReceived;
    public event Action? CloseForUpdateReceived;
    /// <summary>The service speaks another protocol version (its <c>v</c>): "restart Gust".</summary>
    public event Action<int>? VersionMismatch;
    public event Action? Disconnected;

    /// <summary>True while connected to a trusted service of the same version (and not saying goodbye).</summary>
    public bool CanSendCommands
    {
        get { lock (_gate) return _session is { VersionMismatch: false, Closing: false }; }
    }

    public void Start()
    {
        if (_loop is not null) throw new InvalidOperationException("Already started.");
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    /// <summary>Queues one command. False (nothing sent) when not connected, the versions differ, the tray is closing, or the queue is full.</summary>
    public bool Send(object command)
    {
        var line = MessageCodec.Encode(command);
        Session? session;
        lock (_gate) session = _session;
        if (session is null || session.VersionMismatch || session.Closing) return false;
        if (session.Outbox.Writer.TryWrite(new Outgoing(line, null))) return true;
        _log.Once("outbox", "A command was dropped: the service is not reading the pipe");
        return false;
    }

    /// <summary>Drops the current connection (the watchdog heard no heartbeat for 5 s); the loop connects again.</summary>
    public void RequestReconnect(string reason)
    {
        Session? session;
        lock (_gate) session = _session;
        if (session is null) return;
        session.EndReason ??= reason;
        CancelQuietly(session.Cancel);
    }

    /// <summary>
    /// Sends <c>goodbye</c> (a clean quit: the service changes nothing) and waits up to
    /// <paramref name="wait"/> for the service to have read it. After it, no command is sent. Safe from any
    /// thread; does nothing when not connected or when goodbye was already sent.
    /// </summary>
    public void SayGoodbye(TimeSpan wait)
    {
        Session? session;
        lock (_gate)
        {
            session = _session;
            if (session is null || session.Closing) return;
            session.Closing = true;
        }
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!session.Outbox.Writer.TryWrite(new Outgoing(MessageCodec.Encode(new Goodbye(V)), written)))
        {
            _log.Error("Could not queue goodbye: the service is not reading the pipe");
            return;
        }
        try
        {
            if (written.Task.Wait(wait)) _log.Info("Said goodbye to the service");
            else _log.Error($"Goodbye was not taken by the service within {wait.TotalSeconds:0.#} s");
        }
        catch (AggregateException) { _log.Error("Goodbye could not be sent"); }
    }

    public void Dispose()
    {
        CancelQuietly(_stop);
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { /* the loop reports its own errors */ }
    }

    // ---- The connect loop ----

    private async Task RunAsync(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var attemptAt = _clock.Now;
                if (TryConnect() is { } stream)
                {
                    if (IsTrusted(stream, out var why))
                    {
                        _log.ClearOnce("trust");
                        await RunSessionAsync(stream, stop).ConfigureAwait(false);
                    }
                    else
                    {
                        _log.Once("trust", $"Refused \\\\.\\pipe\\{PipeServer.PipeName}: {why}; trying again every second");
                        stream.Dispose();
                    }
                }
                var wait = RetryEvery - (_clock.Now - attemptAt);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // the tray is closing
        }
        catch (Exception ex)
        {
            _fatal("pipe client", ex);
        }
    }

    private NamedPipeClientStream? TryConnect()
    {
        // Identification: the server may learn who connected, but can never act as this user.
        var stream = new NamedPipeClientStream(".", PipeServer.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        try
        {
            stream.Connect(ConnectTimeoutMs);
            return stream;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            stream.Dispose();
            _log.Once("connect", $"The Gust service's pipe is not available ({ex.Message}); trying every second");
            return null;
        }
    }

    private async Task RunSessionAsync(NamedPipeClientStream stream, CancellationToken stop)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var session = new Session(stream, cancel);
        // Hello is first in the queue before the session is published, so no command can go ahead of it.
        session.Outbox.Writer.TryWrite(new Outgoing(MessageCodec.Encode(new Hello(V)), null));
        lock (_gate) _session = session;
        _log.ClearOnce("connect");
        _log.Info("Connected to the Gust service (trusted); said hello");

        var writer = WriteLoopAsync(session);
        var assembler = new HistoryAssembler();
        string why;
        try
        {
            var reader = new BoundedLineReader(stream, MessageCodec.MaxLineBytes);
            while (await reader.ReadLineAsync(cancel.Token).ConfigureAwait(false) is { } line)
                Dispatch(session, line, assembler);
            why = "the service closed the pipe";
        }
        catch (LineTooLongException ex)
        {
            why = "the service sent " + ex.Message;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            why = stop.IsCancellationRequested ? "the tray is closing" : session.EndReason ?? ex.Message;
        }
        finally
        {
            lock (_gate) _session = null;
            CancelQuietly(cancel);
            session.Outbox.Writer.TryComplete();
            try { await writer.ConfigureAwait(false); }
            catch (Exception) { /* the writer ends with the session */ }
            stream.Dispose();
        }
        _log.Info($"Disconnected from the Gust service: {why}");
        Disconnected?.Invoke();
    }

    private void Dispatch(Session session, string line, HistoryAssembler assembler)
    {
        var message = MessageCodec.Decode(line, out var error);
        switch (message)
        {
            case Heartbeat h:
                HeartbeatReceived?.Invoke(h);
                break;
            case State s:
                StateReceived?.Invoke(s);
                break;
            case HistoryChunk c:
                if (assembler.Add(c) is { } all) HistoryReceived?.Invoke(all);
                break;
            case CloseForUpdate:
                _log.Info("The service asked the tray to close for an update");
                CloseForUpdateReceived?.Invoke();
                break;
            case null when ProtocolProbe.OtherStateVersion(line) is { } v:
                if (session.VersionMismatch) break;
                session.VersionMismatch = true;
                _log.Error($"The service speaks protocol version {v}, this tray {V}: no commands will be sent; restart Gust");
                VersionMismatch?.Invoke(v);
                break;
            case null:
                _log.Once("badline", $"Ignored a line from the service ({error}); later ones are not logged");
                break;
            default:
                break; // a tray-to-service message coming back: not for the tray
        }
    }

    private static async Task WriteLoopAsync(Session session)
    {
        var ct = session.Cancel.Token;
        try
        {
            await foreach (var item in session.Outbox.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                var bytes = Utf8.GetBytes(item.Line + "\n");
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeout.CancelAfter(WriteTimeout);
                    await session.Stream.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
                }
                if (item.Written is { } written)
                {
                    session.Stream.WaitForPipeDrain(); // goodbye: wait until the service has read it
                    written.TrySetResult();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            CancelQuietly(session.Cancel); // a write that failed or timed out ends the connection
        }
    }

    private static void CancelQuietly(CancellationTokenSource cts)
    {
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { /* already over */ }
    }

    // ---- Trust: the pipe's server must be the Gust service ----

    private static bool IsTrusted(NamedPipeClientStream stream, out string why)
    {
        if (!Native.GetNamedPipeServerProcessId(stream.SafePipeHandle, out var serverPid))
        {
            why = $"could not read the pipe's server process (error {Marshal.GetLastPInvokeError()})";
            return false;
        }
        if (ServiceProcessId(out why) is not { } servicePid) return false;
        if (serverPid != servicePid)
        {
            why = $"the pipe is served by process {serverPid}, not the Gust service (process {servicePid})";
            return false;
        }
        why = "";
        return true;
    }

    /// <summary>The running Gust service's process id, from the service manager (needs no admin); null with the reason otherwise.</summary>
    private static uint? ServiceProcessId(out string why)
    {
        var manager = Native.OpenSCManagerW(null, null, Native.ScManagerConnect);
        if (manager == IntPtr.Zero)
        {
            why = $"could not open the service manager (error {Marshal.GetLastPInvokeError()})";
            return null;
        }
        try
        {
            var service = Native.OpenServiceW(manager, ServiceRegistration.Name, Native.ServiceQueryStatus);
            if (service == IntPtr.Zero)
            {
                var error = Marshal.GetLastPInvokeError();
                why = error == Native.ErrorServiceDoesNotExist
                    ? "the Gust service is not installed"
                    : $"could not open the Gust service (error {error})";
                return null;
            }
            try
            {
                if (!Native.QueryServiceStatusEx(service, Native.ScStatusProcessInfo, out var status,
                        Marshal.SizeOf<Native.ServiceStatusProcess>(), out _))
                {
                    why = $"could not read the Gust service's status (error {Marshal.GetLastPInvokeError()})";
                    return null;
                }
                if (status.ProcessId == 0)
                {
                    why = "the Gust service is not running";
                    return null;
                }
                why = "";
                return status.ProcessId;
            }
            finally
            {
                if (!Native.CloseServiceHandle(service)) { /* nothing more to do with it */ }
            }
        }
        finally
        {
            if (!Native.CloseServiceHandle(manager)) { /* nothing more to do with it */ }
        }
    }

    private sealed record Outgoing(string Line, TaskCompletionSource? Written);

    private sealed class Session(NamedPipeClientStream stream, CancellationTokenSource cancel)
    {
        public NamedPipeClientStream Stream { get; } = stream;
        public CancellationTokenSource Cancel { get; } = cancel;
        public Channel<Outgoing> Outbox { get; } = Channel.CreateBounded<Outgoing>(
            new BoundedChannelOptions(OutboxLimit) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        public volatile bool VersionMismatch;
        public volatile bool Closing;
        public volatile string? EndReason;
    }

    private static class Native
    {
        public const uint ScManagerConnect = 0x0001;
        public const uint ServiceQueryStatus = 0x0004;
        public const int ScStatusProcessInfo = 0;
        public const int ErrorServiceDoesNotExist = 1060;

        [StructLayout(LayoutKind.Sequential)]
        public struct ServiceStatusProcess
        {
            public uint ServiceType;
            public uint CurrentState;
            public uint ControlsAccepted;
            public uint Win32ExitCode;
            public uint ServiceSpecificExitCode;
            public uint CheckPoint;
            public uint WaitHint;
            public uint ProcessId;
            public uint ServiceFlags;
        }

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        public static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        public static extern IntPtr OpenServiceW(IntPtr manager, string serviceName, uint desiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool QueryServiceStatusEx(IntPtr service, int infoLevel, out ServiceStatusProcess buffer, int bufferSize, out int bytesNeeded);

        [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseServiceHandle(IntPtr handle);
    }
}
