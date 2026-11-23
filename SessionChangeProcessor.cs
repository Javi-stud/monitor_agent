
using System.ComponentModel;
using System.ServiceProcess;
using System.Threading.Channels;

namespace LabMonitorAgent;

public class SessionChangeProcessor : BackgroundService
{
    private readonly WindowsSessionMonitor sessionMonitor;
    private readonly AgentEventQueue eventQueue;
    private readonly ILogger<SessionChangeProcessor> logger;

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
        ILogger<SessionChangeProcessor> logger
    )
    {
        this.sessionMonitor = sessionMonitor;
        this.eventQueue = eventQueue;
        this.logger = logger;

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
        return changes.Writer.TryWrite(change);
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken
    )
    {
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

            sessionUsers[sessionId] = username;

            eventQueue.Enqueue(new AgentEvent
            {
                Type = "STUDENT_LOGIN",
                OccurredAt = DateTime.UtcNow,
                ComputerUsername = username
            });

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
