using System.Text.Json;

namespace Gust.Update;

/// <summary>How <c>--apply-update</c> ended, as its exit code; the tray words it for the user.</summary>
public enum ApplyExit
{
    HandedOver = 0,
    Failed = 1,
    OtherAccount = 3,
    Refused = 4,
    Busy = 5,
}

/// <summary>
/// "An update is not finished": written by the supervisor before it stops anything, removed when the PC is known good again.
/// The NEW exe's <c>--install</c> reads the supervisor's process id from it, so its file name and fields never change.
/// </summary>
/// <param name="SettingsExisted">There was a settings file to put back on a rollback.</param>
/// <param name="WantTray">A tray should come back, and counts in the health check.</param>
/// <param name="RollingBack">A rollback has started; whoever finishes must finish that.</param>
/// <param name="ExeRestored">The old exe is back: a repeated rollback leaves it alone.</param>
/// <param name="SettingsRestored">The old settings are back: never copied over them again, the user may have changed them since.</param>
/// <param name="Tries">How many rollbacks have started.</param>
public sealed record UpdateMarker(string Id, string From, string To, int SupervisorPid, bool SettingsExisted, bool WantTray,
    bool RollingBack = false, bool ExeRestored = false, bool SettingsRestored = false, int Tries = 0)
{
    public void Save(string path) => UpdateJson.Save(path, this);

    /// <summary>Null when there is none or it cannot be read.</summary>
    public static UpdateMarker? Load(string path) =>
        UpdateJson.Load<UpdateMarker>(path) is { Id: not null, From: not null, To: not null } marker ? marker : null;
}

/// <summary>
/// What became of an update, for the tray to say once. Written by the OLD exe and read by the NEW tray, so its file name and
/// fields never change.
/// </summary>
/// <param name="State"><see cref="Running"/>, <see cref="Ok"/> or <see cref="Failed"/>.</param>
public sealed record UpdateResult(string Id, string State, string From, string To, string? Reason)
{
    public const string Running = "running";
    public const string Ok = "ok";
    public const string Failed = "failed";

    /// <summary>An update refused before anything ran; <see cref="To"/> is empty, as the version was never accepted.</summary>
    public static UpdateResult NotStarted(string from, string reason) => new(Guid.NewGuid().ToString("N"), Failed, from, "", reason);

    public void Save(string path) => UpdateJson.Save(path, this);

    /// <summary>Null when there is none or it cannot be read.</summary>
    public static UpdateResult? Load(string path) =>
        UpdateJson.Load<UpdateResult>(path) is { Id: not null, State: not null, From: not null, To: not null } result ? result : null;
}

internal static class UpdateJson
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Whole or not at all, like every file an update leaves behind.</summary>
    public static void Save<T>(string path, T value)
    {
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, value, Options);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    public static T? Load<T>(string path) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
