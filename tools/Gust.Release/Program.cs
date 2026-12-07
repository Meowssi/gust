using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Gust.Update;

// test-package <exe> <standard|ai> <version> <folder>
// Makes an update package a Debug build can install, signed with a throwaway key kept in <folder>.
if (args is not ["test-package", var exe, var flavor, var text, var folder])
{
    Console.WriteLine("usage: Gust.Release test-package <exe> <standard|ai> <version> <folder>");
    return 2;
}
if (flavor is not (Flavors.Standard or Flavors.Ai)) return Refuse($"\"{flavor}\" is not a build; use standard or ai.");
if (AppVersion.Parse(text) is not { } version) return Refuse($"\"{text}\" is not a version.");
if (!PackageWriter.IsTestVersion(version)) return Refuse("Test packages are numbered beta.90 or higher, so one never looks like a real release.");
if (!File.Exists(exe)) return Refuse($"No file at {exe}.");
var reported = FileVersionInfo.GetVersionInfo(Path.GetFullPath(exe)).ProductVersion;
if (AppVersion.Parse(reported) != version) return Refuse($"The exe says it is {reported}, not {version}. Build it with -p:Version={version}.");

folder = Path.GetFullPath(folder);
Directory.CreateDirectory(folder);
var keyPath = Path.Combine(folder, "test-key.pem");
using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
if (File.Exists(keyPath)) key.ImportFromPem(File.ReadAllText(keyPath));
else File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem()); // a test key only: no real build ever trusts it

PackageWriter.Write(folder, version, "Test package.", [(flavor, Path.GetFullPath(exe))], [], key);
var trust = new { feed = folder, publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) };
File.WriteAllText(Path.Combine(folder, "update-test.json"), JsonSerializer.Serialize(trust));

Console.WriteLine($"Test package {version} ({flavor}) written to {folder}");
Console.WriteLine($"A Debug build trusts it only after update-test.json is copied (as administrator) beside the installed Gust.exe.");
return 0;

static int Refuse(string why)
{
    Console.WriteLine(why + " Nothing was written.");
    return 1;
}
