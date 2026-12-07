using Gust.Core.Devices;
using Gust.Core.Engine;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Settings;

namespace Gust.Core.Tests.Engine;

public sealed partial class GustEngineTests
{
    private static LightingSettings Solid(byte r, byte g, byte b) => new(Effect.Solid, new Rgb(r, g, b), 100, 1);
    private static readonly Rgb Red = new(255, 0, 0), Blue = new(0, 0, 255), Green = new(0, 255, 0);

    /// <summary>quad-2 in its own group (ctrl-1); every look Solid at full brightness, so the first LED is the colour.</summary>
    private async Task<GustEngine> LitEngine()
    {
        var e = await Started(Manual(40, new() { ["quad-2"] = 70 }));
        e.Apply(new SetLighting(MessageCodec.ProtocolVersion, Solid(255, 0, 0)));
        return e;
    }

    [Fact]
    public async Task Lighting_FanOwnLook_ThenGroup_ThenAllFans()
    {
        var e = await LitEngine();
        e.Apply(new SetGroupLighting(MessageCodec.ProtocolVersion, "ctrl-1", Solid(0, 0, 255)));
        e.Apply(new SetFanLighting(MessageCodec.ProtocolVersion, "tt|quad-1|2", Solid(0, 255, 0)));
        e.SubmitLightingFrame(TimeSpan.Zero);
        Assert.Equal(Green, C("quad-1").FirstLed(2));
        Assert.Equal(Red, C("quad-1").FirstLed(1)); // its group (case) has no look: All fans
        Assert.All(Enumerable.Range(1, 5), p => Assert.Equal(Blue, C("quad-2").FirstLed(p)));
        Assert.Equal(Red, C("trio-1").FirstLed(5));
    }

    [Fact]
    public async Task Lighting_NullLook_FollowsAgain()
    {
        var e = await LitEngine();
        e.Apply(new SetGroupLighting(MessageCodec.ProtocolVersion, "ctrl-1", Solid(0, 0, 255)));
        e.Apply(new SetFanLighting(MessageCodec.ProtocolVersion, "tt|quad-2|1", Solid(0, 255, 0)));
        e.Apply(new SetFanLighting(MessageCodec.ProtocolVersion, "tt|quad-2|1", null));
        e.SubmitLightingFrame(TimeSpan.Zero);
        Assert.Equal(Blue, C("quad-2").FirstLed(1)); // back to its group's
        e.Apply(new SetGroupLighting(MessageCodec.ProtocolVersion, "ctrl-1", null));
        e.SubmitLightingFrame(TimeSpan.Zero);
        Assert.Equal(Red, C("quad-2").FirstLed(1)); // back to All fans
        Assert.Empty(e.BuildState().GroupLighting);
        Assert.Empty(e.BuildState().FanLighting);
    }

    [Fact]
    public async Task Lighting_AllFans_ClearsEveryGroupAndFanLook()
    {
        var e = await LitEngine();
        e.Apply(new SetGroupLighting(MessageCodec.ProtocolVersion, "ctrl-1", Solid(0, 0, 255)));
        e.Apply(new SetFanLighting(MessageCodec.ProtocolVersion, "tt|quad-1|2", Solid(0, 255, 0)));
        e.Apply(new SetLighting(MessageCodec.ProtocolVersion, Solid(0, 255, 0)));
        e.SubmitLightingFrame(TimeSpan.Zero);
        Assert.All(Keys, k => Assert.All(Enumerable.Range(1, 5), p => Assert.Equal(Green, C(k).FirstLed(p))));
        var saved = _store.Load();
        Assert.Null(saved.GroupLighting);
        Assert.Null(saved.FanLighting);
    }

    [Fact]
    public async Task Lighting_State_ListsLooks_AndTheyAreSaved()
    {
        var e = await LitEngine();
        e.Apply(new SetGroupLighting(MessageCodec.ProtocolVersion, "ctrl-1", Solid(0, 0, 255)));
        e.Apply(new SetFanLighting(MessageCodec.ProtocolVersion, "tt|quad-1|2", Solid(0, 255, 0)));
        var s = e.BuildState();
        Assert.Equal([new KeyedLighting("ctrl-1", Solid(0, 0, 255))], s.GroupLighting);
        Assert.Equal([new KeyedLighting("tt|quad-1|2", Solid(0, 255, 0))], s.FanLighting);
        var saved = _store.Load();
        Assert.Equal(Solid(0, 0, 255), saved.GroupLooks["ctrl-1"]);
        Assert.Equal(Solid(0, 255, 0), saved.FanLooks["tt|quad-1|2"]);
    }

    [Fact]
    public async Task Lighting_UnknownGroup_Refused()
    {
        var e = await LitEngine();
        e.Apply(new SetGroupLighting(MessageCodec.ProtocolVersion, "nope", Solid(0, 0, 255)));
        Assert.Empty(e.BuildState().GroupLighting);
    }

    [Fact]
    public async Task Lighting_Signature_ChangesWithAnyLook_AnimatedWhenAnyIs()
    {
        var e = await LitEngine();
        var (first, animated) = e.LightingSignature();
        Assert.False(animated);
        e.Apply(new SetFanLighting(MessageCodec.ProtocolVersion, "tt|quad-1|2", new LightingSettings(Effect.Rainbow, new Rgb(1, 2, 3), 100, 2)));
        var (second, nowAnimated) = e.LightingSignature();
        Assert.NotEqual(first, second);
        Assert.True(nowAnimated);
    }

    [Fact]
    public async Task Lighting_Signature_ChangesWhenAFanMovesGroup()
    {
        var e = await LitEngine();
        var (before, _) = e.LightingSignature();
        e.Apply(new SetFanGroup(MessageCodec.ProtocolVersion, "tt|quad-1|1", "ctrl-1"));
        Assert.NotEqual(before, e.LightingSignature().Signature);
    }

    [Fact]
    public async Task Lighting_FanLooksFull_LooksOfAbsentFansMakeRoom()
    {
        var e = await LitEngine();
        for (var i = 0; i < SettingsValidator.MaxLooks; i++)
            e.Apply(new SetFanLighting(MessageCodec.ProtocolVersion, $"tt|gone-{i}|1", Solid(0, 0, 255)));
        Assert.Equal(SettingsValidator.MaxLooks, e.BuildState().FanLighting.Count);
        e.Apply(new SetFanLighting(MessageCodec.ProtocolVersion, "tt|quad-1|2", Solid(0, 255, 0)));
        Assert.Equal(["tt|quad-1|2"], e.BuildState().FanLighting.Select(k => k.Key));
    }

    [Fact]
    public async Task Lighting_AfterTheSeal_NoFrames()
    {
        var e = await LitEngine();
        e.Apply(new SetFanLighting(MessageCodec.ProtocolVersion, "tt|quad-1|2", Solid(0, 255, 0)));
        await e.EnterFinalFailSafeAsync("test").WaitAsync(Wait);
        var before = C("quad-1").LightingCount;
        e.SubmitLightingFrame(TimeSpan.Zero);
        Assert.Equal(before, C("quad-1").LightingCount);
    }
}
