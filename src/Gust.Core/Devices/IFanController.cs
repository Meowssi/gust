namespace Gust.Core.Devices;

/// <summary>A speed write's outcome. <see cref="Why"/> says why it was not acknowledged: for the log only, nothing decides on it.</summary>
public readonly record struct SpeedWrite(bool Acked, string? Why = null);

/// <summary>One open controller. Every request goes through its device queue. There is no save method here.</summary>
public interface IFanController : IDisposable
{
    ControllerInfo Info { get; }

    /// <summary>The port's reading, or null on timeout, failure or a reply that does not parse (e.g. no such port).</summary>
    Task<FanReading?> ReadFanAsync(int port, RequestPriority p, CancellationToken ct);

    /// <summary>True only when the controller acked the write.</summary>
    Task<bool> SetSpeedAsync(int port, int percent, RequestPriority p, CancellationToken ct);

    /// <summary>The same write as <see cref="SetSpeedAsync"/>, also saying why it was not acknowledged (null when unknown).</summary>
    async Task<SpeedWrite> SetSpeedExplainedAsync(int port, int percent, RequestPriority p, CancellationToken ct) =>
        new(await SetSpeedAsync(port, percent, p, ct).ConfigureAwait(false));

    /// <summary>Fire-and-forget: one lighting frame for the port, no reply awaited.</summary>
    void SubmitLighting(int port, ReadOnlySpan<Rgb> leds);

    TimeSpan? LastGoodRoundTrip { get; }
    bool IsStuck { get; }
    void Reopen();

    /// <summary>Passes to the device queue's Seal(): from then on only Urgent requests are written.</summary>
    void Seal();
}

public interface IControllerDiscovery
{
    IReadOnlyList<ControllerInfo> Enumerate();

    /// <summary>
    /// Opens the controller. Throws <see cref="IOException"/> when the device cannot be opened
    /// (unplugged, access denied); the caller catches it.
    /// </summary>
    IFanController Open(ControllerInfo info, bool sendInit);
}
