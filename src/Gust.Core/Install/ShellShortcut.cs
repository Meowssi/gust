using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Gust.Core.Install;

/// <summary>
/// Windows shortcut (<c>.lnk</c>) files through the shell's own ShellLink object, so Windows reads them the same way it
/// reads any other shortcut. Used for the Start menu entry the installer adds and uninstall removes.
/// </summary>
public static class ShellShortcut
{
    /// <summary>The Start menu entry's file name (Windows shows the name without <c>.lnk</c>).</summary>
    public const string StartMenuFileName = "Gust.lnk";

    /// <summary>The all-users Start menu entry: <c>Gust.lnk</c> directly in <paramref name="commonProgramsFolder"/>.</summary>
    public static string StartMenuPath(string commonProgramsFolder) => Path.Combine(commonProgramsFolder, StartMenuFileName);

    /// <summary>
    /// Writes (or overwrites) the shortcut at <paramref name="shortcutPath"/>, pointing at <paramref name="target"/> with no
    /// arguments. Throws <see cref="COMException"/>, <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>.
    /// </summary>
    public static void Write(string shortcutPath, string target, string workingFolder, string description)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            Check(link.SetPath(target));
            Check(link.SetWorkingDirectory(workingFolder));
            Check(link.SetDescription(description));
            Check(link.SetIconLocation(target, 0));
            ((IPersistFile)link).Save(shortcutPath, fRemember: true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    /// <summary>The target the shortcut points at, as stored. Throws like <see cref="Write"/> when it cannot be read.</summary>
    public static string ReadTarget(string shortcutPath)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(shortcutPath, 0); // STGM_READ
            var buffer = new StringBuilder(MaxPath);
            Check(link.GetPath(buffer, buffer.Capacity, IntPtr.Zero, SlgpRawPath));
            return buffer.ToString();
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    private const int MaxPath = 32768;
    private const uint SlgpRawPath = 0x4; // the path as stored, environment variables not expanded

    private static void Check(int hresult) => Marshal.ThrowExceptionForHR(hresult);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    // Members in vtable order; only the ones used are called.
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        [PreserveSig] int GetIDList(out IntPtr ppidl);
        [PreserveSig] int SetIDList(IntPtr pidl);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        [PreserveSig] int GetHotkey(out short pwHotkey);
        [PreserveSig] int SetHotkey(short wHotkey);
        [PreserveSig] int GetShowCmd(out int piShowCmd);
        [PreserveSig] int SetShowCmd(int iShowCmd);
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        [PreserveSig] int Resolve(IntPtr hwnd, uint fFlags);
        [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
