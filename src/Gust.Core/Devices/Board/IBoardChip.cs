namespace Gust.Core.Devices.Board;

/// <param name="Index">LHM sensor index; the fan and its control share it.</param>
/// <param name="Rpm">Null when the fan sensor has no finite value.</param>
/// <param name="Percent">The control's current value (rounded); null when the header has no control or no finite value.</param>
public sealed record BoardHeader(int Index, string Name, int? Rpm, bool HasControl, int? Percent, int MinPercent);

/// <summary>One fan chip. Every member may block and may throw; callers serialise access.</summary>
public interface IBoardChip
{
    /// <summary>Stable id, e.g. "/lpc/nct6687d/0".</summary>
    string Id { get; }
    string Name { get; }
    /// <summary>Re-reads the chip (LHM Update) and returns every fan header (a header = a Fan sensor).</summary>
    IReadOnlyList<BoardHeader> Refresh();
    void SetSoftware(int index, int percent);
    void SetDefault(int index);
}

/// <summary>An IFanController that can give a fan back to the hardware's own control.</summary>
public interface IReleasableFanController : IFanController
{
    /// <summary>True when the hardware took the fan back. Refused (false, nothing sent) after Seal().</summary>
    Task<bool> ReleaseAsync(int port, CancellationToken ct);
}
