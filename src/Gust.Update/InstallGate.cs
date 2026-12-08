namespace Gust.Update;

/// <summary>Who may install while the machine-wide update lock is held: only the child of the supervisor that holds it.</summary>
public static class InstallGate
{
    public static bool MayProceed(bool updateLockFree, int? supervisorPid, int? parentPid) =>
        updateLockFree || (supervisorPid is not null && supervisorPid == parentPid);
}
