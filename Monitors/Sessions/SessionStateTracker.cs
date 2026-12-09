namespace LabMonitorAgent;

public class SessionStateTracker
{
    private readonly object lockObject = new();

    private int? activeSessionId;
    private string? activeUsername;

    public void SetActiveSession(int sessionId, string username)
    {
        lock (lockObject)
        {
            activeSessionId = sessionId;
            activeUsername = username;
        }
    }

    public void ClearActiveSession(int sessionId)
    {
        lock (lockObject)
        {
            if (activeSessionId == sessionId)
            {
                activeSessionId = null;
                activeUsername = null;
            }
        }
    }

    public bool TryGetActiveSession(
        out int sessionId,
        out string? username
    )
    {
        lock (lockObject)
        {
            sessionId = activeSessionId ?? -1;
            username = activeUsername;

            return activeSessionId.HasValue &&
                   !string.IsNullOrWhiteSpace(activeUsername);
        }
    }
}