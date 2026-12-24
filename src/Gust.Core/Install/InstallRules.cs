using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gust.Core.Install;

/// <summary>
/// The contents of <c>install-state.json</c> (spec §6 save rule, §8 Thermaltake's app): one JSON object, written indented, shared with
/// the service's Thermaltake guard (which sets <c>ttTaskDisabledByGust</c>). The installer adds
/// <c>controllers</c>: one object per controller key (the HID instance id) with <c>saved100: true</c> once
/// that controller's 100% default has been saved. Properties it does not know are kept.
/// <para>
/// Each controller is saved once, ever: the file survives uninstall, so a key already marked is never saved
/// again on any install path. A file that exists but cannot be read, or has an unexpected shape, is
/// <see cref="IsReadable"/> false: nothing is saved and nothing is written, because an unreadable file must
/// never count as "nothing saved yet". Keys match ignoring case.
/// </para>
/// </summary>
public sealed class InstallState
{
    public const string ControllersProperty = "controllers";
    public const string Saved100Property = "saved100";
    public const string TtTaskDisabledProperty = "ttTaskDisabledByGust";
    public const string FirstInstallCompleteProperty = "firstInstallComplete";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly JsonObject? _root;

    private InstallState(JsonObject? root, string? error)
    {
        _root = root;
        Error = error;
    }

    /// <summary>False when the file exists but could not be parsed or has an unexpected shape.</summary>
    public bool IsReadable => _root is not null;

    /// <summary>Why the file is unreadable; null when it is readable.</summary>
    public string? Error { get; }

    /// <summary>True when Gust disabled Thermaltake's startup task (so uninstall turns it back on). False when unreadable.</summary>
    public bool TtTaskDisabledByGust =>
        _root?[TtTaskDisabledProperty] is JsonValue v && v.GetValueKind() == JsonValueKind.True;

    /// <summary>True once a first install finished (its last step records it). False when missing or unreadable.</summary>
    public bool FirstInstallComplete =>
        _root?[FirstInstallCompleteProperty] is JsonValue v && v.GetValueKind() == JsonValueKind.True;

    /// <summary>
    /// The update path's rule for the HKCU Run value: write it only when the first install never finished. Once
    /// it has, the tray's "Start with Windows" setting owns the value. Never when the file is unreadable (then
    /// whether the install finished is unknown, and the value is left alone).
    /// </summary>
    public bool RunValueNeedsRepair => IsReadable && !FirstInstallComplete;

    /// <summary>The state from the file's text; <paramref name="text"/> null means the file does not exist (nothing saved yet).</summary>
    public static InstallState Parse(string? text)
    {
        if (text is null) return new InstallState(new JsonObject(), null);

        JsonNode? node;
        try { node = JsonNode.Parse(text); }
        catch (Exception ex) when (ex is JsonException or ArgumentException) // ArgumentException: a repeated property name
        {
            return Unreadable(ex.Message);
        }
        if (node is not JsonObject root) return Unreadable("the top level is not a JSON object");

        if (root.TryGetPropertyValue(ControllersProperty, out var controllersNode))
        {
            if (controllersNode is not JsonObject controllers) return Unreadable($"\"{ControllersProperty}\" is not a JSON object");
            foreach (var (key, entry) in controllers)
            {
                if (entry is not JsonObject e) return Unreadable($"the entry for {key} is not a JSON object");
                if (e.TryGetPropertyValue(Saved100Property, out var saved)
                    && !(saved is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False))
                    return Unreadable($"\"{Saved100Property}\" for {key} is not true or false");
            }
        }
        return new InstallState(root, null);
    }

    /// <summary>An unreadable state (for a file that exists but could not be read from disk).</summary>
    public static InstallState Unreadable(string error) => new(null, error);

    /// <summary>
    /// Reads the file. Only "file not found" and "folder not found" mean missing (nothing saved yet); every
    /// other read error (locked, access denied, a folder at that path) is unreadable. Never throws for IO.
    /// </summary>
    public static InstallState Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return Parse(null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            return Unreadable(ex.Message);
        }
        return Parse(text);
    }

    /// <summary>
    /// Writes the file atomically: a temporary file beside it, then replaced. Throws <see cref="InvalidOperationException"/>
    /// when unreadable (an unreadable file is never written over), and IO errors to the caller.
    /// </summary>
    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var json = ToJson(); // throws before anything is written when unreadable
        // A unique temp name: a leftover or blocked temp from an earlier run never stops this save.
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Settings.DurableFile.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>True when the key (ignoring case) is marked <c>saved100: true</c>.</summary>
    public bool IsSaved(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (Controllers(create: false) is not { } controllers) return false;
        foreach (var (k, entry) in controllers)
        {
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)
                && entry?[Saved100Property] is JsonValue v && v.GetValueKind() == JsonValueKind.True)
                return true;
        }
        return false;
    }

    /// <summary>The keys that may be saved: each once (ignoring case), in order, without the saved ones. Empty when unreadable.</summary>
    public IReadOnlyList<string> KeysToSave(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (!IsReadable) return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var key in keys)
        {
            if (seen.Add(key) && !IsSaved(key)) result.Add(key);
        }
        return result;
    }

    /// <summary>Marks the key <c>saved100: true</c> (an entry for it in another case is updated). Throws when unreadable.</summary>
    public void MarkSaved(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var controllers = Controllers(create: true)!;
        foreach (var (k, entry) in controllers)
        {
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            {
                ((JsonObject)entry!)[Saved100Property] = true;
                return;
            }
        }
        controllers[key] = new JsonObject { [Saved100Property] = true };
    }

    /// <summary>Sets <c>ttTaskDisabledByGust: true</c> (the service's guard turned the task off), keeping everything else. Throws when unreadable.</summary>
    public void MarkTtTaskDisabled() => RootOrThrow()[TtTaskDisabledProperty] = true;

    /// <summary>Sets <c>firstInstallComplete: true</c>, keeping everything else. Throws when unreadable.</summary>
    public void MarkFirstInstallComplete() => RootOrThrow()[FirstInstallCompleteProperty] = true;

    /// <summary>Removes <c>firstInstallComplete</c> (a new first install starts; the old one's mark survived uninstall). Throws when unreadable.</summary>
    public void ClearFirstInstallComplete() => RootOrThrow().Remove(FirstInstallCompleteProperty);

    /// <summary>Removes <c>ttTaskDisabledByGust</c> (after uninstall turned the task back on). Throws when unreadable.</summary>
    public void ClearTtTaskDisabled() => RootOrThrow().Remove(TtTaskDisabledProperty);

    /// <summary>The file's text, indented like the guard writes it. Throws when unreadable.</summary>
    public string ToJson() => RootOrThrow().ToJsonString(Indented);

    private JsonObject? Controllers(bool create)
    {
        if (!create) return _root?[ControllersProperty] as JsonObject;
        var root = RootOrThrow();
        if (root[ControllersProperty] is JsonObject existing) return existing;
        var made = new JsonObject();
        root[ControllersProperty] = made;
        return made;
    }

    private JsonObject RootOrThrow() =>
        _root ?? throw new InvalidOperationException($"install-state.json is unreadable ({Error}); it is never written over.");
}

/// <summary>Thermaltake's own app (spec §8): the service's guard and the installer close these processes. The one list.</summary>
public static class ThermaltakeApp
{
    public static IReadOnlyList<string> ProcessNames { get; } = ["TTRGBPlus", "TTRGBPLUSGUI_V3", "Thermaltake Tool"];
}

/// <summary>
/// Which running processes are Gust trays (the installer's update and uninstall paths end them): processes
/// named <c>Gust</c> or <c>Gust-AI</c> (the AI build run before installing) outside session 0 (session 0 is the service), except this process and the process that
/// launched it (the unelevated Gust waiting for its elevated copy).
/// </summary>
public static class TrayProcessRule
{
    public static IReadOnlyList<string> ProcessNames { get; } = ["Gust", "Gust-AI"];

    public static bool IsTray(string processName, int sessionId, int processId, int selfId, int? parentId) =>
        ProcessNames.Contains(processName, StringComparer.OrdinalIgnoreCase)
        && sessionId != 0
        && processId != selfId
        && processId != parentId;
}
