using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;

namespace Gust.Ai;

/// <summary>
/// The AI build's large third-party files (the Claude SDK, three.js), kept compressed inside Gust-AI.exe because a
/// single-file exe stores everything else at full size. They are unpacked in memory when first needed, never to disk.
/// Built by the PackThirdParty target in Gust.csproj.
/// </summary>
internal static class PackedFiles
{
    private const string Resource = "packed.zip";
    private const string Libraries = "lib/";

    /// <summary>Lets .NET find the packed libraries. Call once at start, before any code that uses them runs.</summary>
    public static void RegisterLibraries() => AssemblyLoadContext.Default.Resolving += static (context, name) =>
        name.Name is { } file && Open($"{Libraries}{file}.dll") is { } library ? context.LoadFromStream(library) : null;

    /// <summary>The unpacked file, or null when there is none of that name.</summary>
    public static MemoryStream? Open(string path)
    {
        using var zip = OpenZip();
        if (zip.GetEntry(path) is not { } entry) return null;
        var unpacked = new MemoryStream((int)entry.Length);
        using (var packed = entry.Open()) packed.CopyTo(unpacked);
        unpacked.Position = 0;
        return unpacked;
    }

    private static ZipArchive OpenZip() =>
        new(Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource) ?? throw new InvalidOperationException("packed files missing"));
}
