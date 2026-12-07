using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gust.Core.Ipc;

/// <summary>
/// Reads just enough of a line <see cref="MessageCodec"/> refused to tell a tray "the service speaks another
/// version" (spec §7: such a tray says "restart Gust" and sends no commands). Never throws.
/// </summary>
public static class ProtocolProbe
{
    /// <summary>The line's <c>v</c> when it is a <c>state</c> whose integer <c>v</c> is not <see cref="MessageCodec.ProtocolVersion"/>; otherwise null.</summary>
    public static int? OtherStateVersion(string line)
    {
        if (line is null) return null;
        try
        {
            if (JsonNode.Parse(line) is not JsonObject obj) return null;
            if (obj["type"] is not JsonValue t || !t.TryGetValue<string>(out var type) || type != "state") return null;
            if (obj["v"] is not JsonValue v || v.GetValueKind() != JsonValueKind.Number || !v.TryGetValue<int>(out var version)) return null;
            return version == MessageCodec.ProtocolVersion ? null : version;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
