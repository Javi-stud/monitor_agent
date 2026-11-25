
using System.ComponentModel;
using System.ServiceProcess;
using System.Threading.Channels;

namespace LabMonitorAgent;

public class SessionChangeProcessor : BackgroundService
{
    private readonly WindowsSessionMonitor sessionMonitor;
    private readonly AgentEventQueue eventQueue;
    private readonly ILogger<SessionChangeProcessor> logger;
    private readonly SessionStateTracker sessionStateTracker;
    private readonly AgentLogWriter agentLogWriter;

    private readonly Channel<SessionChangeDescription> changes =
        Channel.CreateUnbounded<SessionChangeDescription>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            }
        );

    private readonly Dictionary<int, string> sessionUsers = new();

    public SessionChangeProcessor(
    WindowsSessionMonitor sessionMonitor,
    AgentEventQueue eventQueue,
    ILogger<SessionChangeProcessor> logger,
    SessionStateTracker sessionStateTracker,
AgentLogWriter agentLogWriter
)
    {
        this.sessionMonitor = sessionMonitor;
        this.eventQueue = eventQueue;
        this.logger = logger;
        this.sessionStateTracker = sessionStateTracker;
        this.agentLogWriter = agentLogWriter;

        try
        {
            List<WindowsSessionInfo> existingSessions =
                sessionMonitor.GetSessions();

            foreach (WindowsSessionInfo session in existingSessions)
            {
                if (string.IsNullOrWhiteSpace(session.Username))
                    continue;

                sessionUsers[session.SessionId] = session.Username;
            }

            logger.LogInformation(
                "Loaded {count} existing Windows sessions.",
                sessionUsers.Count
            );
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Could not load existing Windows sessions during startup."
            );
        }
    }

    public bool QueueChange(SessionChangeDescription change)
{
    bool queued = changes.Writer.TryWrite(change);

    agentLogWriter.LogMessageAsync(
        $"SESSION_CHANGE_RECEIVED_Reason={change.Reason}_Session={change.SessionId}_Queued={queued}"
    ).GetAwaiter().GetResult();

    return queued;
}

    protected override async Task ExecuteAsync(
    CancellationToken stoppingToken
)
{
    // Detect a student who was already logged in when the agent started.
    await InitializeActiveSessionAsync();

    await foreach (
            SessionChangeDescription change in
            changes.Reader.ReadAllAsync()
        )
        {
            try
            {
                await ProcessChangeAsync(change, CancellationToken.None);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    "Failed to process Windows session change."
                );
            }
        }
    }
private async Task InitializeActiveSessionAsync()
{
    try
    {
        int? sessionId = sessionMonitor.GetActiveSessionId();
        await agentLogWriter.LogMessageAsync(
    $"SESSION_INIT_ACTIVE_ID={sessionId}"
);

        if (sessionId == null)
        {
            logger.LogInformation(
                "No active console session found during startup."
            );

            return;
        }

        WindowsSessionInfo? activeSession =
            sessionMonitor.GetSessions().FirstOrDefault(
                session =>
                    session.SessionId == sessionId.Value &&
                    session.State == "Active"
            );
            await agentLogWriter.LogMessageAsync(
    $"SESSION_INIT_RESULT_Found={activeSession != null}_Username={activeSession?.Username}_State={activeSession?.State}"
);

        if (activeSession == null ||
            string.IsNullOrWhiteSpace(activeSession.Username))
        {
            logger.LogInformation(
                "No active student session could be identified."
            );

            return;
        }

        string username = activeSession.Username;

        eventQueue.Enqueue(new AgentEvent
        {
            Type = "STUDENT_LOGIN",
            OccurredAt = DateTime.UtcNow,
            ComputerUsername = username
        });

        sessionUsers[sessionId.Value] = username;

        sessionStateTracker.SetActiveSession(
            sessionId.Value,
            username
        );

        logger.LogInformation(
            "Initialized existing session for {username}.",
            username
        );
    }
    catch (Exception ex)
    {
        logger.LogError(
            ex,
            "Failed to initialize the active session during startup."
        );
    }
}
    private async Task ProcessChangeAsync(
        SessionChangeDescription change,
        CancellationToken cancellationToken
    )
    {
        int sessionId = change.SessionId;

        if (change.Reason == SessionChangeReason.SessionLogon)
        {
            string? username = await GetSessionUsernameWithRetryAsync(
                sessionId,
                cancellationToken
            );

            if (string.IsNullOrWhiteSpace(username))
            {
                logger.LogWarning(
                    "Could not retrieve username for session {sessionId}.",
                    sessionId
                );

                return;
            }

            if (sessionStateTracker.TryGetActiveSession(
    out int activeSessionId,
    out string? activeUsername
) &&
    activeSessionId == sessionId &&
    string.Equals(
        activeUsername,
        username,
        StringComparison.OrdinalIgnoreCase
    ))
{
    logger.LogInformation(
        "Duplicate login notification ignored for {username}.",
        username
    );

    return;
}

sessionUsers[sessionId] = username;

eventQueue.Enqueue(new AgentEvent
{
    Type = "STUDENT_LOGIN",
    OccurredAt = DateTime.UtcNow,
    ComputerUsername = username
});

sessionStateTracker.SetActiveSession(sessionId, username);

            logger.LogInformation(
                "Login event queued for {username}.",
                username
            );

            return;
        }

        if (change.Reason == SessionChangeReason.SessionLogoff)
        {
            if (sessionUsers.TryGetValue(
                sessionId,
                out string? username
            ))
            {
                eventQueue.Enqueue(new AgentEvent
                {
                    Type = "STUDENT_LOGOUT",
                    OccurredAt = DateTime.UtcNow,
                    ComputerUsername = username
                });

                sessionUsers.Remove(sessionId);
                sessionStateTracker.ClearActiveSession(sessionId);

                logger.LogInformation(
                    "Logout event queued for {username}.",
                    username
                );
            }
        }
    }

    private async Task<string?> GetSessionUsernameWithRetryAsync(
        int sessionId,
        CancellationToken cancellationToken
    )
    {
        const int maxAttempts = 5;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                string? username =
                    sessionMonitor.GetSessionUsername(sessionId);

                if (!string.IsNullOrWhiteSpace(username))
                    return username;
            }
            catch (Win32Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Username retrieval attempt {attempt} failed for session {sessionId}.",
                    attempt,
                    sessionId
                );
            }

            if (attempt < maxAttempts)
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(1),
                    cancellationToken
                );
            }
        }

        logger.LogWarning(
            "Could not retrieve username for session {sessionId} after {attempts} attempts.",
            sessionId,
            maxAttempts
        );

        return null;
    }

    public override async Task StopAsync(
    CancellationToken cancellationToken
)
{
    // Stop accepting new notifications.
    changes.Writer.TryComplete();

    // Allow the processor to finish queued notifications.
    await base.StopAsync(cancellationToken);
}
}
