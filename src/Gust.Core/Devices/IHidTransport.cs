namespace Gust.Core.Devices;

/// <summary>
/// Data = a report was read; Timeout = nothing arrived in time; Stuck = the read did not finish even
/// after cancelling (the Windows layer waits 100 ms for the cancel to complete); Failed = the handle
/// reported an error.
/// </summary>
public enum ReadResultKind { Data, Timeout, Stuck, Failed }

public readonly record struct ReadResult(ReadResultKind Kind, int Length);

/// <summary>One open HID handle. Arrays include the report id at index 0.</summary>
public interface IHidTransport : IDisposable
{
    bool Write(ReadOnlySpan<byte> report);
    ReadResult Read(Span<byte> buffer, int timeoutMs);
    void Flush();
}
