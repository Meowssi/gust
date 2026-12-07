using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Gust.Update.Tests;

public sealed class StagingTests : IDisposable
{
    private readonly TestPackage _p = new();

    public void Dispose() => _p.Dispose();

    private void Refused(Refusal expected, StagingResult result)
    {
        Assert.Equal(expected, result.Refusal);
        Assert.Null(result.ExePath);
        var made = Path.Combine(_p.Destination, "new");
        Assert.True(!Directory.Exists(made) || Directory.GetFiles(made).Length == 0, "an exe was left behind");
    }

    private void Resign(Func<string, string> change)
    {
        var text = Encoding.UTF8.GetString(File.ReadAllBytes(_p.ManifestPath));
        var changed = change(text);
        Assert.NotEqual(text, changed);
        _p.Sign(Encoding.UTF8.GetBytes(changed));
    }

    [Fact]
    public void A_good_package_extracts_only_the_exe()
    {
        var result = _p.Write().Prepare();

        Assert.Equal(Refusal.None, result.Refusal);
        Assert.Equal(_p.Version, result.Version);
        Assert.Equal(Path.Combine(_p.Destination, "new", "Gust.exe"), result.ExePath);
        Assert.Equal("contents of Gust.exe", File.ReadAllText(result.ExePath!));
        Assert.Equal([result.ExePath!], Directory.GetFiles(Path.Combine(_p.Destination, "new"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void An_ai_install_takes_the_ai_build()
    {
        _p.Flavor = Flavors.Ai;
        var result = _p.Write().Prepare(flavor: Flavors.Ai);

        Assert.Equal(Refusal.None, result.Refusal);
        Assert.Equal("Gust-AI.exe", Path.GetFileName(result.ExePath));
    }

    [Fact]
    public void Signed_by_either_of_two_keys_is_accepted()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _p.Write();
        Assert.Equal(Refusal.None, _p.Prepare(keys: [TestPackage.Public(other), _p.PublicKey]).Refusal);
        Assert.Equal(Refusal.None, _p.Prepare(keys: [_p.PublicKey, TestPackage.Public(other)]).Refusal);
    }

    [Fact]
    public void Signed_by_a_third_key_is_NotSigned()
    {
        using var third = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _p.Write();
        _p.Sign(File.ReadAllBytes(_p.ManifestPath), third);
        Refused(Refusal.NotSigned, _p.Prepare());
    }

    [Fact]
    public void One_changed_byte_in_the_manifest_is_NotSigned()
    {
        _p.Write();
        var bytes = File.ReadAllBytes(_p.ManifestPath);
        bytes[^2] ^= 1;
        File.WriteAllBytes(_p.ManifestPath, bytes);
        Refused(Refusal.NotSigned, _p.Prepare());
    }

    [Fact]
    public void No_built_in_keys_is_NotSigned() => Refused(Refusal.NotSigned, _p.Write().Prepare(keys: []));

    [Fact]
    public void A_key_that_is_not_P256_signs_nothing()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        _p.Write();
        File.WriteAllBytes(_p.SignaturePath, p384.SignData(File.ReadAllBytes(_p.ManifestPath), HashAlgorithmName.SHA256));
        Refused(Refusal.NotSigned, _p.Prepare(keys: [TestPackage.Public(p384), "not base64!"]));
    }

    [Theory]
    [InlineData("\"app\":\"gust\"", "\"app\":\"other\"")]
    [InlineData("\"format\":1", "\"format\":2")]
    [InlineData("\"format\":1", "\"format\":\"1\"")]
    [InlineData("\"version\":\"2.0.0-beta.5\"", "\"version\":\"2.0.0-beta.5+abc\"")]
    [InlineData("\"file\":\"Gust-v2.0.0-beta.5.zip\"", "\"file\":\"..\\\\Gust-v2.0.0-beta.5.zip\"")]
    [InlineData("\"builds\":[", "\"builds\":[], \"was\":[")]
    [InlineData("\"sha256\":\"", "\"sha256\":\"zz")]
    public void A_manifest_that_breaks_a_rule_is_BadManifest(string old, string replacement)
    {
        _p.Write();
        Resign(t => t.Replace(old, replacement));
        Refused(Refusal.BadManifest, _p.Prepare());
    }

    [Fact]
    public void Notes_of_2001_characters_is_BadManifest_and_2000_is_not()
    {
        _p.Write();
        _p.Sign((_p.Manifest() with { Notes = new string('a', 2001) }).ToUtf8());
        Refused(Refusal.BadManifest, _p.Prepare());
        _p.Sign((_p.Manifest() with { Notes = new string('a', 2000) }).ToUtf8());
        Assert.Equal(Refusal.None, _p.Prepare().Refusal);
    }

    [Fact]
    public void An_unknown_extra_field_is_ignored()
    {
        _p.Write();
        Resign(t => t.Replace("\"format\":1", "\"format\":1,\"later\":true"));
        Assert.Equal(Refusal.None, _p.Prepare().Refusal);
    }

    /// <summary>A later release may list builds this one has never heard of, or let another build outgrow today's limit.</summary>
    [Theory]
    [InlineData("{\"flavor\":\"arm64\",\"file\":\"Gust-arm64.zip\",\"size\":1,\"sha256\":\"x\"}")]
    [InlineData("{\"flavor\":\"ai\",\"file\":\"Gust-AI-v2.0.0-beta.5.zip\",\"size\":999999999999,\"sha256\":\"x\"}")]
    public void Another_build_this_one_cannot_read_does_not_matter(string other)
    {
        _p.Write();
        Resign(t => t.Replace("\"builds\":[", "\"builds\":[" + other + ","));
        Assert.Equal(Refusal.None, _p.Prepare().Refusal);
    }

    [Fact]
    public void A_release_with_only_builds_unknown_here_is_WrongFlavor()
    {
        _p.Write();
        Resign(t => t.Replace("\"flavor\":\"standard\"", "\"flavor\":\"other\""));
        Refused(Refusal.WrongFlavor, _p.Prepare());
    }

    [Fact]
    public void A_manifest_survives_writing_and_reading()
    {
        var manifest = _p.Write().Manifest();
        var read = UpdateManifest.Parse(manifest.ToUtf8(), out var error);
        Assert.Null(error);
        Assert.Equal(manifest.Version, read!.Version);
        Assert.Equal(manifest.Notes, read.Notes);
        Assert.Equal(manifest.Builds, read.Builds);
    }

    [Fact]
    public void A_standard_install_offered_only_an_ai_build_is_WrongFlavor()
    {
        _p.Flavor = Flavors.Ai;
        Refused(Refusal.WrongFlavor, _p.Write().Prepare(flavor: Flavors.Standard));
    }

    [Theory]
    [InlineData("2.0.0-beta.5")]
    [InlineData("2.0.0-beta.6")]
    public void An_equal_or_older_version_is_NotNewer(string installed) => Refused(Refusal.NotNewer, _p.Write().Prepare(installed));

    [Fact]
    public void A_beta_offered_to_a_final_is_BetaOnFinal() => Refused(Refusal.BetaOnFinal, _p.Write().Prepare("1.0.0"));

    [Fact]
    public void A_missing_file_is_MissingFile()
    {
        foreach (var missing in new Func<string>[] { () => _p.ZipPath, () => _p.SignaturePath, () => _p.ManifestPath })
        {
            _p.Write();
            File.Delete(missing());
            Refused(Refusal.MissingFile, _p.Prepare());
        }
    }

    [Theory]
    [InlineData("manifest", 64 * 1024 + 1)]
    [InlineData("signature", 1025)]
    [InlineData("zip", 100 * 1024 * 1024 + 1)]
    public void An_oversized_file_is_TooBig(string which, long length)
    {
        _p.Write();
        using (var stream = File.OpenWrite(which == "manifest" ? _p.ManifestPath : which == "signature" ? _p.SignaturePath : _p.ZipPath))
            stream.SetLength(length);
        Refused(Refusal.TooBig, _p.Prepare());
    }

    [Fact]
    public void A_shorter_zip_is_WrongSize()
    {
        _p.Write();
        using (var stream = File.OpenWrite(_p.ZipPath)) stream.SetLength(stream.Length - 1);
        Refused(Refusal.WrongSize, _p.Prepare());
    }

    [Fact]
    public void A_zip_of_the_same_size_but_changed_is_WrongHash()
    {
        _p.Write();
        var bytes = File.ReadAllBytes(_p.ZipPath);
        bytes[40] ^= 1;
        File.WriteAllBytes(_p.ZipPath, bytes);
        Refused(Refusal.WrongHash, _p.Prepare());
    }

    [Theory]
    [InlineData("LICENSE")]
    [InlineData("sub/Gust.exe")]
    [InlineData("Gust.exe", "gust.exe")]
    [InlineData("../Gust.exe")]
    public void A_zip_without_exactly_one_exe_at_its_top_is_BadPackage(params string[] entries) =>
        Refused(Refusal.BadPackage, _p.Write(entries).Prepare());

    [Fact]
    public void A_file_that_is_not_a_zip_is_BadPackage()
    {
        _p.Write();
        File.WriteAllText(_p.ZipPath, "not a zip");
        _p.Sign(_p.Manifest().ToUtf8());
        Refused(Refusal.BadPackage, _p.Prepare());
    }

    [Theory]
    [InlineData("2.0.0-beta.4+abc")]
    [InlineData(null)]
    public void An_exe_reporting_another_version_is_WrongExeVersion(string? reported) =>
        Refused(Refusal.WrongExeVersion, _p.Write().Prepare(exeVersion: _ => reported));

    [Theory]
    [InlineData(@"\\server\share\update")]
    [InlineData("relative\\folder")]
    [InlineData("")]
    public void A_network_or_relative_source_is_BadFolder(string source) => Refused(Refusal.BadFolder, _p.Write().Prepare(source: source));

    [Fact]
    public void A_source_that_is_a_link_is_BadFolder()
    {
        _p.Write();
        var link = Path.Combine(_p.Root, "link");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{_p.Source}\"") { CreateNoWindow = true })!)
            mklink.WaitForExit();
        Assert.True(Directory.Exists(link), "the junction was not made");
        try { Refused(Refusal.BadFolder, _p.Prepare(source: link)); }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void A_destination_that_cannot_be_written_fails_without_throwing()
    {
        _p.Write();
        File.WriteAllText(_p.Destination, "a file where the folder should be"); // stands in for a full disk
        Refused(Refusal.CannotCopy, _p.Prepare());
    }
}
