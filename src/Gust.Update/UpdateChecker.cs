using System.Security.Cryptography;

namespace Gust.Update;

public enum CheckOutcome
{
    UpToDate,
    Available,
    Unreachable,
    NotSigned,
    Unusable,
    NoKeys,
}

/// <param name="Detail">For the log: why it is not <see cref="CheckOutcome.Available"/>.</param>
public sealed record CheckResult(CheckOutcome Outcome, UpdateManifest? Manifest = null, ReleaseCandidate? Release = null,
    byte[]? ManifestBytes = null, byte[]? SignatureBytes = null, string? Detail = null);

/// <summary>
/// The tray's side of an update: is there a newer release signed by the owner, and fetch it. The checks here are a courtesy;
/// the elevated step does every one of them again on its own copies (<see cref="Staging"/>).
/// </summary>
public static class UpdateChecker
{
    /// <summary>The newest release only. When it cannot be used, say so; never fall back to an older one.</summary>
    public static async Task<CheckResult> CheckAsync(IUpdateSource source, AppVersion installed, string flavor,
        IReadOnlyList<string> keys, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0) return new CheckResult(CheckOutcome.NoKeys); // nothing could be accepted, so nothing is asked

        ReleaseCandidate? release;
        try
        {
            release = ReleaseList.Newest(await source.ListAsync(ct).ConfigureAwait(false), installed);
        }
        catch (Exception ex) when (IsFault(ex))
        {
            return new CheckResult(CheckOutcome.Unreachable, Detail: ex.Message);
        }
        if (release is null) return new CheckResult(CheckOutcome.UpToDate);
        if (!release.Assets.TryGetValue(UpdateManifest.FileName, out var manifestAt)
            || !release.Assets.TryGetValue(UpdateManifest.SignatureFileName, out var signatureAt))
            return Unusable($"release {release.Version} has no manifest");

        byte[] manifest, signature;
        try
        {
            manifest = await source.GetAsync(manifestAt, UpdateLimits.ManifestBytes, ct).ConfigureAwait(false);
            signature = await source.GetAsync(signatureAt, UpdateLimits.SignatureBytes, ct).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            return Unusable(ex.Message);
        }
        catch (Exception ex) when (IsFault(ex))
        {
            return new CheckResult(CheckOutcome.Unreachable, Detail: ex.Message);
        }

        if (!ManifestSignature.Verify(manifest, signature, keys))
            return new CheckResult(CheckOutcome.NotSigned, Detail: $"release {release.Version} is not signed by a key this build trusts");
        if (UpdateManifest.Parse(manifest, out var error, flavor) is not { } parsed) return Unusable(error!);
        if (parsed.Version != release.Version) return Unusable($"release {release.Version} holds a manifest for {parsed.Version}");
        if (parsed.Builds.FirstOrDefault(b => b.Flavor == flavor) is not { } build || !release.Assets.ContainsKey(build.File))
            return Unusable($"release {release.Version} has no {flavor} build");
        return new CheckResult(CheckOutcome.Available, parsed, release, manifest, signature);
    }

    /// <summary>
    /// Empties <paramref name="folder"/> of files and puts the build, signature and manifest in it. False, with the folder
    /// empty again, when any of that fails or the build is not what the manifest says; cancelling leaves it empty too.
    /// </summary>
    public static async Task<bool> DownloadAsync(IUpdateSource source, CheckResult found, string flavor, string folder,
        IProgress<int>? percent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        if (found is not { Outcome: CheckOutcome.Available, Manifest: { } manifest, Release: { } release, ManifestBytes: { } manifestBytes, SignatureBytes: { } signatureBytes })
            return false;
        var build = manifest.Builds.First(b => b.Flavor == flavor);
        var zip = Path.Combine(folder, build.File); // the manifest check made this a fixed plain name
        var partial = zip + ".part";
        var done = false;
        try
        {
            Directory.CreateDirectory(folder);
            if (new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint)) return false; // never delete through a link
            Empty(folder);
            await source.SaveAsync(release.Assets[build.File], partial, build.Size, new Share(percent, build.Size), ct).ConfigureAwait(false);
            if (new FileInfo(partial).Length != build.Size) return false;
            var stream = File.OpenRead(partial);
            await using (stream.ConfigureAwait(false))
            {
                var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
                if (!Convert.ToHexString(hash).Equals(build.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
            }
            File.Move(partial, zip);
            await File.WriteAllBytesAsync(Path.Combine(folder, UpdateManifest.SignatureFileName), signatureBytes, ct).ConfigureAwait(false);
            await File.WriteAllBytesAsync(Path.Combine(folder, UpdateManifest.FileName), manifestBytes, ct).ConfigureAwait(false);
            percent?.Report(100);
            done = true;
            return true;
        }
        catch (Exception ex) when (IsFault(ex))
        {
            return false;
        }
        finally
        {
            if (!done) TryEmpty(folder);
        }
    }

    private static bool IsFault(Exception ex) =>
        ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or FormatException;

    private static CheckResult Unusable(string why) => new(CheckOutcome.Unusable, Detail: why);

    private static void Empty(string folder)
    {
        foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
    }

    private static void TryEmpty(string folder)
    {
        try
        {
            if (Directory.Exists(folder) && !new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint)) Empty(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // left behind; the next download empties the folder, and the elevated step judges whatever is there
        }
    }

    /// <summary>Bytes so far as a share of the build, short of 100 until it has been checked.</summary>
    private sealed class Share(IProgress<int>? to, long size) : IProgress<long>
    {
        public void Report(long value) => to?.Report((int)Math.Clamp(value * 100 / size, 0, 99));
    }
}
