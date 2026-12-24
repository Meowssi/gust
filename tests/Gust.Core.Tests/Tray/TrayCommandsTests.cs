using Gust.Core.Control;
using Gust.Core.Devices;
using Gust.Core.Fans;
using Gust.Core.Ipc;
using Gust.Core.Lighting;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Tray;

public class TrayCommandsTests
{
    private const int V = MessageCodec.ProtocolVersion;

    [Fact]
    public void Lighting_OnlyOnChange_NeverInvalid()
    {
        var s = TestStates.Basic();
        Assert.Empty(TrayCommands.Lighting(s, LightingSettings.Default));
        var blue = LightingSettings.Default with { Effect = Effect.Solid, Color = new Rgb(0, 0, 255) };
        Assert.Equal([new SetLighting(V, blue)], TrayCommands.Lighting(s, blue));
        Assert.Throws<ArgumentException>(() => TrayCommands.Lighting(s, blue with { Speed = 5 }));
    }
}
