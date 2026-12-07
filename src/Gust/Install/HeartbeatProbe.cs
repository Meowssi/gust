using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Gust.Core.Ipc;
using Microsoft.Win32.SafeHandles;

namespace Gust.Install;

/// <summary>
/// Listens to the service's heartbeats for the update's health check. It only reads and never says hello, so the service does
/// not take it for a tray. The pipe must belong to the service's own process, and the server may not act as this
/// (elevated) program: anyone can make a pipe of that name while the service is down.
/// </summary>
internal sealed class HeartbeatProbe : IDisposable
{
    private static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(500);

    private readonly Func<int?> _servicePid;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _reading;
    private Heartbeat? _latest;

    public HeartbeatProbe(Func<int?> servicePid)
    {
        _servicePid = servicePid;
        _reading = Task.Run(ReadAsync);
    }

    /// <summary>The newest heartbeat since the last call, or null.</summary>
    public Heartbeat? Take() => Interlocked.Exchange(ref _latest, null);

    private async Task ReadAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", Service.PipeServer.PipeName, PipeDirection.In, PipeOptions.Asynchronous,
                    TokenImpersonationLevel.Identification);
                await pipe.ConnectAsync(1000, _stop.Token).ConfigureAwait(false);
                if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var server) && server == _servicePid())
                    await ReadLinesAsync(pipe).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
            {
                // not there yet, or gone: the judge sees the silence
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try { await Task.Delay(Retry, _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task ReadLinesAsync(Stream pipe)
    {
        using var reader = new StreamReader(pipe, new UTF8Encoding(false));
        var line = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), _stop.Token).ConfigureAwait(false)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] != '\n')
                {
                    if (line.Length > MessageCodec.MaxLineBytes) return;
                    line.Append(buffer[i]);
                    continue;
                }
                var text = line.ToString();
                line.Clear();
                if (text.StartsWith("{\"type\":\"heartbeat\"", StringComparison.Ordinal) && MessageCodec.Decode(text, out _) is Heartbeat beat)
                    Volatile.Write(ref _latest, beat);
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _reading.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { /* it was only listening */ }
        _stop.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
}
