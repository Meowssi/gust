using System.Text.Json;

namespace Gust.Update;

public sealed record ManifestBuild(string Flavor, string File, long Size, string Sha256);

/// <summary>
/// <c>gust-update.json</c>: what a release holds. An older Gust reads a newer release's manifest, so format 1 never changes
/// meaning; fields it does not know are ignored.
/// </summary>
public sealed record UpdateManifest(AppVersion Version, string Notes, IReadOnlyList<ManifestBuild> Builds)
{
    public const string FileName = "gust-update.json";
    public const string SignatureFileName = "gust-update.json.sig";
    private const string App = "gust";
    private const int Format = 1;

    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public byte[] ToUtf8() => JsonSerializer.SerializeToUtf8Bytes(
        new { app = App, format = Format, version = Version.ToString(), notes = Notes, builds = Builds }, Options);

    /// <summary>The manifest, or null and why. Never throws. Call only on bytes whose signature has been checked.</summary>
    /// <param name="onlyFlavor">Read this build alone. The others are for other installs: a later release may list builds,
    /// sizes or names this one does not know, and must still be installable here.</param>
    public static UpdateManifest? Parse(byte[] utf8, out string? error, string? onlyFlavor = null)
    {
        ArgumentNullException.ThrowIfNull(utf8);
        try
        {
            using var document = JsonDocument.Parse(utf8);
            var root = document.RootElement;
            if (Text(root, "app") != App) return Fail("not a Gust manifest", out error);
            if (!root.GetProperty("format").TryGetInt32(out var format) || format != Format) return Fail("unknown manifest format", out error);
            var text = Text(root, "version");
            if (AppVersion.Parse(text) is not { } version || version.ToString() != text) return Fail("bad version", out error);
            var notes = Text(root, "notes");
            if (notes is null || notes.Length > UpdateLimits.NotesCharacters) return Fail("bad notes", out error);

            var builds = new List<ManifestBuild>();
            var listed = 0;
            foreach (var element in root.GetProperty("builds").EnumerateArray())
            {
                listed++;
                var flavor = Text(element, "flavor");
                if (flavor is not (Flavors.Standard or Flavors.Ai) || (onlyFlavor is not null && flavor != onlyFlavor)) continue;
                if (builds.Any(b => b.Flavor == flavor)) return Fail("bad build name", out error);
                var file = Text(element, "file");
                if (file != Flavors.ZipName(flavor, version)) return Fail("bad file name", out error);
                if (!element.GetProperty("size").TryGetInt64(out var size) || size is < 1 or > UpdateLimits.BuildBytes) return Fail("bad size", out error);
                var hash = Text(element, "sha256");
                if (hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigit)) return Fail("bad hash", out error);
                builds.Add(new ManifestBuild(flavor, file, size, hash));
            }
            if (listed == 0) return Fail("no builds", out error);

            error = null;
            return new UpdateManifest(version, notes, builds);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return Fail("not a manifest: " + ex.Message, out error);
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static UpdateManifest? Fail(string why, out string? error)
    {
        error = why;
        return null;
    }
}
