using System.Security.Cryptography;
using System.Text;
using Gust.Update;

namespace Gust.Release;

/// <summary><c>new-key</c>: an ECDSA P-256 signing key, written encrypted. The private half never leaves the file.</summary>
internal static class KeyCommand
{
    private const int ShortestPassphrase = 12;
    private const int Iterations = 600_000;

    public static int Run(string path)
    {
        try
        {
            path = Path.GetFullPath(path);
            if (File.Exists(path) || Directory.Exists(path)) return Say.Refuse($"{path} already exists; a key is never written over.");
            if (InACheckout(path)) return Say.Refuse($"{path} is inside a git checkout; a key must be kept outside every repository.");

            var first = Say.Secret($"Passphrase for the new key ({ShortestPassphrase} characters or more): ");
            if (first.Length < ShortestPassphrase) return Say.Refuse($"Shorter than {ShortestPassphrase} characters.");
            var again = Say.Secret("The same passphrase again: ");
            if (!first.AsSpan().SequenceEqual(again)) return Say.Refuse("The two did not match.");

            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var locked = key.ExportEncryptedPkcs8PrivateKeyPem(first,
                new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, Iterations));
            Array.Clear(first);
            Array.Clear(again);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(Encoding.ASCII.GetBytes(locked));

            Console.WriteLine($"Key written to {path}. Keep it and the passphrase safe; both are needed to publish a release.");
            Console.WriteLine("Its PUBLIC key (safe to share; it goes into the code):");
            Console.WriteLine();
            Console.WriteLine(ReleaseChecks.PublicKeyOf(key));
            return 0;
        }
        catch (Refused ex)
        {
            return Say.Refuse(ex.Message);
        }
    }

    private static bool InACheckout(string path)
    {
        for (var folder = Directory.GetParent(path); folder is not null; folder = folder.Parent)
        {
            var git = Path.Combine(folder.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git)) return true;
        }
        return false;
    }
}
