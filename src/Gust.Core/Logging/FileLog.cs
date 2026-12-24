using System.Globalization;
using Gust.Core.Time;

namespace Gust.Core.Logging;

/// <summary>Daily log files, one lock per instance, IO errors swallowed (logging must never take Gust down).</summary>
public sealed class FileLog
{
    private readonly string _directory;
    private readonly string _prefix;
    private readonly string _linePrefix;
    private readonly IClock _clock;
    private readonly object _lock = new();
    private readonly HashSet<string> _active = [];
    private readonly bool _discard;
    private TimeSpan? _keep;       // set by PruneOlderThan: pruned again whenever the day changes
    private DateTime _prunedOn;

    public FileLog(string directory, string prefix, string linePrefix, IClock clock)
    {
        _directory = directory;
        _prefix = prefix;
        _linePrefix = linePrefix;
        _clock = clock;
    }

    private FileLog(IClock clock) : this("", "", "", clock) => _discard = true;

    /// <summary>
    /// A log that writes nowhere and deletes nothing: for the service when its data folder could not be secured,
    /// so nothing is written into a folder someone else may control. TodayPath is empty.
    /// </summary>
    public static FileLog Discard(IClock clock) => new(clock);

    public string TodayPath => _discard ? "" : PathFor(Local());

    public void Info(string m) => Write("INFO", m);
    public void Error(string m) => Write("ERROR", m);

    public void Once(string key, string m)
    {
        lock (_lock)
        {
            if (_active.Contains(key)) return;
            if (WriteLocked("INFO", m)) _active.Add(key); // armed only after the line is on disk, so a failed write retries
        }
    }

    public void ClearOnce(string key)
    {
        lock (_lock) _active.Remove(key);
    }

    /// <summary>Deletes this log's files older than <paramref name="age"/> now, and again at the first line of each new day: Gust can run for weeks.</summary>
    public void PruneOlderThan(TimeSpan age)
    {
        if (_discard) return;
        lock (_lock)
        {
            _keep = age;
            try { PruneLocked(Local().Date, age); }
            catch (Exception) { /* swallowed */ }
        }
    }

    private void PruneLocked(DateTime today, TimeSpan age)
    {
        _prunedOn = today;
        var cutoff = today - age;
        foreach (var file in Directory.EnumerateFiles(_directory, _prefix + "-*.log"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var datePart = name[(_prefix.Length + 1)..];
            if (!DateTime.TryParseExact(datePart, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date)) continue;
            if (date < cutoff)
            {
                try { File.Delete(file); } catch (Exception) { /* swallowed */ }
            }
        }
    }

    private DateTime Local() => _clock.UtcNow.ToLocalTime().DateTime;

    private string PathFor(DateTime local) =>
        Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"{_prefix}-{local:yyyy-MM-dd}.log")); // Gregorian whatever the culture: pruning reads it back

    private void Write(string level, string m)
    {
        lock (_lock) WriteLocked(level, m);
    }

    private bool WriteLocked(string level, string m)
    {
        if (_discard) return true; // "written" nowhere, as asked
        try
        {
            var now = Local();
            Directory.CreateDirectory(_directory);
            var line = string.Create(CultureInfo.InvariantCulture,
                $"{now:yyyy-MM-dd HH:mm:ss.fff} {_linePrefix} {level} {m}{Environment.NewLine}");
            File.AppendAllText(PathFor(now), line);
            if (_keep is { } age && now.Date != _prunedOn)
            {
                try { PruneLocked(now.Date, age); }
                catch (Exception) { /* swallowed: the line is written */ }
            }
            return true;
        }
        catch (Exception) { return false; /* swallowed */ }
    }
}
