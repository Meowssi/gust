using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Gust.Core.Logging;

namespace Gust.Core.Settings;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly FileLog? _log;
    private readonly bool _inMemory;
    private readonly object _lock = new();

    public SettingsStore(string path, FileLog log)
    {
        _path = path;
        _log = log;
    }

    private SettingsStore()
    {
        _path = "";
        _inMemory = true;
    }

    /// <summary>
    /// A store that touches no file: Load returns the defaults (Manual 100%), Save validates and keeps nothing. For the
    /// service when its data folder could not be secured, so nothing is read from or written into it.
    /// </summary>
    public static SettingsStore InMemory() => new();

    public GustSettings Load()
    {
        lock (_lock) return LoadLocked();
    }

    private GustSettings LoadLocked()
    {
        if (_inMemory || !File.Exists(_path)) return GustSettings.Default;
        string reason;
        try
        {
            var text = ReadText();
            var version = PeekVersion(text);
            if (version == 2)
            {
                var settings = JsonSerializer.Deserialize<GustSettings>(text, Options);
                if (settings is null) reason = "file is empty or null";
                else
                {
                    settings = SettingsValidator.Sanitize(settings, out var repaired);
                    if (repaired is not null) _log?.Info(repaired);
                    var invalid = SettingsValidator.Validate(settings);
                    if (invalid is null) return settings;
                    reason = invalid;
                }
            }
            else if (version == 1)
            {
                var v1 = JsonSerializer.Deserialize<GustSettingsV1>(text, Options);
                var invalid = v1 is null ? "file is empty or null" : SettingsValidator.ValidateV1(v1);
                if (invalid is null)
                {
                    var migrated = SettingsMigration.FromV1(v1!);
                    var bad = SettingsValidator.Validate(migrated);
                    if (bad is null)
                    {
                        // Persist through the ordinary path; it keeps settings.v1.json first, and leaves the v1 file alone if it can't.
                        try
                        {
                            SaveLocked(migrated);
                            _log?.Info("Settings moved from v1 to v2; the old file is kept as settings.v1.json");
                        }
                        catch (Exception ex)
                        {
                            // A failed write must not cost the user their settings: run migrated in memory, try again next start.
                            _log?.Error($"Could not save the migrated settings ({ex.Message}); the v1 settings file was left in place");
                        }
                        return migrated;
                    }
                    reason = "migrated settings invalid: " + bad;
                }
                else reason = invalid;
            }
            else reason = version is null ? "no version" : $"unsupported version {version}";
        }
        catch (Exception ex)
        {
            reason = ex.Message;
        }
        MoveAside(reason);
        return GustSettings.Default;
    }

    /// <summary>The file's text. A read error is tried again for half a second first: another program holding the file for a moment must not cost the user their settings.</summary>
    private string ReadText()
    {
        for (var left = 5; ; left--)
        {
            try { return File.ReadAllText(_path); }
            catch (IOException) when (left > 0) { Thread.Sleep(100); }
        }
    }

    private static int? PeekVersion(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is JsonObject o && o["version"] is JsonValue v && v.TryGetValue<int>(out var n)) return n;
        }
        catch (JsonException) { }
        return null;
    }

    /// <summary>Refuses (ArgumentException) any settings that Load would reject, so a bad value is never written.</summary>
    public void Save(GustSettings s)
    {
        var invalid = SettingsValidator.Validate(s);
        if (invalid != null) throw new ArgumentException("Refusing to save invalid settings: " + invalid, nameof(s));
        if (_inMemory) return; // nothing is written
        lock (_lock) SaveLocked(s);
    }

    /// <summary>Writes the settings. Throws IOException, writing nothing, when a v1 file could not be kept first.</summary>
    private void SaveLocked(GustSettings s)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        KeepV1Backup();
        var tmp = _path + ".tmp";
        DurableFile.WriteAllText(tmp, JsonSerializer.Serialize(s, Options));
        File.Move(tmp, _path, overwrite: true);
    }

    /// <summary>
    /// If settings.json is still a v1 file, copies it to settings.v1.json (or a stamped name when that is taken by
    /// different content). Never overwrites. Throws IOException when the copy fails.
    /// </summary>
    private void KeepV1Backup()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var bytes = File.ReadAllBytes(_path);
            if (PeekVersion(File.ReadAllText(_path)) != 1) return;
            var dir = Path.GetDirectoryName(Path.GetFullPath(_path))!;
            var target = Path.Combine(dir, "settings.v1.json");
            if (File.Exists(target))
            {
                if (File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) return;
                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                target = Path.Combine(dir, $"settings.v1-{stamp}.json");
                for (var i = 1; File.Exists(target); i++) target = Path.Combine(dir, $"settings.v1-{stamp}-{i}.json");
            }
            File.Copy(_path, target, overwrite: false);
        }
        catch (Exception ex)
        {
            throw new IOException($"Could not keep settings.v1.json ({ex.Message}); the v1 settings file was left in place", ex);
        }
    }

    private void MoveAside(string reason)
    {
        try
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var target = $"{_path}.corrupt-{stamp}";
            for (var i = 1; File.Exists(target); i++) target = $"{_path}.corrupt-{stamp}-{i}";
            File.Move(_path, target);
            _log?.Error($"Settings file was unusable ({reason}); moved to {Path.GetFileName(target)} and defaults loaded.");
        }
        catch (Exception ex)
        {
            _log?.Error($"Settings file was unusable ({reason}) and could not be moved aside: {ex.Message}");
        }
    }
}
