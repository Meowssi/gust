using System.Globalization;
using System.Text;
using Gust.Core.Sensors;

namespace Gust.Core.Telemetry;

/// <summary>One group's speed for a temperature-log row: its target speed (%) and its fans' average rpm.</summary>
public sealed record TempLogGroup(string Id, string Name, int Percent, int Rpm);

/// <summary>
/// One temperature-log row: the control temperatures (10 s averages of CPU package and GPU core), every reading the sensor library gave
/// as a single read (not only the graph's 64), and every group's speed.
/// </summary>
public sealed record TempLogRow(DateTimeOffset Utc, double? CpuC, double? GpuC, IReadOnlyList<TemperatureReading> Readings, IReadOnlyList<TempLogGroup> Groups);

/// <summary>
/// The daily temperature log (spec §8): <c>temps-YYYY-MM-DD.csv</c> by local date, one row per call, kept <see cref="KeepDays"/> days.
/// A header row is written at the top of a new file, at the first row of this run, and whenever the columns (their keys or names)
/// change, so earlier rows stay readable. Invariant culture, one decimal place, an empty cell for no reading. A new file starts with
/// a UTF-8 byte-order mark so spreadsheet apps read "°C". IO errors are swallowed (<see cref="Write"/> returns false); the rows wait and
/// the next row tries again, header included. Not thread-safe: one thread writes.
/// </summary>
public sealed class TempLog
{
    public const int KeepDays = 7;
    public const string Prefix = "temps";

    private readonly string _directory;
    private readonly Func<DateTimeOffset, DateTime> _toLocal;
    /// <summary>24 hours at one row every 10 s.</summary>
    public const int MaxPending = 8640;

    /// <summary>CSV rows end in CR LF (RFC 4180), as spreadsheet apps expect.</summary>
    private const string NewLine = "\r\n";

    private readonly List<TempLogRow> _pending = [];
    private readonly int _maxPending;
    private string? _path;
    private string? _columns;

    /// <param name="toLocal">The local time of a UTC time; the PC's time zone when null (tests pass a fixed one).</param>
    /// <param name="maxPending">How many rows may wait for a locked file (tests use a small number).</param>
    public TempLog(string directory, Func<DateTimeOffset, DateTime>? toLocal = null, int maxPending = MaxPending)
    {
        ArgumentNullException.ThrowIfNull(directory);
        _directory = directory;
        _toLocal = toLocal ?? (utc => utc.ToLocalTime().DateTime);
        _maxPending = maxPending >= 1 ? maxPending : throw new ArgumentOutOfRangeException(nameof(maxPending));
    }

    /// <summary>Named in the invariant (Gregorian) calendar, whatever the user's or the service's culture, so pruning reads it back.</summary>
    public string PathFor(DateTime local) =>
        Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"{Prefix}-{local:yyyy-MM-dd}.csv"));

    /// <summary>Rows held back while the file could not be written (another app has it locked), oldest first.</summary>
    public int Pending => _pending.Count;

    /// <summary>
    /// Appends the row (and a header row when due), after any rows held back by earlier failures. False when the file could not be
    /// written: the rows are kept (at most <see cref="MaxPending"/>, a day's worth, dropping the oldest) and written on the next success,
    /// so opening the log in an app that locks it (Excel) loses nothing.
    /// </summary>
    public bool Write(TempLogRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        _pending.Add(row);
        if (_pending.Count > _maxPending) _pending.RemoveRange(0, _pending.Count - _maxPending);
        var opened = false;
        try
        {
            Directory.CreateDirectory(_directory);
            while (_pending.Count > 0)
            {
                // One file at a time: the rows up to the first one of another day.
                var local = _toLocal(_pending[0].Utc);
                var path = PathFor(local);
                var newDay = path != _path;
                // Opened first: while another app holds the file, the waiting rows (up to a day's) are not turned into text for nothing.
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                var columns = _columns;
                var text = new StringBuilder();
                var n = 0;
                for (; n < _pending.Count; n++)
                {
                    var r = _pending[n];
                    var rowLocal = _toLocal(r.Utc);
                    if (PathFor(rowLocal) != path) break;
                    var (header, cols) = Header(r);
                    if ((n == 0 && newDay) || cols != columns) text.Append(header).Append(NewLine);
                    columns = cols;
                    text.Append(Line(r, rowLocal)).Append(NewLine);
                }
                using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
                {
                    opened = true;
                    if (stream.Length == 0) writer.Write('\uFEFF'); // an empty file too (one an earlier failed write created)
                    writer.Write(text.ToString());
                }
                opened = false;
                _pending.RemoveRange(0, n);
                _path = path;
                _columns = columns;
                if (newDay) Prune(local);
            }
            return true;
        }
        catch (Exception)
        {
            // Only a write that may have reached the file starts the next one with a header; a file that would not open (another app
            // holds it) got nothing, so no extra header.
            if (opened) _path = null;
            return false;
        }
    }

    /// <summary>Deletes log files dated before the last <see cref="KeepDays"/> days (today counts as one).</summary>
    public void Prune(DateTime local)
    {
        try
        {
            var cutoff = local.Date.AddDays(-(KeepDays - 1));
            foreach (var file in Directory.EnumerateFiles(_directory, Prefix + "-*.csv"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (!DateTime.TryParseExact(name[(Prefix.Length + 1)..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    continue;
                if (date < cutoff)
                {
                    try { File.Delete(file); } catch (Exception) { /* swallowed: tried again tomorrow */ }
                }
            }
        }
        catch (Exception) { /* swallowed */ }
    }

    /// <summary>The header row, and the column identity (keys and names) that decides when a new one is due.</summary>
    private static (string Text, string Columns) Header(TempLogRow row)
    {
        var cells = new List<string> { "Time", "CPU 10 s average (control) °C", "Graphics card 10 s average (control) °C" };
        cells.AddRange(row.Readings.Select(r => $"{r.Name} °C"));
        foreach (var g in row.Groups)
        {
            cells.Add($"{g.Name} %");
            cells.Add($"{g.Name} rpm");
        }
        var text = string.Join(',', cells.Select(Cell));
        // The keys make a column change visible even when the names stay the same.
        var keys = string.Join('\u001f', row.Readings.Select(r => r.Key).Concat(row.Groups.Select(g => "group:" + g.Id)));
        return (text, text + "\u001e" + keys);
    }

    private static string Line(TempLogRow row, DateTime local)
    {
        var cells = new List<string> { local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), C(row.CpuC), C(row.GpuC) };
        cells.AddRange(row.Readings.Select(r => C(r.C)));
        foreach (var g in row.Groups)
        {
            cells.Add(g.Percent.ToString(CultureInfo.InvariantCulture));
            cells.Add(g.Rpm.ToString(CultureInfo.InvariantCulture));
        }
        return string.Join(',', cells.Select(Cell));
    }

    private static string C(double? c) => c is { } v && double.IsFinite(v) ? v.ToString("0.0", CultureInfo.InvariantCulture) : "";

    private static string Cell(string s) =>
        s.IndexOfAny([',', '"', '\r', '\n']) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\"";
}
