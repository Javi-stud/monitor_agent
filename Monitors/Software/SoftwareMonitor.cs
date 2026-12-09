using System.Text.Json;

namespace LabMonitorAgent;

public class SoftwareMonitor : BackgroundService
{
    private sealed class PersistedSoftwareState
    {
        public bool Initialized { get; set; }

        public Dictionary<string, InstalledSoftwareRecord> MachineEntries { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, Dictionary<string, InstalledSoftwareRecord>> UserEntriesBySid { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly ISoftwareInventoryReader inventoryReader;
    private readonly AgentEventQueue eventQueue;
    private readonly SessionStateTracker sessionStateTracker;
    private readonly ComputerInfo computerInfo;
    private readonly AgentLogWriter agentLogWriter;
    private readonly ILogger<SoftwareMonitor> logger;
    private readonly TimeSpan scanInterval;
    private readonly string snapshotFilePath;
    private readonly object scanLock = new();

    private PersistedSoftwareState state;

    public SoftwareMonitor(
        ISoftwareInventoryReader inventoryReader,
        AgentEventQueue eventQueue,
        SessionStateTracker sessionStateTracker,
        ComputerInfo computerInfo,
        AgentLogWriter agentLogWriter,
        IConfiguration configuration,
        ILogger<SoftwareMonitor> logger,
        string? snapshotFilePathOverride = null
    )
    {
        this.inventoryReader = inventoryReader;
        this.eventQueue = eventQueue;
        this.sessionStateTracker = sessionStateTracker;
        this.computerInfo = computerInfo;
        this.agentLogWriter = agentLogWriter;
        this.logger = logger;

        int configuredSeconds = configuration.GetValue<int?>(
            "Monitoring:SoftwareScanIntervalSeconds"
        ) ?? 15;
        scanInterval = TimeSpan.FromSeconds(
            configuredSeconds > 0 ? configuredSeconds : 15
        );

        snapshotFilePath = AgentStorage.ResolveDataFilePath(
            "software-snapshot.json",
            snapshotFilePathOverride
        );

        state = LoadState();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Software Monitor started.");
        await agentLogWriter.LogMessageAsync("SOFTWARE_MONITOR_STARTED");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ScanOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Software inventory scan failed.");
            }

            await Task.Delay(scanInterval, stoppingToken);
        }
    }

    public async Task ScanOnceAsync(CancellationToken cancellationToken = default)
    {
        SoftwareInventorySnapshot current = inventoryReader.ReadInventory();
        string? activeUsername = WindowsAccountHelper.ResolveActiveUsername(
            sessionStateTracker,
            computerInfo
        );
        List<AgentEvent> detectedEvents = [];
        bool stateChanged = false;

        lock (scanLock)
        {
            if (!state.Initialized)
            {
                state.MachineEntries = new Dictionary<string, InstalledSoftwareRecord>(
                    current.MachineEntries,
                    StringComparer.OrdinalIgnoreCase
                );

                state.UserEntriesBySid = new Dictionary<string, Dictionary<string, InstalledSoftwareRecord>>(
                    StringComparer.OrdinalIgnoreCase
                );

                foreach (var (sid, entries) in current.LoadedUserEntries)
                {
                    state.UserEntriesBySid[sid] = new Dictionary<string, InstalledSoftwareRecord>(
                        entries,
                        StringComparer.OrdinalIgnoreCase
                    );
                }

                state.Initialized = true;
                SaveState(state);

                logger.LogInformation(
                    "Initialized software baseline with {machineCount} machine entries and {userCount} user profiles.",
                    state.MachineEntries.Count,
                    state.UserEntriesBySid.Count
                );

                return;
            }

            DateTime detectedAt = DateTime.UtcNow;

            bool machineChanged = DiffScope(
                state.MachineEntries,
                current.MachineEntries,
                activeUsername,
                detectedAt,
                detectedEvents
            );

            if (machineChanged)
            {
                state.MachineEntries = new Dictionary<string, InstalledSoftwareRecord>(
                    current.MachineEntries,
                    StringComparer.OrdinalIgnoreCase
                );
                stateChanged = true;
            }

            // Diff only currently loaded user hives so logoff does not report false uninstalls.
            foreach (var (sid, currentUserEntries) in current.LoadedUserEntries)
            {
                if (!state.UserEntriesBySid.TryGetValue(
                    sid,
                    out Dictionary<string, InstalledSoftwareRecord>? previousUserEntries
                ))
                {
                    state.UserEntriesBySid[sid] = new Dictionary<string, InstalledSoftwareRecord>(
                        currentUserEntries,
                        StringComparer.OrdinalIgnoreCase
                    );
                    stateChanged = true;
                    continue;
                }

                bool userChanged = DiffScope(
                    previousUserEntries,
                    currentUserEntries,
                    activeUsername,
                    detectedAt,
                    detectedEvents
                );

                if (userChanged)
                {
                    state.UserEntriesBySid[sid] = new Dictionary<string, InstalledSoftwareRecord>(
                        currentUserEntries,
                        StringComparer.OrdinalIgnoreCase
                    );
                    stateChanged = true;
                }
            }

            if (stateChanged)
            {
                SaveState(state);
            }
        }

        foreach (AgentEvent agentEvent in detectedEvents)
        {
            cancellationToken.ThrowIfCancellationRequested();

            eventQueue.Enqueue(agentEvent);

            logger.LogInformation(
                "Software event queued: {type} {name} {version}",
                agentEvent.Type,
                agentEvent.SoftwareName,
                agentEvent.SoftwareVersion ?? ""
            );

            await agentLogWriter.LogMessageAsync(
                $"SOFTWARE_EVENT_QUEUED_Type={agentEvent.Type}_Name={agentEvent.SoftwareName}_Version={agentEvent.SoftwareVersion}_User={agentEvent.ComputerUsername}"
            );
        }
    }

    private static bool DiffScope(
        Dictionary<string, InstalledSoftwareRecord> previousEntries,
        Dictionary<string, InstalledSoftwareRecord> currentEntries,
        string? activeUsername,
        DateTime detectedAt,
        List<AgentEvent> outputEvents
    )
    {
        bool changed = false;

        foreach (var (key, currentRecord) in currentEntries)
        {
            if (!previousEntries.TryGetValue(key, out InstalledSoftwareRecord? previousRecord))
            {
                outputEvents.Add(CreateSoftwareEvent(
                    "SOFTWARE_INSTALLED",
                    currentRecord,
                    activeUsername,
                    detectedAt
                ));
                changed = true;
                continue;
            }

            if (!string.Equals(previousRecord.Version, currentRecord.Version, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(previousRecord.Name, currentRecord.Name, StringComparison.OrdinalIgnoreCase))
            {
                outputEvents.Add(CreateSoftwareEvent(
                    "SOFTWARE_INSTALLED",
                    currentRecord,
                    activeUsername,
                    detectedAt
                ));
                changed = true;
            }
        }

        foreach (var (key, previousRecord) in previousEntries)
        {
            if (!currentEntries.ContainsKey(key))
            {
                outputEvents.Add(CreateSoftwareEvent(
                    "SOFTWARE_UNINSTALLED",
                    previousRecord,
                    activeUsername,
                    detectedAt
                ));
                changed = true;
            }
        }

        return changed;
    }

    private static AgentEvent CreateSoftwareEvent(
        string eventType,
        InstalledSoftwareRecord record,
        string? activeUsername,
        DateTime detectedAt
    )
    {
        return new AgentEvent
        {
            Type = eventType,
            OccurredAt = detectedAt,
            ComputerUsername = activeUsername ?? record.OwnerUsername,
            SoftwareName = record.Name,
            SoftwareVersion = record.Version,
            SoftwareInstallDate = record.InstallDate
        };
    }

    private PersistedSoftwareState LoadState()
    {
        if (!File.Exists(snapshotFilePath))
            return new PersistedSoftwareState();

        try
        {
            string json = File.ReadAllText(snapshotFilePath);
            PersistedSoftwareState? loaded =
                JsonSerializer.Deserialize<PersistedSoftwareState>(
                    json,
                    AgentJson.Options
                );

            if (loaded != null)
            {
                loaded.MachineEntries = new Dictionary<string, InstalledSoftwareRecord>(
                    loaded.MachineEntries,
                    StringComparer.OrdinalIgnoreCase
                );

                Dictionary<string, Dictionary<string, InstalledSoftwareRecord>> normalizedUsers =
                    new(StringComparer.OrdinalIgnoreCase);

                foreach (var (sid, entries) in loaded.UserEntriesBySid)
                {
                    normalizedUsers[sid] = new Dictionary<string, InstalledSoftwareRecord>(
                        entries,
                        StringComparer.OrdinalIgnoreCase
                    );
                }

                loaded.UserEntriesBySid = normalizedUsers;
                return loaded;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Could not load saved software baseline. Starting fresh."
            );
        }

        return new PersistedSoftwareState();
    }

    private void SaveState(PersistedSoftwareState snapshot)
    {
        string json = JsonSerializer.Serialize(snapshot, AgentJson.Options);
        AgentStorage.WriteTextAtomically(snapshotFilePath, json);
    }
}
