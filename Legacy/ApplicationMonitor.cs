using System.Diagnostics;

namespace LabMonitorAgent;

public class ApplicationMonitor : BackgroundService
{

    protected override async Task ExecuteAsync(
    CancellationToken stoppingToken
)
{
    logger.LogInformation("Application Monitor started.");
    await agentLogWriter.LogMessageAsync(
    "APPLICATION_MONITOR_STARTED"
);

    while (!stoppingToken.IsCancellationRequested)
    {
        try
        {
            Scan();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Application scan failed.");
        }

        await Task.Delay(
            TimeSpan.FromSeconds(3),
            stoppingToken
        );
    }
}

    private readonly WindowsSessionMonitor sessionMonitor;
private readonly IWindowsProcessEnumerator processEnumerator;
private readonly AgentEventQueue eventQueue;
private readonly ILogger<ApplicationMonitor> logger;
private readonly SessionStateTracker sessionStateTracker;
private readonly AgentLogWriter agentLogWriter;

private readonly Dictionary<string, HashSet<int>> trackedApplications =
    new(StringComparer.OrdinalIgnoreCase);

private bool hasBaseline = false;
private bool hasLoggedNoActiveSession = false;
private bool hasLoggedSessionMismatch = false;
private bool loggedTrackerSession = false;
private bool loggedConsoleSession = false;
private bool loggedWindowsSession = false;
private bool loggedProcessScan = false;
private bool loggedBaseline = false;

private int currentSessionId = -1;
private string? currentUsername;

    public ApplicationMonitor(
    WindowsSessionMonitor sessionMonitor,
    IWindowsProcessEnumerator processEnumerator,
    AgentEventQueue eventQueue,
    ILogger<ApplicationMonitor> logger,
SessionStateTracker sessionStateTracker,
AgentLogWriter agentLogWriter
)
{
    this.sessionMonitor = sessionMonitor;
    this.processEnumerator = processEnumerator;
    this.eventQueue = eventQueue;
    this.logger = logger;
    this.sessionStateTracker = sessionStateTracker;
    this.agentLogWriter = agentLogWriter;
}

    public void Scan()
    {
       // Wait until SessionChangeProcessor confirms a student login.
if (!sessionStateTracker.TryGetActiveSession(
    out int sessionId,
    out string? trackedUsername
))
{
    if (!hasLoggedNoActiveSession)
    {
        agentLogWriter.LogMessageAsync(
            "APPLICATION_MONITOR_NO_ACTIVE_SESSION"
        ).GetAwaiter().GetResult();

        hasLoggedNoActiveSession = true;
    }

    // Clear local tracking without generating stop events.
    // The logout event handles closing the backend session.
    trackedApplications.Clear();
    hasBaseline = false;
    currentSessionId = -1;
    currentUsername = null;

    return;
}

hasLoggedNoActiveSession = false;

if (!loggedTrackerSession)
{
    agentLogWriter.LogMessageAsync(
        $"DIAG_TRACKER_SESSION_OK_ID={sessionId}_Username={trackedUsername}"
    ).GetAwaiter().GetResult();

    loggedTrackerSession = true;
}

// Confirm that the tracked session is the active physical-console session.
int? activeSessionId = sessionMonitor.GetActiveSessionId();

if (activeSessionId == null || activeSessionId.Value != sessionId)
{
    if (!hasLoggedSessionMismatch)
    {
        agentLogWriter.LogMessageAsync(
            $"APPLICATION_MONITOR_SESSION_MISMATCH_Tracked={sessionId}_Active={activeSessionId}"
        ).GetAwaiter().GetResult();

        hasLoggedSessionMismatch = true;
    }

    trackedApplications.Clear();
    hasBaseline = false;
    currentSessionId = -1;
    currentUsername = null;

    return;
}

hasLoggedSessionMismatch = false;

if (!loggedConsoleSession)
{
    agentLogWriter.LogMessageAsync(
        $"DIAG_CONSOLE_SESSION_OK_ID={activeSessionId}"
    ).GetAwaiter().GetResult();

    loggedConsoleSession = true;
}

List<WindowsSessionInfo> sessions = sessionMonitor.GetSessions();

WindowsSessionInfo? activeSession = sessions.FirstOrDefault(
    session =>
        session.SessionId == sessionId &&
        session.State == "Active"
);

if (!loggedWindowsSession)
{
    agentLogWriter.LogMessageAsync(
        $"DIAG_WINDOWS_SESSION_FOUND={activeSession != null}_Username={activeSession?.Username}_State={activeSession?.State}_ExpectedUsername={trackedUsername}"
    ).GetAwaiter().GetResult();

    loggedWindowsSession = true;
}

if (activeSession == null ||
    !string.Equals(
        activeSession.Username,
        trackedUsername,
        StringComparison.OrdinalIgnoreCase
    ))
{
    trackedApplications.Clear();
    hasBaseline = false;
    currentSessionId = -1;
    currentUsername = null;

    return;
}

string username = trackedUsername!;

        // Reset tracking when a different student session becomes active.
        if (currentSessionId != sessionId ||
    currentUsername != username)
{
    trackedApplications.Clear();
    hasBaseline = false;

    currentSessionId = sessionId;
    currentUsername = username;
}

        Dictionary<string, HashSet<int>> currentApplications =
    new(StringComparer.OrdinalIgnoreCase);

List<WindowsProcessInfo> processes;

try
{
    processes = processEnumerator.GetProcesses();
}
catch (Exception ex)
{
    logger.LogError(ex, "Unable to enumerate Windows processes.");
    return;
}
if (!loggedProcessScan)
{
    int matchingSessionCount = processes.Count(
        p => p.SessionId == sessionId
    );

int totalProcessCount = processes.Count;

string sessionCounts = string.Join(
    ",",
    processes
        .GroupBy(p => p.SessionId)
        .Select(g => $"Session{g.Key}={g.Count()}")
);

bool notepadAnywhere = processes.Any(p =>
    string.Equals(
        p.ProcessName,
        "Notepad",
        StringComparison.OrdinalIgnoreCase
    )
);

    bool notepadFound = processes.Any(p =>
        p.SessionId == sessionId &&
        string.Equals(
            p.ProcessName,
            "Notepad",
            StringComparison.OrdinalIgnoreCase
        )
    );

    agentLogWriter.LogMessageAsync(
        $"DIAG_PROCESS_SCAN_Total={totalProcessCount}_Sessions={sessionCounts}_Session={sessionId}_Count={matchingSessionCount}_NotepadFound={notepadFound}_NotepadAnywhere={notepadAnywhere}"
    ).GetAwaiter().GetResult();

    loggedProcessScan = true;
}

foreach (WindowsProcessInfo process in processes)
{
    if (process.SessionId != sessionId)
        continue;

    string appName = process.ProcessName;

    if (IsExcludedProcess(appName))
        continue;

    if (!currentApplications.ContainsKey(appName))
    {
        currentApplications[appName] = new HashSet<int>();
    }

    currentApplications[appName].Add(process.ProcessId);
}

// First successful scan: establish the baseline.
if (!hasBaseline)
{
    foreach (var app in currentApplications)
    {
        trackedApplications[app.Key] = app.Value;
    }

    hasBaseline = true;
    if (!loggedBaseline)
{
    agentLogWriter.LogMessageAsync(
        $"DIAG_BASELINE_USER={username}_AppCount={currentApplications.Count}_NotepadPresent={currentApplications.ContainsKey("Notepad")}"
    ).GetAwaiter().GetResult();

    loggedBaseline = true;
    loggedProcessScan = false;
}

    logger.LogInformation(
        "Initial application baseline established for {username}.",
        username
    );

    return;
}
        // Detect newly running applications.
        foreach (var app in currentApplications)
        {
            if (!trackedApplications.ContainsKey(app.Key))
            {
                eventQueue.Enqueue(new AgentEvent
                {
                    Type = "APP_STARTED",
                    OccurredAt = DateTime.UtcNow,
                    ComputerUsername = username,
                    AppName = app.Key
                });

                logger.LogInformation(
                    "Application started: {appName}",
                    app.Key
                );
            }
        }

        // Detect applications that have completely stopped.
        foreach (var app in trackedApplications)
        {
            if (!currentApplications.ContainsKey(app.Key))
            {
                eventQueue.Enqueue(new AgentEvent
                {
                    Type = "APP_STOPPED",
                    OccurredAt = DateTime.UtcNow,
                    ComputerUsername = username,
                    AppName = app.Key
                });

                logger.LogInformation(
                    "Application stopped: {appName}",
                    app.Key
                );
            }
        }

        trackedApplications.Clear();

        foreach (var app in currentApplications)
        {
            trackedApplications[app.Key] = app.Value;
        }
    }

    
private static bool IsExcludedProcess(string processName)
{
    string[] excluded =
    [
        // Core Windows processes
        "System",
        "Idle",
        "Registry",
        "smss",
        "csrss",
        "wininit",
        "services",
        "lsass",
        "winlogon",
        "svchost",
        "taskhostw",
        "dwm",
        "fontdrvhost",
        "conhost",
        "RuntimeBroker",
        "WidgetService",

        // Windows background components
        "ShellExperienceHost",
        "backgroundTaskHost",
        "MicrosoftStartFeedProvider",
        "SecurityHealthSystray",
        "smartscreen",
        "mobsync",
        "DataExchangeHost",
        "SoftLandingTask",

        // Windows application helpers
        "dllhost",
        "ApplicationFrameHost",
        "StoreDesktopExtension",

        // Audio and hardware utilities
        "RtkAudUService64",
        "RtkUWP",

        // OneDrive and synchronization helpers
        "OneDrive",
        "OneDriveLauncher",
        "OneDriveStandaloneUpdater",
        "FileCoAuth",
        "identity_helper",

        // Browser background components
        "msedgewebview2",

        // Automatic updaters
        "updater",

        // SolidWorks background components
        "sldBgDwld",
        "sldworks_fs"
    ];

    return excluded.Contains(
        processName,
        StringComparer.OrdinalIgnoreCase
    );
}

}