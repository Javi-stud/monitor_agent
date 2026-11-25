
using System.Diagnostics.Eventing.Reader;
using System.Threading.Channels;
using System.Xml.Linq;

namespace LabMonitorAgent;

public sealed class ShutdownEventWatcher : BackgroundService
{
    private readonly AgentEventQueue eventQueue;
    private readonly AgentEventSender eventSender;
    private readonly ComputerIdentity computerIdentity;
    private readonly AgentLogWriter agentLogWriter;
    private readonly ILogger<ShutdownEventWatcher> logger;

    private readonly Channel<ShutdownNotification> notifications =
        Channel.CreateUnbounded<ShutdownNotification>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            }
        );

    private sealed record ShutdownNotification(
        string EventType,
        DateTime OccurredAtUtc,
        long? RecordId,
        string? InitiatingProcess,
        string? InitiatingUser
    );

    public ShutdownEventWatcher(
        AgentEventQueue eventQueue,
        AgentEventSender eventSender,
        ComputerIdentity computerIdentity,
        AgentLogWriter agentLogWriter,
        ILogger<ShutdownEventWatcher> logger
    )
    {
        this.eventQueue = eventQueue;
        this.eventSender = eventSender;
        this.computerIdentity = computerIdentity;
        this.agentLogWriter = agentLogWriter;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken
    )
    {
        EventLogWatcher? watcher = null;

        try
        {
            EventLogQuery query = new(
                "System",
                PathType.LogName,
                "*[System[Provider[@Name='User32'] and EventID=1074]]"
            );

            // Listen only for new events.
            // Do not process historical shutdown records.
            watcher = new EventLogWatcher(
                query,
                null,
                false
            );

            watcher.EventRecordWritten += OnEventRecordWritten;
            watcher.Enabled = true;

            await agentLogWriter.LogMessageAsync(
                "SHUTDOWN_EVENT_WATCHER_STARTED"
            );

            logger.LogInformation(
                "Windows shutdown event watcher started."
            );

            await foreach (
                ShutdownNotification notification in
                notifications.Reader.ReadAllAsync(stoppingToken)
            )
            {
                await ProcessNotificationAsync(
                    notification,
                    stoppingToken
                );
            }
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            // Expected when the agent stops.
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Shutdown event watcher failed."
            );

            try
            {
                await agentLogWriter.LogMessageAsync(
                    $"SHUTDOWN_WATCHER_EXCEPTION={ex.GetType().Name}_{ex.Message}"
                );
            }
            catch
            {
                // Preserve the original exception.
            }
        }
        finally
        {
            if (watcher != null)
            {
                watcher.Enabled = false;
                watcher.EventRecordWritten -= OnEventRecordWritten;
                watcher.Dispose();
            }

            await agentLogWriter.LogMessageAsync(
                "SHUTDOWN_EVENT_WATCHER_STOPPED"
            );
        }
    }

    private void OnEventRecordWritten(
        object? sender,
        EventRecordWrittenEventArgs e
    )
    {
        if (e.EventException != null)
        {
            logger.LogError(
                e.EventException,
                "Windows shutdown event notification failed."
            );

            return;
        }

        if (e.EventRecord == null)
            return;

        using EventRecord record = e.EventRecord;

        try
        {
            XDocument document = XDocument.Parse(record.ToXml());

            string? shutdownType = GetEventData(
                document,
                "param5"
            );

            string? initiatingProcess = GetEventData(
                document,
                "param1"
            );

            string? initiatingUser = GetEventData(
                document,
                "param7"
            );

            string? eventType = shutdownType?
                .Trim()
                .ToLowerInvariant() switch
            {
                "power off" => "SYSTEM_SHUTDOWN",
                "restart" => "SYSTEM_RESTART",
                _ => null
            };

            if (eventType == null)
            {
                logger.LogInformation(
                    "Ignoring unsupported shutdown type: {type}",
                    shutdownType
                );

                return;
            }

            DateTime occurredAt =
                record.TimeCreated?.ToUniversalTime()
                ?? DateTime.UtcNow;

            ShutdownNotification notification = new(
                eventType,
                occurredAt,
                record.RecordId,
                initiatingProcess,
                initiatingUser
            );

            bool queued = notifications.Writer.TryWrite(
                notification
            );

            if (!queued)
            {
                logger.LogWarning(
                    "Could not queue Windows shutdown notification."
                );
            }
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to parse Windows shutdown event."
            );
        }
    }

    private static string? GetEventData(
        XDocument document,
        string parameterName
    )
    {
        return document
            .Descendants()
            .FirstOrDefault(element =>
                element.Name.LocalName == "Data" &&
                (string?)element.Attribute("Name") == parameterName
            )
            ?.Value;
    }

    private async Task ProcessNotificationAsync(
        ShutdownNotification notification,
        CancellationToken stoppingToken
    )
    {
        try
        {
            await agentLogWriter.LogMessageAsync(
                $"WINDOWS_SHUTDOWN_REQUEST_DETECTED_Type={notification.EventType}_RecordId={notification.RecordId}_Process={notification.InitiatingProcess}_User={notification.InitiatingUser}"
            );

            AgentEvent shutdownEvent = new()
            {
                Type = notification.EventType,
                OccurredAt = notification.OccurredAtUtc
            };

            eventQueue.Enqueue(shutdownEvent);

            await agentLogWriter.LogMessageAsync(
                $"SHUTDOWN_EVENT_QUEUED={notification.EventType}_EventId={shutdownEvent.EventId}"
            );

            Guid computerUuid = Guid.Parse(
                computerIdentity.GetOrCreateUuid()
            );

            using CancellationTokenSource timeout =
                CancellationTokenSource.CreateLinkedTokenSource(
                    stoppingToken
                );

            timeout.CancelAfter(TimeSpan.FromSeconds(5));

            bool sent = await eventSender.SendPendingEventsAsync(
                computerUuid,
                timeout.Token
            );

            await agentLogWriter.LogMessageAsync(
                $"SHUTDOWN_SEND_RESULT={sent}"
            );

            if (sent)
            {
                logger.LogInformation(
                    "Shutdown event delivered: {eventType}",
                    notification.EventType
                );
            }
            else
            {
                logger.LogWarning(
    "Shutdown event delivery failed for {EventType}. Events remain queued.",
    notification.EventType
);
            }
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            // Agent is stopping.
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to process shutdown notification."
            );

            try
            {
                await agentLogWriter.LogMessageAsync(
                    $"SHUTDOWN_NOTIFICATION_EXCEPTION={ex.GetType().Name}_{ex.Message}"
                );
            }
            catch
            {
                // Preserve the original exception.
            }
        }
    }
}
