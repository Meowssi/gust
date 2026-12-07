using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Gust.Core.Engine;
using Gust.Core.Ipc;
using Gust.Core.Logging;
using Gust.Core.Time;

namespace Gust.Service;

/// <summary>
/// The service end of <c>\\.\pipe\Gust</c> (spec §7 The pipe): up to 4 clients, one task each. Access:
/// SYSTEM and Administrators full control, locally logged-on users (INTERACTIVE) read/write. The first
/// instance is created with FirstPipeInstance, so the service fails rather than join a pipe someone else made.
/// <para>
/// Per client: a heartbeat then a state every 1 s from the moment it connects; each line it sends is decoded
/// with <see cref="MessageCodec"/>. Commands count only after <c>hello</c> (earlier ones are ignored, logged
/// once per client) and go to <see cref="GustEngine.Apply"/>; <c>getHistory</c> is answered with
/// <c>historyChunk</c> lines. A line over <see cref="MessageCodec.MaxLineBytes"/> bytes disconnects the
/// client (logged), so nothing is buffered without limit. A client that said hello and is lost without
/// <c>goodbye</c> calls <see cref="GustEngine.OnTrayLostWithoutGoodbye"/>; one that never said hello is not
/// a tray and changes nothing.
/// </para>
/// <para>
/// When the pipe cannot be created or served, the engine holds every fan at 100%
/// (<see cref="GustEngine.SetPipeHealthy"/>), the failure is logged once, and it is retried every 5 s. A client
/// that drops before its accept finishes (broken pipe, no data, not connected) is not a pipe failure: that
/// instance is disposed and the next accepted, with no hold.
/// </para>
/// </summary>
public sealed class PipeServer
{
    public const string PipeName = "Gust";
    private const int MaxClients = 4;
    private static readonly TimeSpan SendEvery = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly GustEngine _engine;
    private readonly FileLog _log;
    private readonly IClock _clock;
    private readonly Action<string, Exception> _fatal;
    private readonly SemaphoreSlim _slots = new(MaxClients, MaxClients);
    private readonly ConcurrentDictionary<int, Client> _clients = new();
    private int _live;      // pipe instances created and not yet disposed
    private int _nextId;

    /// <param name="fatal">The service's unhandled-error path, for an exception that is not a client going away.</param>
    public PipeServer(GustEngine engine, FileLog log, IClock clock, Action<string, Exception> fatal)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(fatal);
        _engine = engine;
        _log = log;
        _clock = clock;
        _fatal = fatal;
    }

    /// <summary>Accepts clients until <paramref name="ct"/> is cancelled. Runs on the pipe thread.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var security = Security();
        while (!ct.IsCancellationRequested)
        {
            try { await _slots.WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            NamedPipeServerStream? server = null;
            try
            {
                var first = Volatile.Read(ref _live) == 0;
                server = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, MaxClients, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None), 0, 0, security);
                Interlocked.Increment(ref _live);
                _engine.SetPipeHealthy(true);
                _log.ClearOnce("pipe");
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Release(server);
                return;
            }
            catch (IOException ex) when (server is not null && IsClientDropped(ex))
            {
                // A client connected and went away before the accept finished: its doing, not a pipe failure.
                // Dispose and accept again, with no 100% hold (a user must not be able to toggle the fans this way).
                Release(server);
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                Release(server);
                _engine.SetPipeHealthy(false);
                _log.Once("pipe", $"Pipe {PipeName} could not be served: {ex.Message}; retrying every 5 s");
                try { await Task.Delay(RetryEvery, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }

            var id = Interlocked.Increment(ref _nextId);
            var connected = server;
            _ = Task.Run(() => ServeAsync(id, connected, ct), CancellationToken.None);
        }
    }

    /// <summary>Sends <c>closeForUpdate</c> to every connected client (the installer's update path). Returns at once.</summary>
    public void BroadcastCloseForUpdate()
    {
        var line = MessageCodec.Encode(new CloseForUpdate(MessageCodec.ProtocolVersion));
        foreach (var client in _clients.Values)
            _ = SendQuietlyAsync(client, line);
    }

    private async Task SendQuietlyAsync(Client client, string line)
    {
        try { await WriteLineAsync(client, line, client.Cancel.Token).ConfigureAwait(false); }
        catch (Exception ex) when (IsGoneError(ex)) { CancelQuietly(client); }
    }

    /// <summary>Ends the client; one already finished (its token source disposed) is left alone.</summary>
    private static void CancelQuietly(Client client)
    {
        try { client.Cancel.Cancel(); }
        catch (ObjectDisposedException) { /* already gone */ }
    }

    private async Task ServeAsync(int id, NamedPipeServerStream stream, CancellationToken serverCt)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        var client = new Client(id, stream, cancel);
        _clients[id] = client;
        var hello = false;
        var goodbye = false;
        Task sender = Task.CompletedTask;
        try
        {
            sender = SendLoopAsync(client);
            var reader = new LineReader(stream, MessageCodec.MaxLineBytes);
            var loggedBadLine = false;
            var loggedBeforeHello = false;
            while (await reader.ReadLineAsync(cancel.Token).ConfigureAwait(false) is { } line)
            {
                var message = MessageCodec.Decode(line, out var error);
                if (message is null)
                {
                    if (!loggedBadLine) _log.Error($"Pipe client {id}: ignored a line it sent ({error}); later ones from it are not logged");
                    loggedBadLine = true;
                    continue;
                }
                if (message is Hello)
                {
                    hello = true;
                    _engine.OnTrayHello();
                    continue;
                }
                if (!hello)
                {
                    if (!loggedBeforeHello) _log.Error($"Pipe client {id}: ignored {message.GetType().Name} sent before hello; later ones from it are not logged");
                    loggedBeforeHello = true;
                    continue;
                }
                if (message is Goodbye)
                {
                    goodbye = true;
                    _engine.OnTrayGoodbye();
                    continue;
                }
                _engine.Apply(message);
                if (message is GetHistory) await SendHistoryAsync(client).ConfigureAwait(false);
            }
        }
        catch (LineTooLongException ex)
        {
            _log.Error($"Pipe client {id} disconnected: {ex.Message}");
        }
        catch (Exception ex) when (IsGoneError(ex))
        {
            // the client went away (or the service is stopping)
        }
        catch (Exception ex)
        {
            _fatal("pipe client", ex);
        }
        finally
        {
            cancel.Cancel();
            try { await sender.ConfigureAwait(false); }
            catch (Exception) { /* the sender reports its own errors */ }
            _clients.TryRemove(id, out _);
            Release(stream);
        }
        if (hello && !goodbye && !serverCt.IsCancellationRequested) _engine.OnTrayLostWithoutGoodbye();
    }

    /// <summary>A heartbeat then a state every 1 s on a deadline (no drift). Heartbeat first: it never takes the engine's lock.</summary>
    private async Task SendLoopAsync(Client client)
    {
        var ct = client.Cancel.Token;
        try
        {
            var next = _clock.Now;
            while (!ct.IsCancellationRequested)
            {
                await WriteLineAsync(client, MessageCodec.Encode(_engine.BuildHeartbeat()), ct).ConfigureAwait(false);
                await WriteLineAsync(client, MessageCodec.Encode(_engine.BuildState()), ct).ConfigureAwait(false);
                next += SendEvery;
                var now = _clock.Now;
                if (next < now) next = now; // fell behind: carry on from now, no burst
                await Task.Delay(next - now, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (IsGoneError(ex))
        {
            CancelQuietly(client); // a write that failed or timed out ends the client
        }
        catch (Exception ex)
        {
            CancelQuietly(client);
            _fatal("pipe sender", ex);
        }
    }

    /// <summary>Every history sample as <see cref="HistoryChunker"/> lines (≤ 200 samples and ≤ MaxLineBytes each; the last has final: true).</summary>
    private async Task SendHistoryAsync(Client client)
    {
        var (samples, readings, groups) = _engine.GetHistoryWithColumns();
        foreach (var line in HistoryChunker.Lines(samples, readings, groups))
            await WriteLineAsync(client, line, client.Cancel.Token).ConfigureAwait(false);
    }

    /// <summary>One line plus "\n", one writer at a time; a client that does not take it within 5 s is cut off.</summary>
    private static async Task WriteLineAsync(Client client, string line, CancellationToken ct)
    {
        var bytes = Utf8.GetBytes(line + "\n");
        await client.WriteLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(WriteTimeout);
            await client.Stream.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
        }
        finally { client.WriteLock.Release(); }
    }

    /// <summary>ERROR_BROKEN_PIPE (109), ERROR_NO_DATA (232) or ERROR_PIPE_NOT_CONNECTED (233): the client closed its end.</summary>
    private static bool IsClientDropped(IOException ex)
    {
        const int Win32Facility = unchecked((int)0x80070000);
        var hr = ex.HResult;
        if ((hr & unchecked((int)0xFFFF0000)) != Win32Facility) return false;
        return (hr & 0xFFFF) is 109 or 232 or 233;
    }

    private static bool IsGoneError(Exception ex) => ex is IOException or ObjectDisposedException or OperationCanceledException;

    private void Release(NamedPipeServerStream? stream)
    {
        if (stream is null)
        {
            _slots.Release();
            return;
        }
        try { stream.Dispose(); }
        catch (Exception) { /* a broken pipe may fail to close cleanly; it is gone either way */ }
        Interlocked.Decrement(ref _live);
        _slots.Release();
    }

    private static PipeSecurity Security()
    {
        var s = new PipeSecurity();
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return s;
    }

    private sealed class Client(int id, NamedPipeServerStream stream, CancellationTokenSource cancel)
    {
        public int Id { get; } = id;
        public NamedPipeServerStream Stream { get; } = stream;
        public CancellationTokenSource Cancel { get; } = cancel;
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
    }

    private sealed class LineTooLongException(string message) : Exception(message);

    /// <summary>Reads "\n"-terminated UTF-8 lines (a trailing "\r" is dropped); a line longer than the limit throws instead of growing.</summary>
    private sealed class LineReader(Stream stream, int maxLineBytes)
    {
        private readonly byte[] _buffer = new byte[4096];
        private readonly MemoryStream _line = new();
        private int _start;
        private int _end;

        /// <summary>The next line, or null when the client closed the pipe.</summary>
        public async Task<string?> ReadLineAsync(CancellationToken ct)
        {
            while (true)
            {
                var newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
                var take = (newline < 0 ? _end : newline) - _start;
                if (_line.Length + take > maxLineBytes + 1) // + 1: room for a "\r" that is dropped
                    throw new LineTooLongException($"sent a line over {maxLineBytes} bytes");
                _line.Write(_buffer, _start, take);
                if (newline >= 0)
                {
                    _start = newline + 1;
                    var bytes = _line.GetBuffer().AsSpan(0, (int)_line.Length);
                    if (bytes.Length > 0 && bytes[^1] == (byte)'\r') bytes = bytes[..^1];
                    if (bytes.Length > maxLineBytes) throw new LineTooLongException($"sent a line over {maxLineBytes} bytes");
                    var text = Utf8.GetString(bytes);
                    _line.SetLength(0);
                    return text;
                }
                _start = 0;
                _end = await stream.ReadAsync(_buffer, ct).ConfigureAwait(false);
                if (_end == 0) return null;
            }
        }
    }
}
