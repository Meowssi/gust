using System.Security;
using Gust.Install;
using Microsoft.Win32;

namespace Gust.Tray;

/// <summary>
/// The window's "Start with Windows" checkbox: the per-user <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>
/// value <c>Gust</c> (spec §7), the same value the installer writes at first install. Once the first install
/// has finished, this setting owns the value: an update leaves it as it is.
/// </summary>
internal static class StartupEntry
{
    // The installer's key and value name (Installer.RunKeyPath / RunValueName).
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Gust";

    /// <summary>True when the value exists and names a program.</summary>
    public static bool IsOn()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string s && s.Length > 0;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Writes the value (the installed <c>Gust.exe</c>, quoted; this exe when Gust is not installed there) or
    /// removes it. Null on success, otherwise the reason.
    /// </summary>
    public static string? Set(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (on) key.SetValue(ValueName, $"\"{ExePath()}\"", RegistryValueKind.String);
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
            return null;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return ex.Message;
        }
    }

    private static string ExePath() =>
        File.Exists(Installer.InstalledExe) ? Installer.InstalledExe : Environment.ProcessPath ?? Installer.InstalledExe;
}
