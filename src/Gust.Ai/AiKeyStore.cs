using System.Security.Cryptography;
using System.Text;

namespace Gust.Ai;

/// <summary>
/// The user's own Claude API key (AI case spec): one file in their own profile, encrypted with Windows DPAPI for the current user.
/// The key is never logged, never sent to the service and never written anywhere in plain text. Nothing here throws; a method that
/// can fail returns why, in words that never contain the key.
/// </summary>
public sealed class AiKeyStore
{
    private static readonly byte[] Entropy = "Gust AI case API key v1"u8.ToArray();
    private readonly string _path;

    public AiKeyStore(string path) => _path = path;

    /// <summary><c>%LOCALAPPDATA%\Gust\ai-key.bin</c>.</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gust", "ai-key.bin");

    public bool HasKey => File.Exists(_path);

    /// <summary>Null when the text could be a key; otherwise why not.</summary>
    public static string? Check(string? key)
    {
        var k = key?.Trim() ?? "";
        if (k.Length == 0) return "Enter your API key first.";
        if (k.Length is < 8 or > 512 || k.Any(c => c is < '!' or > '~')) return "That does not look like an API key.";
        return null;
    }

    public string? Save(string key)
    {
        if (Check(key) is { } bad) return bad;
        var plain = Encoding.UTF8.GetBytes(key.Trim());
        try
        {
            var sealedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp = _path + ".tmp";
            File.WriteAllBytes(temp, sealedBytes);
            File.Move(temp, _path, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return "Could not save the key: " + ex.Message;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>The saved key, or null when there is none or this Windows account cannot open it.</summary>
    public string? Load()
    {
        byte[]? plain = null;
        try
        {
            if (!File.Exists(_path) || new FileInfo(_path).Length > 8192) return null;
            plain = ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.CurrentUser);
            var key = Encoding.UTF8.GetString(plain);
            return Check(key) is null ? key : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return null;
        }
        finally
        {
            if (plain is not null) CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>Deletes the saved key. Null when it is gone (or never was).</summary>
    public string? Forget()
    {
        try
        {
            File.Delete(_path + ".tmp");
            File.Delete(_path);
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "Could not delete the key: " + ex.Message;
        }
    }
}
