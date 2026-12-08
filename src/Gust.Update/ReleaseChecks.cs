using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Gust.Update;

/// <summary>What the release tool insists on before it signs anything (update design §8).</summary>
public static partial class ReleaseChecks
{
    [GeneratedRegex(@"PublicKeys\s*\{\s*get;\s*\}\s*=\s*\[(?<list>[^\]]*)\]")]
    private static partial Regex KeyList();

    [GeneratedRegex("\"(?<key>[A-Za-z0-9+/=]+)\"")]
    private static partial Regex Quoted();

    /// <summary>The public keys a copy of <c>UpdateKeys.cs</c> holds: the build made from it trusts these.</summary>
    public static IReadOnlyList<string> KeysIn(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return KeyList().Match(source) is { Success: true } list
            ? [.. Quoted().Matches(list.Groups["list"].Value).Select(m => m.Groups["key"].Value)]
            : [];
    }

    /// <param name="built">The version the built exe reports about itself.</param>
    /// <param name="last">The newest release there is, or null when there is none.</param>
    /// <returns>Why it must not be released, or null.</returns>
    public static string? VersionProblem(string? built, AppVersion? last)
    {
        var text = built?.Split('+')[0];
        if (AppVersion.Parse(text) is not { } version) return $"\"{built}\" is not a version.";
        // The health check after an update compares text, so a number that reads back differently would always be undone.
        if (version.ToString() != text) return $"{text} does not read back as itself ({version}).";
        if (PackageWriter.IsTestVersion(version)) return $"{version} is a test number (beta.90 and up).";
        if (last is not null && version.CompareTo(last) <= 0) return $"{version} is not newer than the last release, {last}.";
        return null;
    }

    /// <summary>The notes go into the signed manifest and are what Gust shows.</summary>
    public static string? NotesProblem(string notes)
    {
        ArgumentNullException.ThrowIfNull(notes);
        if (string.IsNullOrWhiteSpace(notes)) return "The notes are empty.";
        if (notes.Length > UpdateLimits.NotesCharacters) return $"The notes are over {UpdateLimits.NotesCharacters} characters.";
        return null;
    }

    /// <summary>
    /// The git commands that show the owner what they are about to sign: each commit and its files, a merge with everything
    /// it changed (git shows none of that unless asked), then the whole difference once more.
    /// </summary>
    /// <param name="from">The last release's commit, or null when there is no release yet.</param>
    public static IReadOnlyList<string[]> ReviewCommands(string? from, string commit)
    {
        ArgumentException.ThrowIfNullOrEmpty(commit);
        string[] log = ["--no-pager", "log", "--stat=200", "--diff-merges=first-parent", from is null ? commit : $"{from}..{commit}"];
        return from is null ? [log] : [log, ["--no-pager", "diff", "--stat=200", from, commit]];
    }

    /// <summary>An everyday key and a spare: the same one twice leaves no spare.</summary>
    public static string? KeysProblem(IReadOnlyList<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return keys.Distinct(StringComparer.Ordinal).Count() < 2
            ? "UpdateKeys.cs needs two different public keys, the everyday one and the spare."
            : null;
    }

    public static string PublicKeyOf(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    public static bool IsOneOf(ECDsa key, IReadOnlyList<string> publicKeys)
    {
        ArgumentNullException.ThrowIfNull(publicKeys);
        return publicKeys.Contains(PublicKeyOf(key), StringComparer.Ordinal);
    }
}
