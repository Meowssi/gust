using System.Security.Cryptography;

namespace Gust.Update.Tests;

public class UpdateKeysTests
{
    [Fact]
    public void Two_built_in_keys_load_as_P256()
    {
        Assert.Equal(2, UpdateKeys.PublicKeys.Count);
        Assert.Null(ReleaseChecks.KeysProblem(UpdateKeys.PublicKeys));
        foreach (var text in UpdateKeys.PublicKeys)
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(text), out _);
            Assert.Equal("1.2.840.10045.3.1.7", key.ExportParameters(false).Curve.Oid.Value);
            Assert.Equal(text, ReleaseChecks.PublicKeyOf(key)); // the form the release tool compares against
        }
    }

    /// <summary>The release tool reads the keys out of the commit it builds; a layout it cannot read stops every release.</summary>
    [Fact]
    public void The_release_tool_reads_the_same_keys_out_of_the_source_file()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Gust.slnx"))) folder = folder.Parent;
        var source = File.ReadAllText(Path.Combine(folder!.FullName, "src", "Gust.Update", "UpdateKeys.cs"));

        Assert.NotEmpty(UpdateKeys.PublicKeys);
        Assert.Equal(UpdateKeys.PublicKeys, ReleaseChecks.KeysIn(source));
    }
}
