using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Gust.Update.Tests;

/// <summary>A download folder as the tray leaves it: manifest, signature and one zip, signed with a key made for the test.</summary>
internal sealed class TestPackage : IDisposable
{
    public TestPackage()
    {
        Root = Directory.CreateTempSubdirectory("gust-update-test-").FullName;
        Source = Directory.CreateDirectory(Path.Combine(Root, "download")).FullName;
        Destination = Path.Combine(Root, "staged");
    }

    public string Root { get; }
    public string Source { get; }
    public string Destination { get; }
    public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public string PublicKey => Public(Key);
    public string Flavor { get; set; } = Flavors.Standard;
    public AppVersion Version { get; set; } = AppVersion.Parse("2.0.0-beta.5")!;
    public string ZipPath => Path.Combine(Source, Flavors.ZipName(Flavor, Version));
    public string ManifestPath => Path.Combine(Source, "gust-update.json");
    public string SignaturePath => Path.Combine(Source, "gust-update.json.sig");

    public static string Public(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    /// <summary>Writes the zip (by default the exe plus the two text files), then a manifest describing it, then the signature.</summary>
    public TestPackage Write(params string[] entries)
    {
        if (entries.Length == 0) entries = [Flavors.ExeName(Flavor), "LICENSE", "THIRD-PARTY-NOTICES.md"];
        File.Delete(ZipPath);
        using (var zip = ZipFile.Open(ZipPath, ZipArchiveMode.Create))
        {
            foreach (var name in entries)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(Encoding.UTF8.GetBytes("contents of " + name));
            }
        }
        Sign(Manifest().ToUtf8());
        return this;
    }

    public UpdateManifest Manifest(long? size = null, string? hash = null) => new(Version, "What changed.",
        [new ManifestBuild(Flavor, Path.GetFileName(ZipPath),
            size ?? new FileInfo(ZipPath).Length,
            hash ?? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ZipPath))).ToLowerInvariant())]);

    public void Sign(byte[] manifest, ECDsa? key = null)
    {
        File.WriteAllBytes(ManifestPath, manifest);
        File.WriteAllBytes(SignaturePath, ManifestSignature.Sign(manifest, key ?? Key));
    }

    public StagingResult Prepare(string installed = "2.0.0-beta.4", string flavor = Flavors.Standard, IReadOnlyList<string>? keys = null,
        Func<string, string?>? exeVersion = null, string? source = null) =>
        Staging.Prepare(source ?? Source, Destination, keys ?? [PublicKey], flavor, AppVersion.Parse(installed)!,
            exeVersion ?? (_ => Version + "+abc1234"));

    public void Dispose()
    {
        Key.Dispose();
        try { Directory.Delete(Root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
