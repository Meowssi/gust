using System.Security.AccessControl;
using System.Security.Principal;

namespace Gust.Install;

/// <summary>
/// A machine-wide lock for installing and updating: one at a time. Held by <c>--install</c>, <c>--uninstall</c>, the update
/// supervisor and the finisher; the mutex is released by the thread that took it, and by Windows if the process dies. A newer
/// Gust meets this name held by an older one, so it never changes.
/// </summary>
internal sealed class UpdateLock : IDisposable
{
    public const string Update = @"Global\GustUpdate";

    /// <summary>Held only by <c>--apply-update</c>, until its supervisor has taken over.</summary>
    public const string Apply = @"Global\GustUpdateApply";

    private readonly Mutex _mutex;

    private UpdateLock(Mutex mutex) => _mutex = mutex;

    /// <summary>The lock, or null when someone else holds it (or made it so that it cannot be opened: treated as held).</summary>
    public static UpdateLock? TryTake(string name = Update)
    {
        Mutex mutex;
        try
        {
            // Administrators and SYSTEM both: the finisher runs as SYSTEM, the rest as an elevated administrator.
            var security = new MutexSecurity();
            foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
                security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(sid, null), MutexRights.FullControl, AccessControlType.Allow));
            mutex = MutexAcl.Create(initiallyOwned: false, name, out _, security);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            return null;
        }
        try
        {
            if (mutex.WaitOne(TimeSpan.Zero)) return new UpdateLock(mutex);
        }
        catch (AbandonedMutexException)
        {
            return new UpdateLock(mutex); // its holder died; this process now owns it
        }
        mutex.Dispose();
        return null;
    }

    public static bool IsHeld(string name = Update)
    {
        using var mine = TryTake(name);
        return mine is null;
    }

    public void Dispose()
    {
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
