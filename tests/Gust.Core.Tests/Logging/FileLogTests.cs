using Gust.Core.Logging;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Logging;

public sealed class FileLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gust-log-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new() { UtcNow = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero) };

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void FileLog_WritesDailyFile_WithPrefix()
    {
        var log = new FileLog(_dir, "service", "[svc]", _clock);
        log.Info("hello");
        log.Error("boom");
        var local = _clock.UtcNow.ToLocalTime();
        Assert.Equal(Path.Combine(_dir, $"service-{local:yyyy-MM-dd}.log"), log.TodayPath);
        var lines = File.ReadAllLines(log.TodayPath);
        Assert.Equal(2, lines.Length);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} \[svc\] INFO hello$", lines[0]);
        Assert.EndsWith("[svc] ERROR boom", lines[1]);
    }

    [Fact]
    public void FileLog_Once_WritesOnceUntilCleared()
    {
        var log = new FileLog(_dir, "service", "[svc]", _clock);
        log.Once("k", "first");
        log.Once("k", "second");
        Assert.Single(File.ReadAllLines(log.TodayPath));
        log.ClearOnce("k");
        log.Once("k", "third");
        var lines = File.ReadAllLines(log.TodayPath);
        Assert.Equal(2, lines.Length);
        Assert.EndsWith("third", lines[1]);
    }

    [Fact]
    public void FileLog_Once_FailedWriteCanRetry()
    {
        File.WriteAllText(_dir, "blocker"); // a file where the directory should be: every write fails
        var log = new FileLog(_dir, "service", "[svc]", _clock);
        log.Once("k", "first");
        File.Delete(_dir);
        log.Once("k", "second");
        var lines = File.ReadAllLines(log.TodayPath);
        Assert.Single(lines);
        Assert.EndsWith("[svc] INFO second", lines[0]);
    }

    [Fact]
    public void FileLog_Prune_RunsAgainWhenTheDayChanges()
    {
        var log = new FileLog(_dir, "service", "[svc]", _clock);
        log.Info("day one");
        var first = log.TodayPath;
        log.PruneOlderThan(TimeSpan.FromDays(7));
        _clock.UtcNow = _clock.UtcNow.AddDays(7);
        log.Info("still kept");
        Assert.True(File.Exists(first));
        _clock.UtcNow = _clock.UtcNow.AddDays(1);
        log.Info("now too old");
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(log.TodayPath));
    }

    [Fact]
    public void FileLog_Prune_Deletes8DayOld_Keeps6DayOld()
    {
        var log = new FileLog(_dir, "service", "[svc]", _clock);
        Directory.CreateDirectory(_dir);
        var today = _clock.UtcNow.ToLocalTime().Date;
        var old = Path.Combine(_dir, $"service-{today.AddDays(-8):yyyy-MM-dd}.log");
        var recent = Path.Combine(_dir, $"service-{today.AddDays(-6):yyyy-MM-dd}.log");
        var other = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(old, "x");
        File.WriteAllText(recent, "x");
        File.WriteAllText(other, "x");
        log.PruneOlderThan(TimeSpan.FromDays(7));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void FileLog_Discard_WritesNothing_DeletesNothing()
    {
        Directory.CreateDirectory(_dir);
        var old = Path.Combine(_dir, "gust-2026-01-01.log");
        File.WriteAllText(old, "x");
        var log = FileLog.Discard(_clock);
        log.Info("a");
        log.Error("b");
        log.Once("k", "c");
        log.ClearOnce("k");
        log.PruneOlderThan(TimeSpan.FromDays(7));
        Assert.Equal("", log.TodayPath);
        Assert.Equal([old], Directory.GetFiles(_dir));
        Assert.Equal("x", File.ReadAllText(old));
    }
}
