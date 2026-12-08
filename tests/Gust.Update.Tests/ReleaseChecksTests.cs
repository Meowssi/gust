using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Gust.Update.Tests;

public class ReleaseChecksTests
{
    private const string Home = @"C:\Users\Some Builder";

    private static AppVersion V(string text) => AppVersion.Parse(text)!;

    private static byte[] Around(byte[] middle) => [1, 2, 3, .. middle, 4, 5];

    [Theory]
    [InlineData(@"C:\Users\Some Builder\src\Gust\Program.cs")]
    [InlineData("C:/Users/Some Builder/src/Gust/Program.cs")]
    [InlineData(@"c:\users\some builder\x.pdb")]
    [InlineData(@"\Users\Some Builder\x")]
    public void The_builder_s_home_folder_is_found_in_either_encoding_and_with_either_slash(string path)
    {
        Assert.NotNull(PersonalPaths.Find(Around(Encoding.UTF8.GetBytes(path)), Home));
        Assert.NotNull(PersonalPaths.Find(Around(Encoding.Unicode.GetBytes(path)), Home));
    }

    [Fact]
    public void Clean_data_and_other_people_s_folders_are_not()
    {
        Assert.Null(PersonalPaths.Find(Encoding.UTF8.GetBytes(@"/_/src/Gust/Program.cs C:\Users\runner\x"), Home));
        Assert.Null(PersonalPaths.Find([], Home));
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"C:\")]
    public void A_home_folder_that_would_match_everything_is_refused(string home) =>
        Assert.Throws<ArgumentException>(() => PersonalPaths.Find([1, 2, 3], home));

    [Fact]
    public void The_keys_are_read_from_the_source_file()
    {
        var source = """
            public static class UpdateKeys
            {
                // "not a key"
                public static IReadOnlyList<string> PublicKeys { get; } = ["MFkwEwYHKoZIzj0CAQ+/aaaa=", "MFkwEwYHKoZIzj0CAQ+/bbbb=="];
            }
            """;
        Assert.Equal(new[] { "MFkwEwYHKoZIzj0CAQ+/aaaa=", "MFkwEwYHKoZIzj0CAQ+/bbbb==" }, ReleaseChecks.KeysIn(source));
        Assert.Empty(ReleaseChecks.KeysIn("public static IReadOnlyList<string> PublicKeys { get; } = [];"));
        Assert.Empty(ReleaseChecks.KeysIn("nothing here"));
    }

    [Theory]
    [InlineData("2.1.0+abc1234", "2.0.0-beta.5", null)]
    [InlineData("2.1.1+abc", "2.1.0", null)]
    [InlineData("2.1.0+abc", null, null)]
    [InlineData("2.1.0+abc", "2.1.0", "not newer")]
    [InlineData("2.0.9+abc", "2.1.0", "not newer")]
    [InlineData("2.1.0-beta.05+abc", "2.0.0", "read back")]
    [InlineData("02.1.0+abc", "2.0.0", "read back")]
    [InlineData("2.1.0-beta.90+abc", "2.0.0", "test")]
    [InlineData("nonsense", "2.0.0", "not a version")]
    [InlineData(null, "2.0.0", "not a version")]
    public void Only_a_real_newer_version_that_reads_back_as_itself_is_released(string? built, string? last, string? problem)
    {
        var found = ReleaseChecks.VersionProblem(built, last is null ? null : V(last));
        if (problem is null) Assert.Null(found);
        else Assert.Contains(problem, found);
    }

    [Theory]
    [InlineData("What changed.", null)]
    [InlineData("", "empty")]
    [InlineData("  \n ", "empty")]
    public void Release_notes_must_say_something(string notes, string? problem)
    {
        var found = ReleaseChecks.NotesProblem(notes);
        if (problem is null) Assert.Null(found);
        else Assert.Contains(problem, found);
    }

    [Fact]
    public void Release_notes_over_the_limit_are_refused() =>
        Assert.Contains("2000", ReleaseChecks.NotesProblem(new string('x', 2001)));

    [Fact]
    public void Releasing_needs_two_different_keys()
    {
        Assert.NotNull(ReleaseChecks.KeysProblem([]));
        Assert.NotNull(ReleaseChecks.KeysProblem(["AAAA"]));
        Assert.Contains("different", ReleaseChecks.KeysProblem(["AAAA", "AAAA"]));
        Assert.Null(ReleaseChecks.KeysProblem(["AAAA", "BBBB"]));
    }

    /// <summary>The owner signs what the review showed, so a change made inside a merge commit has to be on it.</summary>
    [Fact]
    public void The_review_before_a_release_names_a_file_that_only_a_merge_commit_added()
    {
        var repo = Directory.CreateTempSubdirectory("gust-review-").FullName;
        try
        {
            Git(repo, "init", "--quiet", "--initial-branch=main");
            File.WriteAllText(Path.Combine(repo, "base.txt"), "base");
            Git(repo, "add", ".");
            Git(repo, "commit", "--quiet", "-m", "base");
            var from = Git(repo, "rev-parse", "HEAD").Trim();
            Git(repo, "checkout", "--quiet", "-b", "side");
            File.WriteAllText(Path.Combine(repo, "side.txt"), "side");
            Git(repo, "add", ".");
            Git(repo, "commit", "--quiet", "-m", "side");
            Git(repo, "checkout", "--quiet", "main");
            Git(repo, "merge", "--quiet", "--no-ff", "--no-commit", "side");
            File.WriteAllText(Path.Combine(repo, "slipped-in.txt"), "not on the side branch");
            Git(repo, "add", ".");
            Git(repo, "commit", "--quiet", "-m", "Merge pull request");
            var to = Git(repo, "rev-parse", "HEAD").Trim();

            foreach (var since in new[] { from, null })
            {
                var shown = string.Concat(ReleaseChecks.ReviewCommands(since, to).Select(args => Git(repo, args)));
                Assert.Contains("slipped-in.txt", shown);
                Assert.Contains("side.txt", shown);
            }
        }
        finally
        {
            foreach (var file in Directory.GetFiles(repo, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(repo, recursive: true); // git marks its objects read-only
        }
    }

    private static string Git(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, UseShellExecute = false };
        string[] fixedSettings = ["-c", "user.name=test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false",
            "-c", "core.autocrlf=false", "-c", "core.hooksPath=no-hooks"];
        foreach (var arg in fixedSettings.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output;
    }

    [Fact]
    public void A_key_is_known_by_its_public_half()
    {
        using var mine = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = new[] { ReleaseChecks.PublicKeyOf(mine) };
        Assert.True(ReleaseChecks.IsOneOf(mine, keys));
        Assert.False(ReleaseChecks.IsOneOf(other, keys));
    }

    [Fact]
    public void A_manifest_written_for_a_release_reads_back_the_same_and_verifies()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var written = new UpdateManifest(V("2.1.0"), "Line one.\nLine \"two\".",
            [new ManifestBuild(Flavors.Standard, "Gust-v2.1.0.zip", 5, new string('a', 64)),
             new ManifestBuild(Flavors.Ai, "Gust-AI-v2.1.0.zip", 6, new string('b', 64))]);
        var bytes = written.ToUtf8();

        var read = UpdateManifest.Parse(bytes, out var error)!;

        Assert.Null(error);
        Assert.Equal(written.Version, read.Version);
        Assert.Equal(written.Notes, read.Notes);
        Assert.Equal(written.Builds, read.Builds);
        Assert.True(ManifestSignature.Verify(bytes, ManifestSignature.Sign(bytes, key), [ReleaseChecks.PublicKeyOf(key)]));
    }
}
