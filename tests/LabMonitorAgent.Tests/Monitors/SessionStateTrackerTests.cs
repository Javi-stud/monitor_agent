namespace LabMonitorAgent.Tests.Monitors;

public class SessionStateTrackerTests
{
    [Fact]
    public void SessionLifecycle_TracksAndClearsOnlyMatchingSessionId()
    {
        SessionStateTracker tracker = new();

        Assert.False(tracker.TryGetActiveSession(out _, out _));

        tracker.SetActiveSession(2, @"LAB\student1");

        Assert.True(tracker.TryGetActiveSession(out int sessionId, out string? username));
        Assert.Equal(2, sessionId);
        Assert.Equal(@"LAB\student1", username);

        tracker.ClearActiveSession(99);
        Assert.True(tracker.TryGetActiveSession(out _, out _));

        tracker.ClearActiveSession(2);
        Assert.False(tracker.TryGetActiveSession(out _, out _));
    }
}
