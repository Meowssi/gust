using System.IO.Compression;
using System.Security.Cryptography;

namespace Gust.Update;

/// <summary>Writes a release's files (the zips, the manifest and its signature) in the form <see cref="Staging"/> accepts.</summary>
public static class PackageWriter
{
    private const int FirstTestBeta = 90;

    /// <summary>Test packages are numbered from beta 90, so one never looks like a real release.</summary>
    public static bool IsTestVersion(AppVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return version.Beta >= FirstTestBeta;
    }

    /// <param name="builds">Each build's flavor and the exe to ship as it.</param>
    /// <param name="extras">Files put beside the exe in every zip (the licence texts).</param>
    public static void Write(string folder, AppVersion version, string notes, IReadOnlyList<(string Flavor, string ExePath)> builds,
        IReadOnlyList<string> extras, ECDsa key)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(builds);
        ArgumentNullException.ThrowIfNull(extras);
        Directory.CreateDirectory(folder);
        var made = new List<ManifestBuild>();
        foreach (var (flavor, exe) in builds)
        {
            var name = Flavors.ZipName(flavor, version);
            var path = Path.Combine(folder, name);
            File.Delete(path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(exe, Flavors.ExeName(flavor));
                foreach (var extra in extras) zip.CreateEntryFromFile(extra, Path.GetFileName(extra));
            }
            using var written = File.OpenRead(path);
            made.Add(new ManifestBuild(flavor, name, written.Length, Convert.ToHexString(SHA256.HashData(written)).ToLowerInvariant()));
        }
        var manifest = new UpdateManifest(version, notes, made).ToUtf8();
        File.WriteAllBytes(Path.Combine(folder, UpdateManifest.FileName), manifest);
        File.WriteAllBytes(Path.Combine(folder, UpdateManifest.SignatureFileName), ManifestSignature.Sign(manifest, key));
    }
}
