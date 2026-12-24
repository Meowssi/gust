using Gust.Core.Devices;
using Gust.Core.Devices.Board;
using Gust.Core.Fans;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Devices;

public class MotherboardSourceTests
{
    private static MotherboardSource Make(params IBoardChip[] chips) =>
        new(() => chips, new object(), new FakeClock());

    [Fact]
    public void Enumerate_NoChips_Empty() => Assert.Empty(Make().Enumerate());

    [Fact]
    public void Enumerate_OneChip_OneDevice_KeyIsChipId()
    {
        var chip = new FakeBoardChip();
        var d = Assert.Single(Make(chip).Enumerate());
        Assert.Equal(chip.Id, d.Key);
        Assert.Equal(chip.Id, d.DevicePath);
        Assert.Equal(ControllerFamily.Motherboard, d.Family);
        Assert.True(d.Tested);
    }

    [Fact]
    public void Describe_HeaderWithControl_HasSetSpeedAndRelease()
    {
        var src = Make(new FakeBoardChip { Headers = [new BoardHeader(2, "System Fan #1", 900, true, 50, 0)] });
        var f = Assert.Single(src.DescribeFans(src.Enumerate()[0]));
        Assert.Equal(new FanKey("mb", "/lpc/fake/0", 2), f.Key);
        Assert.Equal("System Fan #1", f.Name);
        Assert.Equal(FanCapabilities.Read | FanCapabilities.SetSpeed | FanCapabilities.ReleaseToHardware, f.Capabilities);
        Assert.Equal(0, f.Leds);
    }

    [Fact]
    public void Describe_HeaderWithoutControl_ReadOnly()
    {
        var src = Make(new FakeBoardChip { Headers = [new BoardHeader(2, "CPU Fan", 900, false, null, 0)] });
        var f = Assert.Single(src.DescribeFans(src.Enumerate()[0]));
        Assert.Equal(FanCapabilities.Read, f.Capabilities);
    }

    [Fact]
    public void Describe_PumpName_LikelyPump()
    {
        var src = Make(new FakeBoardChip { Headers = [new BoardHeader(1, "Pump Fan", 1800, true, 100, 0), new BoardHeader(2, "System Fan #1", 900, true, 50, 0)] });
        var fans = src.DescribeFans(src.Enumerate()[0]);
        Assert.True(fans[0].LikelyPump);
        Assert.False(fans[1].LikelyPump);
    }

    [Fact]
    public void Describe_MinPercentAtLeast30()
    {
        var src = Make(new FakeBoardChip { Headers = [new BoardHeader(1, "A", 1, true, 50, 0), new BoardHeader(2, "B", 1, true, 50, 45)] });
        var fans = src.DescribeFans(src.Enumerate()[0]);
        Assert.Equal(30, fans[0].MinPercent);
        Assert.Equal(45, fans[1].MinPercent);
    }

    [Fact]
    public void Describe_IsPure_NoChipCalls()
    {
        var chip = new FakeBoardChip();
        var src = Make(chip);
        var info = src.Enumerate()[0];
        var before = chip.Snapshot().Length;
        src.DescribeFans(info);
        Assert.Equal(before, chip.Snapshot().Length);
        Assert.Empty(src.DescribeFans(new ControllerInfo("nope", "nope", 0, ControllerFamily.Motherboard, true, 0, 0)));
    }

    [Fact]
    public void Open_WritesNothing()
    {
        var chip = new FakeBoardChip();
        var src = Make(chip);
        var info = src.Enumerate()[0];
        using var c = (IDisposable)src.Open(info, true);
        Assert.DoesNotContain(chip.Snapshot(), x => x.StartsWith("SetSoftware") || x.StartsWith("SetDefault"));
        Assert.Throws<IOException>(() => src.Open(new ControllerInfo("nope", "nope", 0, ControllerFamily.Motherboard, true, 0, 0), true));
    }

    [Fact]
    public void Enumerate_KnownChip_NotReadAgain()
    {
        var chip = new FakeBoardChip();
        var src = Make(chip);
        src.Enumerate();
        Assert.Equal(chip.Id, Assert.Single(src.Enumerate()).Key);
        Assert.Equal(1, chip.Count("Refresh"));
    }

    [Fact]
    public async Task Enumerate_ChipLosesItsFans_NoLongerListed_ThenBack()
    {
        var chip = new FakeBoardChip();
        var src = Make(chip);
        var headers = chip.Headers;
        using var c = (BoardController)src.Open(src.Enumerate()[0], true);
        chip.Headers = []; // the driver came back without fan sensors
        Assert.Null(await c.ReadFanAsync(1, RequestPriority.Fan, default));
        Assert.Empty(src.Enumerate()); // the engine's sign that it is gone
        chip.Headers = headers;
        Assert.Single(src.Enumerate());
    }

    [Fact]
    public void Enumerate_OneChipThrows_OthersListed()
    {
        var bad = new FakeBoardChip { Id = "/bad", ThrowOnRefresh = true };
        var good = new FakeBoardChip { Id = "/good" };
        var list = Make(bad, good).Enumerate();
        Assert.Equal("/good", Assert.Single(list).Key);
    }

    [Fact]
    public void Enumerate_AllThrow_Rethrows()
    {
        var bad = new FakeBoardChip { ThrowOnRefresh = true };
        Assert.Throws<InvalidOperationException>(() => Make(bad).Enumerate());
    }

    [Fact]
    public void Enumerate_KnownChipRefreshThrows_StaysListedWithOldHeaders()
    {
        var chip = new FakeBoardChip { Headers = [new BoardHeader(3, "Old Fan", 1, true, 50, 0)] };
        var src = Make(chip);
        Assert.Single(src.Enumerate());
        chip.Headers = [new BoardHeader(9, "New Fan", 1, true, 50, 0)];
        chip.ThrowOnRefresh = true;
        var list = src.Enumerate();
        var info = Assert.Single(list);
        Assert.Equal("Old Fan", Assert.Single(src.DescribeFans(info)).Name);
        Assert.IsAssignableFrom<IDisposable>(src.Open(info, false));
    }

    [Fact]
    public void Enumerate_NewChipRefreshThrows_Skipped()
    {
        var good = new FakeBoardChip { Id = "/good" };
        var bad = new FakeBoardChip { Id = "/bad", ThrowOnRefresh = true };
        var src = Make(good, bad);
        Assert.Equal("/good", Assert.Single(src.Enumerate()).Key);
    }

    [Fact]
    public void Enumerate_GateHeldElsewhere_ThrowsIOExceptionAfterAboutOneSecond()
    {
        var gate = new object();
        var chip = new FakeBoardChip();
        var src = new MotherboardSource(() => [chip], gate, new FakeClock());
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            lock (gate)
            {
                held.Set();
                release.Wait();
            }
        }) { IsBackground = true };
        holder.Start();
        Assert.True(held.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            var start = Environment.TickCount64;
            var ex = Assert.Throws<IOException>(() => src.Enumerate());
            var elapsedMs = Environment.TickCount64 - start;
            Assert.Equal("board chip busy", ex.Message);
            Assert.InRange(elapsedMs, 900, 2500);
        }
        finally
        {
            release.Set();
            holder.Join(TimeSpan.FromSeconds(5));
        }
        Assert.Single(src.Enumerate()); // the gate is free again: listing works
    }

    [Fact]
    public void Enumerate_ChipRemovedFromProvider_Dropped()
    {
        var a = new FakeBoardChip { Id = "/a" };
        var b = new FakeBoardChip { Id = "/b" };
        IBoardChip[] now = [a, b];
        var src = new MotherboardSource(() => now, new object(), new FakeClock());
        Assert.Equal(2, src.Enumerate().Count);
        now = [a];
        Assert.Equal("/a", Assert.Single(src.Enumerate()).Key);
        Assert.Throws<IOException>(() => src.Open(new ControllerInfo("/b", "/b", 0, ControllerFamily.Motherboard, true, 0, 0), false));
    }
}

public class GraphicsCardSourceTests
{
    private static GraphicsCardSource Make(params IBoardChip[] chips) => new(() => chips, new object(), new FakeClock());

    [Fact]
    public void GraphicsCard_IdKindFamily()
    {
        var src = Make(new FakeBoardChip { Headers = [new BoardHeader(1, "GPU Fan 1", 1100, true, 30, 30)] });
        Assert.Equal(FanSourceIds.GraphicsCard, src.Id);
        Assert.Equal(FanSourceKind.GraphicsCard, src.Kind);
        var d = Assert.Single(src.Enumerate());
        Assert.Equal(ControllerFamily.GraphicsCard, d.Family);
        var f = Assert.Single(src.DescribeFans(d));
        Assert.Equal(new FanKey("gpu", d.Key, 1), f.Key);
        Assert.Equal(FanCapabilities.Read | FanCapabilities.SetSpeed | FanCapabilities.ReleaseToHardware, f.Capabilities);
        Assert.Equal(30, f.MinPercent);
    }

    [Fact]
    public void GraphicsCard_NeverLikelyPump()
    {
        var src = Make(new FakeBoardChip { Headers = [new BoardHeader(1, "Pump", 1100, true, 30, 30)] });
        Assert.False(Assert.Single(src.DescribeFans(src.Enumerate()[0])).LikelyPump);
    }

    [Fact]
    public void GraphicsCard_HigherCardMinimum_Kept()
    {
        var src = Make(new FakeBoardChip { Headers = [new BoardHeader(1, "GPU Fan 1", 1100, true, 45, 45)] });
        Assert.Equal(45, Assert.Single(src.DescribeFans(src.Enumerate()[0])).MinPercent);
    }

    [Fact]
    public void GraphicsCard_Open_ControllerHasCardFamily()
    {
        var src = Make(new FakeBoardChip { Headers = [new BoardHeader(1, "GPU Fan 1", 1100, true, 30, 30)] });
        using var c = src.Open(src.Enumerate()[0], sendInit: false);
        Assert.Equal(ControllerFamily.GraphicsCard, c.Info.Family);
    }
}
