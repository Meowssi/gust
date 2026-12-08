using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gust.Update;

namespace Gust.Release;

/// <summary>
/// <c>release</c> (update design §8). It shows exactly what is on origin/master since the last release and builds nothing
/// until its first seven characters are typed back, because building runs the source's own build steps on this PC, next
/// to the key. It signs only what it has just built, in a folder of its own.
/// </summary>
internal static class ReleaseCommand
{
    private const string Repo = "Meowssi/gust";
    private const string Clone = "https://github.com/Meowssi/gust.git";

    public static int Release(string keyPath, string notesPath, bool dryRun)
    {
        try
        {
            if (Console.IsInputRedirected) throw new Refused("Run this yourself in a PowerShell window.");
            keyPath = Path.GetFullPath(keyPath);
            if (!File.Exists(keyPath)) throw new Refused($"No key at {keyPath}.");
            var notes = Notes(notesPath);
            var here = Say.Read(Environment.CurrentDirectory, "git", "rev-parse", "--show-toplevel");

            Say.Run(here, "git", "fetch", "--quiet", "origin", "master");
            var commit = Say.Read(here, "git", "rev-parse", "origin/master");
            if (Say.Read(here, "gh", "api", $"repos/{Repo}/commits/master", "--jq", ".sha") != commit)
                throw new Refused($"origin/master here is not {Repo}'s master on GitHub.");
            var (lastTag, last) = LastRelease(here);
            ShowWhatIsNew(here, lastTag, commit);

            Console.Write($"\nType the first 7 characters of {commit} to release it: ");
            if (Console.ReadLine()?.Trim() != commit[..7]) throw new Refused("Not confirmed.");

            var built = Build(Clone, commit);
            var keys = UpdateKeys.PublicKeys;
            var inSource = ReleaseChecks.KeysIn(File.ReadAllText(Path.Combine(built.Source, "src", "Gust.Update", "UpdateKeys.cs")));
            if (keys.Count < 2) throw new Refused("UpdateKeys.cs needs two public keys, the everyday one and the spare.");
            if (!inSource.SequenceEqual(keys)) throw new Refused("The keys in that commit are not the keys this tool was built with. Update your checkout and run it again.");
            var version = Check(built, last);

            var passphrase = Say.Secret($"Passphrase for {Path.GetFileName(keyPath)}: ");
            using var key = ECDsa.Create();
            try
            {
                key.ImportFromEncryptedPem(File.ReadAllText(keyPath), passphrase);
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                throw new Refused("That passphrase does not open the key.");
            }
            finally
            {
                Array.Clear(passphrase);
            }
            if (!ReleaseChecks.IsOneOf(key, keys)) throw new Refused("That key is not one of the two in UpdateKeys.cs.");

            var package = Package(built, version, notes, key, keys);
            if (dryRun)
            {
                Console.WriteLine($"\nDry run: Gust {version} is built, signed and checked in {package.Folder}. Nothing was published.");
                return 0;
            }
            List<string> create = ["release", "create", $"v{version}", .. package.Assets, "--repo", Repo, "--target", commit,
                "--title", $"Gust {version}", "--notes-file", package.Body];
            if (version.IsBeta) create.Add("--prerelease");
            Say.Run(package.Folder, "gh", [.. create]);
            Console.WriteLine($"\nGust {version} is published.");
            return 0;
        }
        catch (Exception ex) when (ex is Refused or IOException or UnauthorizedAccessException)
        {
            return Say.Refuse(ex.Message);
        }
    }

    public static int Rehearse(string commit, string notesPath)
    {
        try
        {
            var notes = Notes(notesPath);
            var here = Say.Read(Environment.CurrentDirectory, "git", "rev-parse", "--show-toplevel");
            commit = Say.Read(here, "git", "rev-parse", "--verify", commit + "^{commit}");
            var (_, last) = LastRelease(here);
            var built = Build(here, commit);
            var version = Check(built, last);
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); // made here, forgotten here: no Gust trusts it
            var package = Package(built, version, notes, key, [ReleaseChecks.PublicKeyOf(key)]);
            Console.WriteLine($"\nRehearsal: Gust {version} is built, signed with a throwaway key and checked in {package.Folder}.");
            Console.WriteLine("Nothing was published.");
            return 0;
        }
        catch (Exception ex) when (ex is Refused or IOException or UnauthorizedAccessException)
        {
            return Say.Refuse(ex.Message);
        }
    }

    private static string Notes(string path)
    {
        if (!File.Exists(path)) throw new Refused($"No notes file at {path}.");
        var notes = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        return ReleaseChecks.NotesProblem(notes) is { } problem ? throw new Refused(problem) : notes;
    }

    /// <summary>The newest release GitHub has. Asked of GitHub, never of local tags: some here are from an older history.</summary>
    private static (string? Tag, AppVersion? Version) LastRelease(string here)
    {
        using var list = JsonDocument.Parse(Say.Read(here, "gh", "release", "list", "--repo", Repo, "--limit", "100", "--json", "tagName,isDraft"));
        (string? Tag, AppVersion? Version) newest = (null, null);
        foreach (var release in list.RootElement.EnumerateArray())
        {
            if (release.GetProperty("isDraft").GetBoolean()) continue;
            var tag = release.GetProperty("tagName").GetString();
            if (AppVersion.FromTag(tag) is { } version && version.CompareTo(newest.Version) > 0) newest = (tag, version);
        }
        return newest;
    }

    private static void ShowWhatIsNew(string here, string? lastTag, string commit)
    {
        if (lastTag is null)
        {
            Console.WriteLine("There is no earlier release; this is all of master:");
            Say.Run(here, "git", "--no-pager", "log", "--stat", commit);
            return;
        }
        var from = Say.Read(here, "gh", "api", $"repos/{Repo}/commits/{lastTag}", "--jq", ".sha");
        Console.WriteLine($"\nEverything on master since {lastTag} ({from[..7]}):\n");
        Say.Run(here, "git", "--no-pager", "log", "--stat", $"{from}..{commit}");
    }

    private sealed record Built(string Root, string Source, IReadOnlyList<(string Flavor, string ExePath)> Exes);

    /// <summary>Both versions, from a fresh copy of that commit.</summary>
    private static Built Build(string from, string commit)
    {
        var root = Directory.CreateTempSubdirectory("gust-release-").FullName;
        var source = Path.Combine(root, "source");
        Say.Run(root, "git", "clone", "--quiet", "--no-checkout", from, source);
        Say.Run(source, "git", "checkout", "--quiet", "--detach", commit);
        var exes = new List<(string, string)>();
        foreach (var flavor in new[] { Flavors.Standard, Flavors.Ai })
        {
            var output = Path.Combine(root, flavor);
            List<string> publish = ["publish", "src/Gust", "-c", "Release", "-o", output];
            if (flavor == Flavors.Ai) publish.Add("-p:GustAi=true");
            Say.Run(source, "dotnet", [.. publish]);
            exes.Add((flavor, Path.Combine(output, Flavors.ExeName(flavor))));
        }
        return new Built(root, source, exes);
    }

    /// <summary>The version both exes report, once each has passed: releasable, the same, and not telling who built it.</summary>
    private static AppVersion Check(Built built, AppVersion? last)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AppVersion? version = null;
        foreach (var (flavor, exe) in built.Exes)
        {
            var reported = FileVersionInfo.GetVersionInfo(exe).ProductVersion;
            if (ReleaseChecks.VersionProblem(reported, last) is { } problem) throw new Refused(problem);
            var own = AppVersion.Parse(reported)!;
            if (version is not null && own != version) throw new Refused($"The two builds report {version} and {own}.");
            version = own;
            if (PersonalPaths.Find(File.ReadAllBytes(exe), home) is { } found) throw new Refused($"The {flavor} build contains your home folder ({found}).");
        }
        return version!;
    }

    private sealed record Packaged(string Folder, IReadOnlyList<string> Assets, string Body);

    /// <summary>Zips, manifest, signature and release page text; then installs nothing but checks both zips exactly as an update would.</summary>
    private static Packaged Package(Built built, AppVersion version, string notes, ECDsa key, IReadOnlyList<string> keys)
    {
        var folder = Path.Combine(built.Root, "release");
        var extras = new[] { Path.Combine(built.Source, "LICENSE"), Path.Combine(built.Source, "THIRD-PARTY-NOTICES.md") };
        PackageWriter.Write(folder, version, notes, built.Exes, extras, key);

        var anyOlder = new AppVersion(0, 0, 0, 0);
        foreach (var (flavor, _) in built.Exes)
        {
            var staged = Staging.Prepare(folder, Path.Combine(built.Root, "check", flavor), keys, flavor, anyOlder,
                exe => FileVersionInfo.GetVersionInfo(exe).ProductVersion);
            if (staged.Refusal != Refusal.None) throw new Refused($"Gust would refuse the {flavor} package ({staged.Refusal}).");
        }

        var body = Path.Combine(built.Root, "release-page.md");
        File.WriteAllText(body, Page(version, notes, built.Exes), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        List<string> assets = [.. built.Exes.Select(e => Path.Combine(folder, Flavors.ZipName(e.Flavor, version))),
            Path.Combine(folder, UpdateManifest.FileName), Path.Combine(folder, UpdateManifest.SignatureFileName)];
        return new Packaged(folder, assets, body);
    }

    private static string Page(AppVersion version, string notes, IReadOnlyList<(string Flavor, string ExePath)> exes)
    {
        var hashes = string.Join('\n', exes.Select(e =>
            $"- `{Flavors.ExeName(e.Flavor)}`: `{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(e.ExePath)))}`"));
        return $"""
            **Early: Gust runs every day on one PC.** Please read the [README](https://github.com/{Repo}#readme) first, especially "How it keeps you safe".

            ## What changed
            {notes}

            ## Which download
            - `{Flavors.ZipName(Flavors.Standard, version)}`: fan and lighting control. No 3D view.
            - `{Flavors.ZipName(Flavors.Ai, version)}`: the same, plus a 3D view of your case and "Build my case with AI" (needs your own Anthropic API key).

            ## Install or update
            If your Gust has **Check for updates** on its Settings page, use that. Otherwise, once by hand:
            1. Download one zip below and unzip it.
            2. Open PowerShell **as administrator** in that folder.
            3. Run `.\Gust.exe --install` (`.\Gust-AI.exe --install` for the AI version).

            You need Windows 10 or 11 (64-bit), the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64) and admin rights. Gust is not code-signed, so Windows SmartScreen may warn you. Gust closes Thermaltake's TT RGB PLUS and turns off its startup task; uninstalling turns it back on.

            ## Found a problem?
            See "Known limits" in the README, then [open an issue](https://github.com/{Repo}/issues) with what you did, what happened, and the logs from `C:\ProgramData\Gust\logs` and `%LOCALAPPDATA%\Gust\logs`.

            SHA-256:
            {hashes}
            """;
    }
}
