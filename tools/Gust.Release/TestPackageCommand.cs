using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Gust.Update;

namespace Gust.Release;

/// <summary><c>test-package</c>: a package a Debug build can install, signed with a throwaway key kept in the folder.</summary>
internal static class TestPackageCommand
{
    public static int Run(string exe, string flavor, string text, string folder)
    {
        if (flavor is not (Flavors.Standard or Flavors.Ai)) return Say.Refuse($"\"{flavor}\" is not a build; use standard or ai.");
        if (AppVersion.Parse(text) is not { } version) return Say.Refuse($"\"{text}\" is not a version.");
        if (!PackageWriter.IsTestVersion(version)) return Say.Refuse("Test packages are numbered beta.90 or higher, so one never looks like a real release.");
        if (!File.Exists(exe)) return Say.Refuse($"No file at {exe}.");
        var reported = FileVersionInfo.GetVersionInfo(Path.GetFullPath(exe)).ProductVersion;
        if (AppVersion.Parse(reported) != version) return Say.Refuse($"The exe says it is {reported}, not {version}. Build it with -p:Version={version}.");

        folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(folder);
        var keyPath = Path.Combine(folder, "test-key.pem");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (File.Exists(keyPath)) key.ImportFromPem(File.ReadAllText(keyPath));
        else File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem()); // a test key only: no real build ever trusts it

        PackageWriter.Write(folder, version, "Test package.", [(flavor, Path.GetFullPath(exe))], [], key);
        var trust = new { feed = folder, publicKey = ReleaseChecks.PublicKeyOf(key) };
        File.WriteAllText(Path.Combine(folder, "update-test.json"), JsonSerializer.Serialize(trust));

        Console.WriteLine($"Test package {version} ({flavor}) written to {folder}");
        Console.WriteLine("A Debug build trusts it only after update-test.json is copied (as administrator) beside the installed Gust.exe.");
        return 0;
    }
}
