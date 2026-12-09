using System.Security.Principal;

namespace LabMonitorAgent;

public static class WindowsAccountHelper
{
    public static string? ResolveSidToUsername(string sid)
    {
        try
        {
            SecurityIdentifier securityIdentifier = new(sid);
            return securityIdentifier.Translate(typeof(NTAccount)).Value;
        }
        catch
        {
            return null;
        }
    }

    public static string? ResolveActiveUsername(
        SessionStateTracker sessionStateTracker,
        ComputerInfo computerInfo
    )
    {
        if (sessionStateTracker.TryGetActiveSession(out _, out string? trackedUsername) &&
            !string.IsNullOrWhiteSpace(trackedUsername))
        {
            return trackedUsername;
        }

        return computerInfo.GetActiveUsername();
    }
}
