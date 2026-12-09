using System.Globalization;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace LabMonitorAgent;

public sealed record InstalledSoftwareRecord(
    string Key,
    string Scope,
    string Name,
    string? Version,
    DateTime? InstallDate,
    string? OwnerUsername
);

public sealed record SoftwareInventorySnapshot(
    Dictionary<string, InstalledSoftwareRecord> MachineEntries,
    Dictionary<string, Dictionary<string, InstalledSoftwareRecord>> LoadedUserEntries
);

public interface ISoftwareInventoryReader
{
    SoftwareInventorySnapshot ReadInventory();
}

public sealed class WindowsRegistrySoftwareReader : ISoftwareInventoryReader
{
    private const string UninstallSubKeyPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly HashSet<string> IgnoredReleaseTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Update",
            "Hotfix",
            "Security Update"
        };

    private static readonly HashSet<string> SystemUserSubKeys =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".DEFAULT",
            "S-1-5-18",
            "S-1-5-19",
            "S-1-5-20"
        };

    public SoftwareInventorySnapshot ReadInventory()
    {
        Dictionary<string, InstalledSoftwareRecord> machineEntries =
            new(StringComparer.OrdinalIgnoreCase);

        ReadHiveUninstallKeys(
            RegistryHive.LocalMachine,
            RegistryView.Registry64,
            "HKLM64",
            ownerUsername: null,
            machineEntries
        );

        ReadHiveUninstallKeys(
            RegistryHive.LocalMachine,
            RegistryView.Registry32,
            "HKLM32",
            ownerUsername: null,
            machineEntries
        );

        Dictionary<string, Dictionary<string, InstalledSoftwareRecord>> userEntries =
            new(StringComparer.OrdinalIgnoreCase);

        ReadLoadedUserProfiles(userEntries);

        return new SoftwareInventorySnapshot(machineEntries, userEntries);
    }

    private static void ReadHiveUninstallKeys(
        RegistryHive hive,
        RegistryView view,
        string scope,
        string? ownerUsername,
        Dictionary<string, InstalledSoftwareRecord> target
    )
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
            using RegistryKey? uninstallKey = baseKey.OpenSubKey(UninstallSubKeyPath);

            if (uninstallKey == null)
                return;

            ReadUninstallEntries(uninstallKey, scope, ownerUsername, target);
        }
        catch
        {
            // Ignore inaccessible registry views.
        }
    }

    private static void ReadLoadedUserProfiles(
        Dictionary<string, Dictionary<string, InstalledSoftwareRecord>> userEntries
    )
    {
        try
        {
            using RegistryKey usersKey = RegistryKey.OpenBaseKey(
                RegistryHive.Users,
                RegistryView.Registry64
            );

            foreach (string sid in usersKey.GetSubKeyNames())
            {
                if (SystemUserSubKeys.Contains(sid) ||
                    sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    using RegistryKey? uninstallKey = usersKey.OpenSubKey(
                        $@"{sid}\{UninstallSubKeyPath}"
                    );

                    if (uninstallKey == null)
                        continue;

                    string? ownerUsername = ResolveSidToUsername(sid);

                    Dictionary<string, InstalledSoftwareRecord> sidEntries =
                        new(StringComparer.OrdinalIgnoreCase);

                    ReadUninstallEntries(
                        uninstallKey,
                        $"HKU:{sid}",
                        ownerUsername,
                        sidEntries
                    );

                    userEntries[sid] = sidEntries;
                }
                catch
                {
                    // Skip unloaded or inaccessible user hives.
                }
            }
        }
        catch
        {
            // Ignore if HKEY_USERS cannot be enumerated.
        }
    }

    private static void ReadUninstallEntries(
        RegistryKey uninstallKey,
        string scope,
        string? ownerUsername,
        Dictionary<string, InstalledSoftwareRecord> target
    )
    {
        foreach (string subKeyName in uninstallKey.GetSubKeyNames())
        {
            try
            {
                using RegistryKey? appKey = uninstallKey.OpenSubKey(subKeyName);

                if (appKey == null)
                    continue;

                string? displayName = appKey.GetValue("DisplayName") as string;

                if (string.IsNullOrWhiteSpace(displayName))
                    continue;

                if (IsSystemOrPatchComponent(appKey))
                    continue;

                string? displayVersion = (appKey.GetValue("DisplayVersion") as string)?.Trim();
                if (string.IsNullOrWhiteSpace(displayVersion))
                    displayVersion = null;

                DateTime? installDate = ParseInstallDate(
                    appKey.GetValue("InstallDate") as string
                );

                string key = $"{scope}|{subKeyName}";

                target[key] = new InstalledSoftwareRecord(
                    Key: key,
                    Scope: scope,
                    Name: displayName.Trim(),
                    Version: displayVersion,
                    InstallDate: installDate,
                    OwnerUsername: ownerUsername
                );
            }
            catch
            {
                // Skip individual unreadable subkeys.
            }
        }
    }

    private static bool IsSystemOrPatchComponent(RegistryKey appKey)
    {
        object? systemComponent = appKey.GetValue("SystemComponent");
        if (systemComponent is int intValue && intValue == 1)
            return true;

        if (!string.IsNullOrWhiteSpace(appKey.GetValue("ParentKeyName") as string))
            return true;

        if (!string.IsNullOrWhiteSpace(appKey.GetValue("ParentDisplayName") as string))
            return true;

        string? releaseType = appKey.GetValue("ReleaseType") as string;
        if (!string.IsNullOrWhiteSpace(releaseType) &&
            IgnoredReleaseTypes.Contains(releaseType.Trim()))
        {
            return true;
        }

        return false;
    }

    internal static DateTime? ParseInstallDate(string? rawInstallDate)
    {
        if (string.IsNullOrWhiteSpace(rawInstallDate))
            return null;

        if (DateTime.TryParseExact(
            rawInstallDate.Trim(),
            "yyyyMMdd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateTime parsed
        ))
        {
            return DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
        }

        return null;
    }

    private static string? ResolveSidToUsername(string sid)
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
}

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
        string? testSnapshotFilePath = null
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

        if (!string.IsNullOrWhiteSpace(testSnapshotFilePath))
        {
            snapshotFilePath = testSnapshotFilePath;
        }
        else
        {
            string directory = Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.CommonApplicationData
                ),
                "MonitorWatch",
                "Agent"
            );

            Directory.CreateDirectory(directory);
            snapshotFilePath = Path.Combine(directory, "software-snapshot.json");
        }

        string? parentDirectory = Path.GetDirectoryName(snapshotFilePath);
        if (!string.IsNullOrWhiteSpace(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }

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
        string? activeUsername = GetCurrentUsername();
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

            stateChanged |= DiffScope(
                state.MachineEntries,
                current.MachineEntries,
                activeUsername,
                detectedAt,
                detectedEvents
            );

            if (stateChanged)
            {
                state.MachineEntries = new Dictionary<string, InstalledSoftwareRecord>(
                    current.MachineEntries,
                    StringComparer.OrdinalIgnoreCase
                );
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
            if (!previousEntries.ContainsKey(key))
            {
                outputEvents.Add(new AgentEvent
                {
                    Type = "SOFTWARE_INSTALLED",
                    OccurredAt = detectedAt,
                    ComputerUsername = currentRecord.OwnerUsername ?? activeUsername,
                    SoftwareName = currentRecord.Name,
                    SoftwareVersion = currentRecord.Version,
                    SoftwareInstallDate = currentRecord.InstallDate
                });
                changed = true;
            }
        }

        foreach (var (key, previousRecord) in previousEntries)
        {
            if (!currentEntries.ContainsKey(key))
            {
                outputEvents.Add(new AgentEvent
                {
                    Type = "SOFTWARE_UNINSTALLED",
                    OccurredAt = detectedAt,
                    ComputerUsername = previousRecord.OwnerUsername ?? activeUsername,
                    SoftwareName = previousRecord.Name,
                    SoftwareVersion = previousRecord.Version,
                    SoftwareInstallDate = previousRecord.InstallDate
                });
                changed = true;
            }
        }

        return changed;
    }

    private string? GetCurrentUsername()
    {
        if (sessionStateTracker.TryGetActiveSession(out _, out string? trackedUsername) &&
            !string.IsNullOrWhiteSpace(trackedUsername))
        {
            return trackedUsername;
        }

        return computerInfo.GetActiveUsername();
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
        string temporaryFile = snapshotFilePath + ".tmp";

        try
        {
            File.WriteAllText(temporaryFile, json);
            File.Move(temporaryFile, snapshotFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryFile))
            {
                File.Delete(temporaryFile);
            }
        }
    }
}
