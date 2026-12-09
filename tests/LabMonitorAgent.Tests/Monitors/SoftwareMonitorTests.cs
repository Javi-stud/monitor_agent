using LabMonitorAgent.Tests.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace LabMonitorAgent.Tests.Monitors;

public class SoftwareMonitorTests
{
    private sealed class StubSoftwareInventoryReader(SoftwareInventorySnapshot initialSnapshot)
        : ISoftwareInventoryReader
    {
        public SoftwareInventorySnapshot Snapshot { get; set; } = initialSnapshot;
        public SoftwareInventorySnapshot ReadInventory() => Snapshot;
    }

    [Fact]
    public async Task ScanOnceAsync_InitializesBaselineThenDetectsInstallsUpgradesAndUninstalls()
    {
        using TempDirectoryScope temp = new();
        string queueFile = temp.GetPath("queue.json");
        string logFile = temp.GetPath("log.txt");
        string snapshotFile = temp.GetPath("software-snapshot.json");

        InstalledSoftwareRecord gitV1 = new("HKLM64|Git", "HKLM64", "Git", "2.45.0", null, null);
        InstalledSoftwareRecord vlc = new("HKLM64|VLC", "HKLM64", "VLC", "3.0.20", null, null);
        InstalledSoftwareRecord userApp = new("HKU:S-1-5-21-1|Code", "HKU:S-1-5-21-1", "VS Code", "1.90", null, @"LAB\student");

        StubSoftwareInventoryReader reader = new(new SoftwareInventorySnapshot(
            MachineEntries: new(StringComparer.OrdinalIgnoreCase)
            {
                [gitV1.Key] = gitV1,
                [vlc.Key] = vlc
            },
            LoadedUserEntries: new(StringComparer.OrdinalIgnoreCase)
            {
                ["S-1-5-21-1"] = new(StringComparer.OrdinalIgnoreCase)
                {
                    [userApp.Key] = userApp
                }
            }
        ));

        SessionStateTracker tracker = new();
        tracker.SetActiveSession(1, @"LAB\student");

        SoftwareMonitor monitor = CreateMonitor(reader, queueFile, logFile, snapshotFile, tracker);

        // Initial baseline scan produces no events.
        await monitor.ScanOnceAsync();
        AgentEventQueue queue = new(queueFile);
        Assert.Equal(0, queue.Count);

        // Upgrade Git, uninstall VLC, install 7-Zip, and unload user hive (must not report false uninstall).
        InstalledSoftwareRecord gitV2 = gitV1 with { Version = "2.46.0" };
        InstalledSoftwareRecord sevenZip = new("HKLM64|7Zip", "HKLM64", "7-Zip", "24.08", null, null);

        reader.Snapshot = new SoftwareInventorySnapshot(
            MachineEntries: new(StringComparer.OrdinalIgnoreCase)
            {
                [gitV2.Key] = gitV2,
                [sevenZip.Key] = sevenZip
            },
            LoadedUserEntries: new(StringComparer.OrdinalIgnoreCase)
        );

        await monitor.ScanOnceAsync();

        List<AgentEvent> events = new AgentEventQueue(queueFile).GetPendingBatch(20);
        Assert.Equal(3, events.Count);
        Assert.Contains(events, e => e.Type == "SOFTWARE_INSTALLED" && e.SoftwareName == "Git" && e.SoftwareVersion == "2.46.0");
        Assert.Contains(events, e => e.Type == "SOFTWARE_INSTALLED" && e.SoftwareName == "7-Zip");
        Assert.Contains(events, e => e.Type == "SOFTWARE_UNINSTALLED" && e.SoftwareName == "VLC");
        Assert.DoesNotContain(events, e => e.SoftwareName == "VS Code");
    }

    [Fact]
    public async Task ScanOnceAsync_ReloadsSavedBaselineAcrossInstances()
    {
        using TempDirectoryScope temp = new();
        string queueFile = temp.GetPath("queue.json");
        string logFile = temp.GetPath("log.txt");
        string snapshotFile = temp.GetPath("software-snapshot.json");

        InstalledSoftwareRecord existingApp = new("HKLM64|App1", "HKLM64", "App One", "1.0", null, null);
        StubSoftwareInventoryReader reader = new(new SoftwareInventorySnapshot(
            MachineEntries: new(StringComparer.OrdinalIgnoreCase) { [existingApp.Key] = existingApp },
            LoadedUserEntries: new(StringComparer.OrdinalIgnoreCase)
        ));

        SoftwareMonitor firstInstance = CreateMonitor(reader, queueFile, logFile, snapshotFile, new SessionStateTracker());
        await firstInstance.ScanOnceAsync();

        InstalledSoftwareRecord newApp = new("HKLM64|App2", "HKLM64", "App Two", "2.0", null, null);
        reader.Snapshot = new SoftwareInventorySnapshot(
            MachineEntries: new(StringComparer.OrdinalIgnoreCase)
            {
                [existingApp.Key] = existingApp,
                [newApp.Key] = newApp
            },
            LoadedUserEntries: new(StringComparer.OrdinalIgnoreCase)
        );

        SoftwareMonitor secondInstance = CreateMonitor(reader, queueFile, logFile, snapshotFile, new SessionStateTracker());
        await secondInstance.ScanOnceAsync();

        List<AgentEvent> events = new AgentEventQueue(queueFile).GetPendingBatch(10);
        AgentEvent detected = Assert.Single(events);
        Assert.Equal("SOFTWARE_INSTALLED", detected.Type);
        Assert.Equal("App Two", detected.SoftwareName);
    }

    private static SoftwareMonitor CreateMonitor(
        ISoftwareInventoryReader reader,
        string queueFile,
        string logFile,
        string snapshotFile,
        SessionStateTracker tracker
    )
    {
        IConfiguration config = new ConfigurationBuilder().Build();
        return new SoftwareMonitor(
            reader,
            new AgentEventQueue(queueFile),
            tracker,
            new ComputerInfo(new WindowsSessionMonitor()),
            new AgentLogWriter(logFile),
            config,
            NullLogger<SoftwareMonitor>.Instance,
            snapshotFile
        );
    }
}
