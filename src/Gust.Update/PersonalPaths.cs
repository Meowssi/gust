using System.Text;

namespace Gust.Update;

/// <summary>
/// Looks for the builder's home folder inside a built file, so a release never tells the world who built it. The build maps
/// source paths away (Directory.Build.props); this is the check that it worked.
/// </summary>
public static class PersonalPaths
{
    /// <summary>The form of the folder found, or null. Looks for "…\Users\name" in either slash, in UTF-8 and UTF-16, any case.</summary>
    public static string? Find(byte[] data, string userProfile)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrEmpty(userProfile);
        var parts = userProfile.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) throw new ArgumentException($"\"{userProfile}\" is not a home folder.", nameof(userProfile));

        var haystack = Lower(data.ToArray());
        foreach (var slash in new[] { '\\', '/' })
        {
            var needle = $"{parts[^2]}{slash}{parts[^1]}";
            foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode })
            {
                if (haystack.AsSpan().IndexOf(Lower(encoding.GetBytes(needle))) >= 0) return needle;
            }
        }
        return null;
    }

    /// <summary>A to Z only, the same way on both sides of the search.</summary>
    private static byte[] Lower(byte[] bytes)
    {
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] is >= (byte)'A' and <= (byte)'Z') bytes[i] += 32;
        }
        return bytes;
    }
}
