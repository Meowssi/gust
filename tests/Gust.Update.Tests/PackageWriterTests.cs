using System.IO.Compression;
using System.Security.Cryptography;

namespace Gust.Update.Tests;

/// <summary>What the release tool writes must be exactly what the elevated step accepts.</summary>
public sealed class PackageWriterTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gust-writer-test-").FullName;
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose()
    {
        _key.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private string File_(string name, string contents)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, contents);
        return path;
    }

    private string PublicKey => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());

    private StagingResult Stage(string folder, string flavor) =>
        Staging.Prepare(folder, Path.Combine(_root, "staged-" + flavor), [PublicKey], flavor,
            AppVersion.Parse("2.0.0-beta.90")!, _ => "2.0.0-beta.91+abc");

    [Fact]
    public void A_written_package_is_accepted_for_each_build_in_it()
    {
        var folder = Path.Combine(_root, "out");
        var licence = File_("LICENSE", "licence");

        PackageWriter.Write(folder, AppVersion.Parse("2.0.0-beta.91")!, "Notes.",
            [(Flavors.Standard, File_("a.bin", "standard exe")), (Flavors.Ai, File_("b.bin", "ai exe"))], [licence], _key);

        foreach (var flavor in new[] { Flavors.Standard, Flavors.Ai })
        {
            var staged = Stage(folder, flavor);
            Assert.Equal(Refusal.None, staged.Refusal);
            Assert.Equal(Flavors.ExeName(flavor), Path.GetFileName(staged.ExePath));
        }
        Assert.Equal("ai exe", File.ReadAllText(Stage(folder, Flavors.Ai).ExePath!));
        using var zip = ZipFile.OpenRead(Path.Combine(folder, Flavors.ZipName(Flavors.Standard, AppVersion.Parse("2.0.0-beta.91")!)));
        Assert.Equal(["Gust.exe", "LICENSE"], zip.Entries.Select(e => e.FullName).Order());
    }

    [Fact]
    public void Writing_into_the_same_folder_again_replaces_the_package()
    {
        var folder = Path.Combine(_root, "out");
        var version = AppVersion.Parse("2.0.0-beta.91")!;
        PackageWriter.Write(folder, version, "Notes.", [(Flavors.Standard, File_("a.bin", "first"))], [], _key);
        PackageWriter.Write(folder, version, "Notes.", [(Flavors.Standard, File_("a.bin", "second"))], [], _key);

        var staged = Stage(folder, Flavors.Standard);

        Assert.Equal(Refusal.None, staged.Refusal);
        Assert.Equal("second", File.ReadAllText(staged.ExePath!));
    }

    [Theory]
    [InlineData("2.0.0-beta.90", true)]
    [InlineData("3.1.0-beta.120", true)]
    [InlineData("2.0.0-beta.89", false)]
    [InlineData("2.0.0-beta.5", false)]
    [InlineData("2.0.0", false)]
    public void Only_beta_90_and_up_may_be_a_test_package(string version, bool allowed) =>
        Assert.Equal(allowed, PackageWriter.IsTestVersion(AppVersion.Parse(version)!));
}
