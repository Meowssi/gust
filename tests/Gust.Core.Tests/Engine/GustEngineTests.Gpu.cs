using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Engine;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;

namespace Gust.Core.Tests.Engine;

/// <summary>v2 piece 3: graphics card fans follow the same rules as motherboard fans, in the "Graphics card" group by default.</summary>
public sealed partial class GustEngineTests
{
    private const string Gpu1 = "gpu|gpu-card|1";

    private FakeDiscovery GpuCard() => new(_clock, FakeDiscovery.Quad("gpu-card", 0x2260));

    private async Task<(GustEngine E, FakeController Card)> GpuStarted(GustSettings s)
    {
        var card = GpuCard();
        var e = NewEngine([new ThermaltakeSource(_discovery), new FakeSource(card, "gpu", FanSourceKind.GraphicsCard, 2)], s);
        await e.StartAsync().WaitAsync(Wait);
        Temps(e);
        await Tick(e);
        return (e, card.Get("gpu-card"));
    }

    [Fact]
    public async Task Gpu_LeftAlone_NeverWritten_NotEvenByFinal()
    {
        var (e, card) = await GpuStarted(Manual(40));
        for (var t = 1; t <= 3; t++) await Second(e, gpu: 90);  // an emergency too (GPU backstop)
        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);
        Assert.Empty(card.Writes);
        Assert.Equal(0, card.ReleaseAttempts);
    }

    [Fact]
    public async Task Gpu_HandedOver_InGpuGroup_FollowsGpuCurve()
    {
        var (e, card) = await GpuStarted(CardAuto(Manual(40)) with { HandedOver = [Gpu1] });
        Assert.Equal((100, RequestPriority.Urgent), (card.Writes[0].Percent, card.Writes[0].Priority)); // start: 100% first
        for (var t = 1; t <= 30; t++) await Second(e, gpu: 45);
        Assert.Equal(40, card.LastWrite(1)!.Value.Percent);           // 40% at or below 50 °C
        Assert.Null(card.LastWrite(2));                                // fan 2 is left alone
        Assert.Contains(Gpu1, e.BuildState().Groups.Single(g => g.Id == GustSettings.GpuId).FanKeys);

        for (var t = 1; t <= 30; t++) await Second(e, gpu: 65);
        Assert.Equal(70, card.LastWrite(1)!.Value.Percent);           // halfway between 50 and 80 °C
        Assert.Null(card.LastWrite(2));
    }

    [Fact]
    public async Task Gpu_HandedOver_StaleTemperatures_100()
    {
        var (e, card) = await GpuStarted(CardAuto(Manual(40)) with { HandedOver = [Gpu1] });
        for (var t = 1; t <= 30; t++) await Second(e, gpu: 45);
        Assert.Equal(40, card.LastWrite(1)!.Value.Percent);
        for (var t = 1; t <= 12; t++) await Second(e, temps: false);
        Assert.Equal(100, card.LastWrite(1)!.Value.Percent);
        Assert.Null(card.LastWrite(2));
    }

    [Fact]
    public async Task Gpu_HandedOver_Final_Urgent100_ThenSealed()
    {
        var (e, card) = await GpuStarted(Manual(40) with { HandedOver = [Gpu1] });
        for (var t = 1; t <= 30; t++) await Second(e, gpu: 45);
        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);
        Assert.Equal((100, RequestPriority.Urgent), (card.LastWrite(1)!.Value.Percent, card.LastWrite(1)!.Value.Priority));
        Assert.True(card.Sealed);
        Assert.Null(card.LastWrite(2));
    }

    [Fact]
    public async Task Gpu_HandBack_ReleasedToTheCard()
    {
        var (e, card) = await GpuStarted(Manual(40) with { HandedOver = [Gpu1] });
        e.Apply(new SetHandedOver(MessageCodec.ProtocolVersion, Gpu1, false));
        await Second(e);
        Assert.Equal("release 1", card.Events[^1]);
        Assert.Empty(_store.Load().HandedOver);
        Assert.Empty(_store.Load().ReleasingKeys);
    }
}
