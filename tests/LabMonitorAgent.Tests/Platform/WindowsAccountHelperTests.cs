namespace LabMonitorAgent.Tests.Platform;

public class WindowsAccountHelperTests
{
    [Fact]
    public void ResolveActiveUsername_PrefersSessionTrackerOverComputerInfo()
    {
        SessionStateTracker tracker = new();
        tracker.SetActiveSession(1, @"LAB\tracked-student");
        ComputerInfo computerInfo = new(new WindowsSessionMonitor());

        string? resolved = WindowsAccountHelper.ResolveActiveUsername(tracker, computerInfo);

        Assert.Equal(@"LAB\tracked-student", resolved);
    }

    [Fact]
    public void ResolveSidToUsername_ResolvesWellKnownSystemSid_AndReturnsNullForInvalidSid()
    {
        string? systemAccount = WindowsAccountHelper.ResolveSidToUsername("S-1-5-18");

        Assert.NotNull(systemAccount);
        Assert.Contains("SYSTEM", systemAccount, StringComparison.OrdinalIgnoreCase);
        Assert.Null(WindowsAccountHelper.ResolveSidToUsername("invalid-sid"));
    }
}
