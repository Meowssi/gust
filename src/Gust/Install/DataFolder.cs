using System.Security.AccessControl;
using System.Security.Principal;

namespace Gust.Install;

/// <summary>
/// The service's data folder, <c>C:\ProgramData\Gust</c> (settings, install state, logs). Its access list
/// (Global Constraints): SYSTEM and Administrators full control, Users read and execute, every entry
/// inherited by subfolders and files (<c>(OI)(CI)</c>), inheritance from <c>C:\ProgramData</c> off; files
/// and folders inside carry only inherited entries.
/// <para>
/// Any user can create folders in <c>C:\ProgramData</c>, so the folder may have been made by someone else
/// before Gust was installed, with a link planted in it that a SYSTEM write would follow. So the folder and
/// <c>logs</c> are trusted only when each is a real directory (not a reparse point) owned by SYSTEM or
/// Administrators; otherwise <see cref="EnsureSecured"/> throws and repairs nothing, and the service then
/// writes nothing there. Inside a trusted folder, a symbolic link or junction is removed (the link only,
/// never followed) and every other item is reset to inherited entries and owned by Administrators.
/// </para>
/// </summary>
public static class DataFolder
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Gust");

    public static string LogsPath { get; } = Path.Combine(Root, "logs");

    public static string SettingsPath { get; } = Path.Combine(Root, "settings.json");

    public static string InstallStatePath { get; } = Path.Combine(Root, "install-state.json");

    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    /// <summary>
    /// Creates the folder and <c>logs</c> if missing, sets the folder's access list, and resets every
    /// existing file and subfolder inside to inherited entries only. Needs SYSTEM or an elevated
    /// administrator. Throws when the folder or <c>logs</c> is not trusted (see the class remarks), or when
    /// any of it fails (after trying every item inside).
    /// </summary>
    public static void EnsureSecured()
    {
        // A missing folder is created WITH its access list, in one step: C:\ProgramData lets Users create folders,
        // so a folder created first and protected after would leave a moment in which a user could create (and
        // own) Root\logs. One made by someone else in between still fails the owner check below.
        RefuseLinkOrFile(Root);
        if (!Directory.Exists(Root))
        {
            var initial = new DirectorySecurity();
            ApplyRootRules(initial);
            new DirectoryInfo(Root).Create(initial);
        }
        EnsureTrustedDirectory(Root);

        var root = new DirectoryInfo(Root);
        var security = root.GetAccessControl(AccessControlSections.Access);
        foreach (var sid in ExplicitSids(security)) security.PurgeAccessRules(sid);
        ApplyRootRules(security);
        root.SetAccessControl(security);

        // Created (if missing) only now, under Root's protected access list, so only SYSTEM and Administrators can
        // create it; it then carries only inherited entries, as every item inside must.
        EnsureTrustedDirectory(LogsPath);

        var failures = new List<string>();
        ResetChildren(root, failures);
        if (failures.Count > 0)
            throw new IOException($"Could not reset {failures.Count} item(s) in {Root} to inherited access: {failures[0]}");
    }

    /// <summary>Root's access list: protected (nothing from C:\ProgramData), SYSTEM and Administrators full control, Users read and execute, all <c>(OI)(CI)</c>.</summary>
    private static void ApplyRootRules(DirectorySecurity security)
    {
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags both = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(LocalSystem, FileSystemRights.FullControl, both, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, both, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, both, PropagationFlags.None, AccessControlType.Allow));
    }

    /// <summary>
    /// Creates the directory if missing, then checks what is there (after the create, so one made in between is
    /// checked too): it must not be a reparse point and must be owned by SYSTEM or Administrators. Throws otherwise.
    /// </summary>
    private static void EnsureTrustedDirectory(string path)
    {
        RefuseLinkOrFile(path); // an existing link: refuse before anything is created through it
        Directory.CreateDirectory(path);
        RefuseLinkOrFile(path);
        var owner = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
        if (owner is SecurityIdentifier sid && (sid == LocalSystem || sid == Administrators)) return;
        throw new DataFolderUntrustedException($"{path} is owned by {Name(owner)}, not SYSTEM or Administrators; it may have been made by someone else, so Gust will not use it");
    }

    private static void RefuseLinkOrFile(string path)
    {
        var info = new DirectoryInfo(path);
        if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new DataFolderUntrustedException($"{path} is a link (reparse point), not a real folder; Gust will not use it");
        if (!info.Exists && File.Exists(path))
            throw new DataFolderUntrustedException($"{path} is a file, not a folder");
    }

    private static string Name(IdentityReference? id)
    {
        if (id is null) return "nobody";
        try { return id.Translate(typeof(NTAccount)).Value; }
        catch (Exception) { return id.Value; }
    }

    /// <summary>
    /// Every item below <paramref name="dir"/>: a symbolic link or junction is removed (never followed: setting its
    /// access would change its target's); every other item, other reparse points included (compressed, deduplicated,
    /// cloud files), is reset to inherited entries only and owned by Administrators.
    /// </summary>
    private static void ResetChildren(DirectoryInfo dir, List<string> failures)
    {
        FileSystemInfo[] children;
        try { children = dir.GetFileSystemInfos(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failures.Add($"{dir.FullName}: {ex.Message}");
            return;
        }

        foreach (var child in children)
        {
            try
            {
                // LinkTarget is non-null only for IO_REPARSE_TAG_SYMLINK and IO_REPARSE_TAG_MOUNT_POINT.
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint) && child.LinkTarget is not null)
                {
                    child.Delete(); // not recursive: removes the link itself
                    continue;
                }
                if (child is DirectoryInfo d)
                {
                    var s = d.GetAccessControl(AccessControlSections.Access);
                    ResetToInherited(s);
                    d.SetAccessControl(s);
                    ResetChildren(d, failures);
                }
                else if (child is FileInfo f)
                {
                    var s = f.GetAccessControl(AccessControlSections.Access);
                    ResetToInherited(s);
                    f.SetAccessControl(s);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or PrivilegeNotHeldException)
            {
                failures.Add($"{child.FullName}: {ex.Message}");
            }
        }
    }

    /// <summary>No explicit entries, inheritance on (Windows then fills in the parent's inheritable entries), owner Administrators.</summary>
    private static void ResetToInherited(FileSystemSecurity s)
    {
        foreach (var sid in ExplicitSids(s)) s.PurgeAccessRules(sid);
        s.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
        s.SetOwner(Administrators);
    }

    private static List<SecurityIdentifier> ExplicitSids(FileSystemSecurity s) =>
        s.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Select(r => (SecurityIdentifier)r.IdentityReference)
            .Distinct()
            .ToList();
}

/// <summary>
/// The data folder or its <c>logs</c> is not trusted (owned by someone other than SYSTEM or Administrators, a
/// link, or a file): <see cref="DataFolder.EnsureSecured"/> repaired nothing, and nothing may be written there.
/// </summary>
public sealed class DataFolderUntrustedException(string message) : IOException(message);
