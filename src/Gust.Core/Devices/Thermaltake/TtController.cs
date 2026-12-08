namespace Gust.Core.Devices.Thermaltake;

/// <summary>A Riing Quad, Trio or Plus controller on top of its <see cref="DeviceQueue"/>.</summary>
public sealed class TtController : IFanController
{
    private readonly DeviceQueue _queue;

    /// <summary>When <paramref name="sendInit"/>, queues Init once (Fan priority, no reply expected).</summary>
    public TtController(ControllerInfo info, DeviceQueue queue, bool sendInit)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(queue);
        Info = info;
        _queue = queue;
        if (sendInit)
            _ = _queue.RequestAsync(TtProtocol.Init(info.OutputReportLength), RequestPriority.Fan, expectReply: false, CancellationToken.None);
    }

    public ControllerInfo Info { get; }

    public TimeSpan? LastGoodRoundTrip => _queue.LastGoodRoundTrip;

    public bool IsStuck => _queue.IsStuck;

    public async Task<FanReading?> ReadFanAsync(int port, RequestPriority p, CancellationToken ct)
    {
        var reply = await _queue.RequestAsync(TtProtocol.ReadFan(port, Info.OutputReportLength), p, expectReply: true, ct).ConfigureAwait(false);
        return reply is null ? null : TtProtocol.ParseFanReply(reply, port);
    }

    public async Task<bool> SetSpeedAsync(int port, int percent, RequestPriority p, CancellationToken ct) =>
        (await SetSpeedExplainedAsync(port, percent, p, ct).ConfigureAwait(false)).Acked;

    public async Task<SpeedWrite> SetSpeedExplainedAsync(int port, int percent, RequestPriority p, CancellationToken ct)
    {
        string? why = null;
        var reply = await _queue.RequestAsync(TtProtocol.SetSpeed(port, percent, Info.OutputReportLength), p, expectReply: true, ct,
            whyNot: w => why = w).ConfigureAwait(false);
        if (reply is null) return new SpeedWrite(false, why);
        if (TtProtocol.IsAck(reply, TtProtocol.Set, TtProtocol.Fan)) return new SpeedWrite(true);
        return new SpeedWrite(false, reply.Length >= 4 ? $"the controller answered {reply[3]:X2}, not OK" : "the reply was too short");
    }

    public void SubmitLighting(int port, ReadOnlySpan<Rgb> leds)
    {
        int outLen = Info.OutputReportLength;
        IReadOnlyList<byte[]> reports = Info.Family switch
        {
            ControllerFamily.RiingQuad => [TtProtocol.QuadLighting(port, leds, outLen)],
            ControllerFamily.RiingTrio => TtProtocol.TrioLighting(port, leds, outLen),
            ControllerFamily.RiingPlus => [TtProtocol.PlusLighting(port, leds, outLen)],
            _ => throw new InvalidOperationException($"Unknown family {Info.Family}."),
        };
        _queue.SubmitLightingFrame(port, reports);
    }

    /// <summary>
    /// The only path that may send Save (32 53). Sets every port to 100 (Urgent; every write must be
    /// acked), reads every port back (Urgent), and saves only if the read-back allows it; then returns
    /// true only if the save is acked.
    /// <para>
    /// Read-back rule (ruled): each port must parse with speed 100, or answer "no such port" (FE: nothing
    /// plugged in there). Refuse, without saving, if any port parses with a speed other than 100, or any
    /// read fails, times out or does not parse. Nothing ever saves a value below 100.
    /// </para>
    /// <para>
    /// It seals the queue first, so only its own Urgent requests run during the save: no Fan or Lighting
    /// write can change a speed between the read-back and the save. The seal is permanent; that is
    /// intended, since the save is one-shot and its callers (the probe, the installer) dispose the
    /// controller afterwards.
    /// </para>
    /// </summary>
    public async Task<bool> SaveAllAt100Async(CancellationToken ct)
    {
        if (!TtFamilies.SupportsSave(Info.Family)) return false; // nothing sent, nothing sealed
        _queue.Seal();
        int outLen = Info.OutputReportLength;
        for (int port = 1; port <= TtFamilies.PortCount; port++)
        {
            var ack = await _queue.RequestAsync(TtProtocol.SetSpeed(port, 100, outLen), RequestPriority.Urgent, expectReply: true, ct).ConfigureAwait(false);
            if (ack is null || !TtProtocol.IsAck(ack, TtProtocol.Set, TtProtocol.Fan)) return false;
        }

        for (int port = 1; port <= TtFamilies.PortCount; port++)
        {
            var reply = await _queue.RequestAsync(TtProtocol.ReadFan(port, outLen), RequestPriority.Urgent, expectReply: true, ct).ConfigureAwait(false);
            if (reply is null) return false; // failed or timed out
            if (IsNoPortReply(reply)) continue; // nothing plugged in: allowed
            if (TtProtocol.ParseFanReply(reply, port) is not { SpeedPercent: 100 }) return false;
        }

        if (ct.IsCancellationRequested) return false;
        // The save writes the controller's memory and is slow: a Riing Quad did not ack within the 250 ms fan
        // budget (live, 2026-12-05), and stopped answering after Gust moved on and sent more requests. So the
        // save waits up to SaveReplyTimeoutMs for its ack, then leaves the controller quiet for SaveSettleMs
        // (also after a timeout: it may still be saving) before the caller closes or reuses the handle.
        var saved = await _queue.RequestAsync(TtProtocol.Save(outLen), RequestPriority.Urgent, expectReply: true, ct, SaveReplyTimeoutMs).ConfigureAwait(false);
        await Task.Delay(SaveSettleMs, CancellationToken.None).ConfigureAwait(false);
        return saved is not null && TtProtocol.IsAck(saved, TtProtocol.Set, TtProtocol.SaveFn);
    }

    /// <summary>How long the save waits for its ack.</summary>
    public const int SaveReplyTimeoutMs = 5000;

    /// <summary>Quiet time after the save, before anything else talks to the controller.</summary>
    public const int SaveSettleMs = 2000;

    private static bool IsNoPortReply(byte[] reply) =>
        reply.Length >= 4 && reply[1] == TtProtocol.Get && reply[2] == TtProtocol.Fan && reply[3] == TtProtocol.NoPort;

    public void Reopen() => _queue.Reopen();

    public void Seal() => _queue.Seal();

    public void Dispose() => _queue.Dispose();
}
