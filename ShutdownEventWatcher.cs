
using System.Diagnostics.Eventing.Reader;
using System.Threading.Channels;
using System.Xml.Linq;

namespace LabMonitorAgent;

public sealed class ShutdownEventWatcher : BackgroundService
{
    private const int User32ShutdownEventId = 1074;
    private const int KernelPowerEventId = 42;

    // SYSTEM_POWER_STATE values:
    // 5 = Hibernate
    // 6 = Shutdown
    private const int PowerSystemHibernate = 5;
    private const int PowerSystemShutdown = 6;

    private static readonly TimeSpan DuplicateSignalWindow =
        TimeSpan.FromMinutes(2);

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

    private readonly object notificationLock = new();

    private DateTime lastQueuedShutdownUtc = DateTime.MinValue;
    private string? lastQueuedShutdownType;

    private sealed record ShutdownNotification(
        string EventType,
        DateTime OccurredAtUtc,
        long? RecordId,
        string? InitiatingProcess,
        string? InitiatingUser,
        Guid AgentEventId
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
        List<EventLogWatcher> watchers = [];

        try
        {
            var sources = new[]
            {
                (
                    Provider: "User32",
                    EventId: User32ShutdownEventId,
                    XPath: "*[System[Provider[@Name='User32'] and EventID=1074]]"
                ),
                (
                    Provider: "Microsoft-Windows-Kernel-Power",
                    EventId: KernelPowerEventId,
                    XPath: "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=42]]"
                )
            };

            // Start both Windows event watchers.
            foreach (var source in sources)
            {
                EventLogWatcher? watcher = null;

                try
                {
                    EventLogQuery query = new(
                        "System",
                        PathType.LogName,
                        source.XPath
                    );

                    watcher = new EventLogWatcher(
                        query,
                        null,
                        false
                    );

                    watcher.EventRecordWritten += OnEventRecordWritten;
                    watcher.Enabled = true;

                    watchers.Add(watcher);

                    await agentLogWriter.LogMessageAsync(
                        $"SHUTDOWN_EVENT_SOURCE_STARTED={source.Provider}_EventId={source.EventId}"
                    );

                    logger.LogInformation(
                        "Started shutdown event watcher for {provider}, Event ID {eventId}.",
                        source.Provider,
                        source.EventId
                    );
                }
                catch (Exception ex)
                {
                    if (watcher != null)
                    {
                        watcher.EventRecordWritten -= OnEventRecordWritten;
                        watcher.Dispose();
                    }

                    logger.LogError(
                        ex,
                        "Could not start shutdown event watcher for {provider}.",
                        source.Provider
                    );

                    await agentLogWriter.LogMessageAsync(
                        $"SHUTDOWN_EVENT_SOURCE_FAILED={source.Provider}_EventId={source.EventId}_{ex.GetType().Name}"
                    );
                }
            }

            if (watchers.Count == 0)
            {
                throw new InvalidOperationException(
                    "No Windows shutdown event watchers could be started."
                );
            }

            await agentLogWriter.LogMessageAsync(
                $"SHUTDOWN_EVENT_WATCHER_STARTED_SourceCount={watchers.Count}"
            );

            logger.LogInformation(
                "Windows shutdown event watchers started."
            );

            // Process queued notifications.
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
            foreach (EventLogWatcher watcher in watchers)
            {
                watcher.EventRecordWritten -= OnEventRecordWritten;

                try
                {
                    watcher.Enabled = false;
                }
                catch
                {
                    // Continue disposing the remaining watchers.
                }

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

            string providerName = record.ProviderName ?? "";

            string? eventType = null;
            string? initiatingProcess = null;
            string? initiatingUser = null;

            // Source 1: Windows shutdown/restart request.
            if (
                record.Id == User32ShutdownEventId &&
                string.Equals(
                    providerName,
                    "User32",
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                string? shutdownType = GetEventData(
                    document,
                    "param5"
                );

                initiatingProcess = GetEventData(
                    document,
                    "param1"
                );

                initiatingUser = GetEventData(
                    document,
                    "param7"
                );

                eventType = shutdownType?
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
                        "Ignoring unsupported User32 shutdown type: {type}",
                        shutdownType
                    );

                    return;
                }
            }

            // Source 2: Windows Fast Startup transition.
            else if (
                record.Id == KernelPowerEventId &&
                string.Equals(
                    providerName,
                    "Microsoft-Windows-Kernel-Power",
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                string? targetText = GetEventData(
                    document,
                    "TargetState"
                );

                string? effectiveText = GetEventData(
                    document,
                    "EffectiveState"
                );

                if (
                    !int.TryParse(targetText, out int targetState) ||
                    !int.TryParse(effectiveText, out int effectiveState)
                )
                {
                    logger.LogWarning(
                        "Could not parse Kernel-Power 42 states. Target={target}, Effective={effective}",
                        targetText,
                        effectiveText
                    );

                    return;
                }

                // Only accept the exact Fast Startup combination:
                // TargetState = Shutdown (6)
                // EffectiveState = Hibernate (5)
                //
                // Ordinary sleep and hibernation events are ignored.

                if (
                    targetState != PowerSystemShutdown ||
                    effectiveState != PowerSystemHibernate
                )
                {
                    logger.LogInformation(
                        "Ignoring Kernel-Power 42. Target={target}, Effective={effective}",
                        targetState,
                        effectiveState
                    );

                    return;
                }

                eventType = "SYSTEM_SHUTDOWN";

                initiatingProcess =
                    "Microsoft-Windows-Kernel-Power Event 42 (Fast Startup)";

                initiatingUser = null;
            }
            else
            {
                return;
            }

            DateTime occurredAt =
                record.TimeCreated?.ToUniversalTime()
                ?? DateTime.UtcNow;

            lock (notificationLock)
            {
                // Prevent User32 1074 and Kernel-Power 42
                // from recording the same shutdown twice.
                if (
                    lastQueuedShutdownType == eventType &&
                    lastQueuedShutdownUtc != DateTime.MinValue &&
                    Math.Abs(
                        (occurredAt - lastQueuedShutdownUtc).TotalSeconds
                    ) <= DuplicateSignalWindow.TotalSeconds
                )
                {
                    logger.LogInformation(
                        "Duplicate shutdown signal ignored: {eventType}",
                        eventType
                    );

                    agentLogWriter.LogMessageAsync(
                        $"SHUTDOWN_DUPLICATE_SIGNAL_IGNORED={eventType}_RecordId={record.RecordId}"
                    ).GetAwaiter().GetResult();

                    return;
                }

                // Create the permanent queued event immediately.
                AgentEvent shutdownEvent = new()
                {
                    Type = eventType,
                    OccurredAt = occurredAt
                };

                // Save before background delivery begins.
                eventQueue.Enqueue(shutdownEvent);

                lastQueuedShutdownType = eventType;
                lastQueuedShutdownUtc = occurredAt;

                agentLogWriter.LogMessageAsync(
                    $"WINDOWS_SHUTDOWN_REQUEST_DETECTED_Type={eventType}_Provider={providerName}_RecordId={record.RecordId}_Process={initiatingProcess}_User={initiatingUser}"
                ).GetAwaiter().GetResult();

                agentLogWriter.LogMessageAsync(
                    $"SHUTDOWN_EVENT_QUEUED={eventType}_EventId={shutdownEvent.EventId}"
                ).GetAwaiter().GetResult();

                ShutdownNotification notification = new(
                    eventType,
                    occurredAt,
                    record.RecordId,
                    initiatingProcess,
                    initiatingUser,
                    shutdownEvent.EventId
                );

                bool queued = notifications.Writer.TryWrite(
                    notification
                );

                if (!queued)
                {
                    logger.LogWarning(
                        "Shutdown notification could not be added to the delivery channel. The event remains saved locally."
                    );

                    agentLogWriter.LogMessageAsync(
                        $"SHUTDOWN_NOTIFICATION_CHANNEL_FAILED_EventId={shutdownEvent.EventId}"
                    ).GetAwaiter().GetResult();
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to process Windows shutdown event."
            );

            try
            {
                agentLogWriter.LogMessageAsync(
                    $"SHUTDOWN_EVENT_CALLBACK_EXCEPTION={ex.GetType().Name}_{ex.Message}"
                ).GetAwaiter().GetResult();
            }
            catch
            {
                // Preserve the original exception.
            }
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
                $"SHUTDOWN_SEND_ATTEMPT_EventId={notification.AgentEventId}"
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
                $"SHUTDOWN_SEND_RESULT={sent}_EventId={notification.AgentEventId}_Remaining={eventQueue.Count}"
            );

            if (sent)
            {
                logger.LogInformation(
                    "Shutdown event delivery attempted: {eventType}",
                    notification.EventType
                );
            }
            else
            {
                logger.LogWarning(
                    "Shutdown event remains queued: {eventType}",
                    notification.EventType
                );
            }
        }
        catch (OperationCanceledException)
        {
            // The event was already saved locally.
            // The agent can retry delivery on its next startup.

            try
            {
                await agentLogWriter.LogMessageAsync(
                    $"SHUTDOWN_SEND_DEFERRED=True_EventId={notification.AgentEventId}"
                );
            }
            catch
            {
                // Preserve the original cancellation.
            }
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to send shutdown notification."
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
