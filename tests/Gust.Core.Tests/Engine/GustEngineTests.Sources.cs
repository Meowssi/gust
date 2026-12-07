using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Engine;
using Gust.Core.Fans;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Engine;

public sealed partial class GustEngineTests
{
    private GustEngine SourcesEngine(FakeSource second)
    {
        _store.Save(GustSettings.Default);
        return new GustEngine([new ThermaltakeSource(_discovery), second], _store, _log, _clock);
    }

    private FakeDiscovery MotherboardChip() => new(_clock, FakeDiscovery.Quad("mb-chip", 0x2260));

    [Fact]
    public async Task Sources_LeftAloneDevice_ReadButNeverWritten()
    {
        var mb = MotherboardChip();
        var e = SourcesEngine(new FakeSource(mb, "mb", FanSourceKind.Motherboard, 3));
        await e.StartAsync().WaitAsync(Wait);
        Temps(e);
        await Second(e);

        Assert.Empty(mb.Get("mb-chip").Attempts);
        Assert.Equal(3, mb.Get("mb-chip").ReadCount);                // only the 3 described fans are read
        Assert.Equal(15, _discovery.Opened.Sum(c => c.Writes.Count)); // the USB start writes only
    }

    [Fact]
    public async Task Sources_LeftAloneDevice_NotWrittenByAnyFailSafePath()
    {
        var mb = MotherboardChip();
        var e = SourcesEngine(new FakeSource(mb, "mb", FanSourceKind.Motherboard, 3));
        await e.StartAsync().WaitAsync(Wait);
        Temps(e);
        await Tick(e);

        await e.LatchAllAsync("test").WaitAsync(Wait);
        await e.OnResumeAsync().WaitAsync(Wait);
        await e.ReopenAsync("mb-chip").WaitAsync(Wait);
        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);

        Assert.Empty(mb.Get("mb-chip").Attempts);
        Assert.True(mb.Get("mb-chip").Sealed);
        AssertPorts(100, RequestPriority.Urgent);                     // every USB port ended at 100% Urgent
    }

    [Fact]
    public async Task Sources_LeftAloneDevice_NotInControllerHealthAndNeverReopened()
    {
        var mb = MotherboardChip();
        var e = SourcesEngine(new FakeSource(mb, "mb", FanSourceKind.Motherboard, 3));
        await e.StartAsync().WaitAsync(Wait);
        Temps(e);
        await Tick(e);
        Assert.Equal(["quad-1", "quad-2", "trio-1"], e.ControllerHealth.Select(h => h.Key));

        mb.Get("mb-chip").SetStuck(true);
        for (var t = 1; t <= 11; t++) await Second(e); // past the 10 s stuck time
        Assert.Equal(["quad-1", "quad-2", "trio-1"], e.ControllerHealth.Select(h => h.Key)); // the watchdog never sees it

        await e.ReopenAsync("mb-chip").WaitAsync(Wait); // even if asked by key
        Assert.Equal(0, mb.Get("mb-chip").ReopenCount);
        Assert.Empty(mb.Get("mb-chip").Attempts);
        Assert.DoesNotContain("Controller mb-chip stuck", LogText());
    }

    [Fact]
    public async Task Sources_KeyCollision_SecondIgnoredAndLogged()
    {
        var dup = new FakeDiscovery(_clock, FakeDiscovery.Quad("quad-1", 0x2260));
        var e = SourcesEngine(new FakeSource(dup, "mb", FanSourceKind.Motherboard, 3));
        await e.StartAsync().WaitAsync(Wait);
        for (var t = 1; t <= 6; t++) await Second(e); // past a 5 s re-enumeration

        Assert.Empty(dup.OpenCalls);
        Assert.Equal(1, LogCount("ERROR Device key quad-1 is reported by two sources (tt, mb); ignoring the one from mb"));
    }

    [Fact]
    public async Task Sources_OneSourceEnumerateThrows_OtherStillStartsAt100()
    {
        var mb = MotherboardChip();
        var e = SourcesEngine(new FakeSource(mb, "mb", FanSourceKind.Motherboard, 3) { EnumerateThrows = new InvalidOperationException("chip gone") });
        await e.StartAsync().WaitAsync(Wait);

        AssertPorts(100, RequestPriority.Urgent);                     // all 15 USB ports written at start
        Assert.Equal(15, _discovery.Opened.Sum(c => c.Writes.Count));
        Assert.Empty(mb.OpenCalls);
        // FileLog.Once writes at INFO, as v1's "Listing controllers failed" line always has (the brief's ERROR does not match the code).
        Assert.Equal(1, LogCount("INFO Listing controllers failed: chip gone; retrying every 5 s"));
    }

    [Fact]
    public async Task Sources_DescribeFansThrows_OtherSourceStillStartsAt100()
    {
        var mb = MotherboardChip();
        var e = SourcesEngine(new FakeSource(mb, "mb", FanSourceKind.Motherboard, 3) { DescribeThrows = new InvalidOperationException("bad table") });
        await e.StartAsync().WaitAsync(Wait);
        Temps(e);
        for (var t = 1; t <= 6; t++) await Second(e); // past a 5 s re-enumeration

        AssertPorts(100, RequestPriority.Urgent);                     // all 15 USB ports written at start
        Assert.Empty(mb.Get("mb-chip").Attempts);
        Assert.Equal(0, mb.Get("mb-chip").ReadCount);                 // no fans described, none read
        Assert.Equal(1, LogCount("ERROR Describing fans of mb-chip failed: bad table"));
    }

    [Fact]
    public async Task Sources_DescribeFansReturnsNullEntry_StartStillWrites100()
    {
        var usb2 = new FakeDiscovery(_clock, FakeDiscovery.Quad("usb2-ctl", 0x2262));
        var e = SourcesEngine(new FakeSource(usb2, "usb2", FanSourceKind.UsbController, 3) { DescribeAddsNull = true });
        await e.StartAsync().WaitAsync(Wait);

        AssertPorts(100, RequestPriority.Urgent);                     // all 15 Thermaltake ports written at start
        var ctl = usb2.Get("usb2-ctl");
        Assert.All(Enumerable.Range(1, 3), p => Assert.Equal((100, RequestPriority.Urgent), (ctl.LastWrite(p)!.Value.Percent, ctl.LastWrite(p)!.Value.Priority)));
        Assert.Equal(1, LogCount("ERROR Describing fans of usb2-ctl listed a null entry; it was skipped"));
    }

    [Fact]
    public void Sources_DuplicateSourceIds_Throws()
    {
        var other = new FakeDiscovery(_clock);
        var ex = Assert.Throws<ArgumentException>(() =>
            new GustEngine([new ThermaltakeSource(_discovery), new FakeSource(other, "tt", FanSourceKind.UsbController)], _store, _log, _clock));
        Assert.Contains("tt", ex.Message);
    }

    [Fact]
    public async Task Sources_SourceFailsLaterListing_DevicesKeptNotGone()
    {
        var mb = MotherboardChip();
        var source = new FakeSource(mb, "mb", FanSourceKind.Motherboard, 3);
        var e = SourcesEngine(source);
        await e.StartAsync().WaitAsync(Wait);    // first Enumerate lists mb-chip
        Temps(e);
        await Tick(e);                           // reads mb-chip's fans (spinning)
        source.EnumerateThrows = new InvalidOperationException("chip busy"); // every later Enumerate throws
        for (var t = 1; t <= 6; t++) await Second(e); // past a 5 s re-enumeration

        Assert.False(e.BuildState().Controllers.Single(c => c.Key == "mb-chip").Gone); // (left alone: not in ControllerHealth)
        Assert.Equal(0, LogCount("INFO Controller mb-chip disconnected"));
        Assert.Equal(0, LogCount("ERROR Alarm: Controller mb-chip disconnected with fans running"));
        Assert.DoesNotContain(e.BuildState().Alarms, a => a.Contains("disconnected", StringComparison.Ordinal));
        Assert.Single(mb.OpenCalls);             // kept as it was, not reopened
        Assert.Equal(1, LogCount("INFO Listing controllers failed: chip busy; retrying every 5 s"));
    }
}
