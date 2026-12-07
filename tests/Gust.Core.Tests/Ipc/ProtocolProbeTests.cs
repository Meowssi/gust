using Gust.Core.Ipc;

namespace Gust.Core.Tests.Ipc;

public class ProtocolProbeTests
{
    [Fact]
    public void Probe_StateFromAnotherVersion_GivesItsVersion_OthersNull()
    {
        Assert.Equal(1, ProtocolProbe.OtherStateVersion("""{"type":"state","v":1,"whatever":true}"""));
        Assert.Equal(0, ProtocolProbe.OtherStateVersion("""{"type":"state","v":0}"""));
        Assert.Null(ProtocolProbe.OtherStateVersion($$"""{"type":"state","v":{{MessageCodec.ProtocolVersion}}}"""));
        Assert.Null(ProtocolProbe.OtherStateVersion("""{"type":"heartbeat","v":2}"""));
        Assert.Null(ProtocolProbe.OtherStateVersion("""{"type":"state","v":"2"}"""));
        Assert.Null(ProtocolProbe.OtherStateVersion("""{"type":"state"}"""));
        Assert.Null(ProtocolProbe.OtherStateVersion("[1,2]"));
        Assert.Null(ProtocolProbe.OtherStateVersion("not json"));
    }
}
