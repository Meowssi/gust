using System.IO.Compression;
using System.Security.Cryptography;

namespace Gust.Update;

public enum Refusal
{
    None,
    NotSigned,
    BadManifest,
    WrongFlavor,
    NotNewer,
    BetaOnFinal,
    BadFolder,
    MissingFile,
    TooBig,
    WrongSize,
    WrongHash,
    BadPackage,
    WrongExeVersion,
    CannotCopy,
}

public sealed record StagingResult(Refusal Refusal, AppVersion? Version, string? ExePath);

/// <summary>
/// Everything the elevated step does with a download before any of it is run: copy it somewhere only administrators can
/// write, then judge the COPIES, never the originals (which a user-level program could swap at any moment).
/// </summary>
public static class Staging
{
    /// <param name="source">The folder the tray downloaded into: user-writable, trusted for nothing.</param>
    /// <param name="destination">The admin-only folder; the exe ends up in <c>new\</c> inside it, and only when every check passed.</param>
    /// <param name="flavor">The running install's own build.</param>
    /// <param name="installed">The running install's own version.</param>
    /// <param name="exeVersion">The version an exe reports about itself.</param>
    public static StagingResult Prepare(string source, string destination, IReadOnlyList<string> publicKeys, string flavor,
        AppVersion installed, Func<string, string?> exeVersion)
    {
        ArgumentException.ThrowIfNullOrEmpty(destination);
        ArgumentNullException.ThrowIfNull(publicKeys);
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentNullException.ThrowIfNull(exeVersion);
        var made = Path.Combine(destination, "new", Flavors.ExeName(flavor));
        try
        {
            Remove(made);
            var result = Check(source, destination, made, publicKeys, flavor, installed, exeVersion);
            if (result.Refusal != Refusal.None) Remove(made);
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { Remove(made); }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
            return Refused(Refusal.CannotCopy);
        }
    }

    /// <summary>File.Delete throws when the folder is not there yet.</summary>
    private static void Remove(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    private static StagingResult Check(string source, string destination, string made, IReadOnlyList<string> publicKeys,
        string flavor, AppVersion installed, Func<string, string?> exeVersion)
    {
        if (!IsLocalFolder(source)) return Refused(Refusal.BadFolder);
        Directory.CreateDirectory(destination);

        var manifestCopy = Path.Combine(destination, UpdateManifest.FileName);
        var signatureCopy = Path.Combine(destination, UpdateManifest.SignatureFileName);
        var refusal = CopyIn(Path.Combine(source, UpdateManifest.FileName), manifestCopy, UpdateLimits.ManifestBytes);
        if (refusal == Refusal.None)
            refusal = CopyIn(Path.Combine(source, UpdateManifest.SignatureFileName), signatureCopy, UpdateLimits.SignatureBytes);
        if (refusal != Refusal.None) return Refused(refusal);

        var manifestBytes = File.ReadAllBytes(manifestCopy);
        if (!ManifestSignature.Verify(manifestBytes, File.ReadAllBytes(signatureCopy), publicKeys)) return Refused(Refusal.NotSigned);
        if (UpdateManifest.Parse(manifestBytes, out _, flavor) is not { } manifest) return Refused(Refusal.BadManifest);
        if (manifest.Builds.FirstOrDefault(b => b.Flavor == flavor) is not { } build) return Refused(Refusal.WrongFlavor);
        if (manifest.Version.CompareTo(installed) <= 0) return Refused(Refusal.NotNewer);
        if (!AppVersion.Offers(installed, manifest.Version)) return Refused(Refusal.BetaOnFinal);

        var zip = Path.Combine(destination, build.File); // the manifest check made this a fixed plain name
        refusal = CopyIn(Path.Combine(source, build.File), zip, UpdateLimits.BuildBytes);
        if (refusal != Refusal.None) return Refused(refusal);
        if (new FileInfo(zip).Length != build.Size) return Refused(Refusal.WrongSize);
        using (var stream = File.OpenRead(zip))
        {
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(build.Sha256, StringComparison.OrdinalIgnoreCase))
                return Refused(Refusal.WrongHash);
        }

        if (!Extract(zip, Flavors.ExeName(flavor), made)) return Refused(Refusal.BadPackage);
        return AppVersion.Parse(exeVersion(made)) == manifest.Version
            ? new StagingResult(Refusal.None, manifest.Version, made)
            : Refused(Refusal.WrongExeVersion);
    }

    /// <summary>A full path on this PC to a real folder: not a network share (reading one would sign in to it as an administrator) and not a link.</summary>
    private static bool IsLocalFolder(string folder)
    {
        if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder) || folder.StartsWith('\\') || folder.StartsWith('/')) return false;
        if (Path.GetPathRoot(folder) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Network) return false;
        var info = new DirectoryInfo(folder);
        return info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    /// <summary>Copies at most <paramref name="limit"/> bytes, counted while copying (the file may grow underneath).</summary>
    private static Refusal CopyIn(string from, string to, long limit)
    {
        var info = new FileInfo(from);
        if (!info.Exists) return Refusal.MissingFile;
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return Refusal.BadFolder;
        using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None);
        return CopyCapped(input, output, limit) ? Refusal.None : Refusal.TooBig;
    }

    private static bool CopyCapped(Stream input, Stream output, long limit)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > limit) return false;
            output.Write(buffer, 0, read);
        }
        return true;
    }

    /// <summary>Writes the one entry named <paramref name="exeName"/> at the zip's top to <paramref name="to"/>; nothing else leaves the zip.</summary>
    private static bool Extract(string zipPath, string exeName, string to)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var entries = zip.Entries.Where(e => e.FullName.Equals(exeName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (entries.Count != 1) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            using var input = entries[0].Open();
            using var output = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None);
            return CopyCapped(input, output, UpdateLimits.ExeBytes);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static StagingResult Refused(Refusal why) => new(why, null, null);
}
