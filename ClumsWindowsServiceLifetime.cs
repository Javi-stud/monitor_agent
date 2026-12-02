
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using System.ServiceProcess;

namespace LabMonitorAgent;

public class ClumsWindowsServiceLifetime : WindowsServiceLifetime
{
    private readonly SessionChangeProcessor sessionChangeProcessor;
    private readonly AgentLogWriter agentLogWriter;
    private readonly ILogger<ClumsWindowsServiceLifetime> logger;

    private readonly ShutdownEventDetector shutdownEventDetector;
    private readonly AgentEventQueue eventQueue;
    private readonly AgentEventSender eventSender;
    private readonly ComputerIdentity computerIdentity;

    public ClumsWindowsServiceLifetime(
        IHostEnvironment environment,
        IHostApplicationLifetime applicationLifetime,
        ILoggerFactory loggerFactory,
        IOptions<HostOptions> optionsAccessor,
        IOptions<WindowsServiceLifetimeOptions> windowsServiceOptionsAccessor,
        SessionChangeProcessor sessionChangeProcessor,
        AgentLogWriter agentLogWriter,
        ShutdownEventDetector shutdownEventDetector,
        AgentEventQueue eventQueue,
        AgentEventSender eventSender,
        ComputerIdentity computerIdentity
    ) : base(
        environment,
        applicationLifetime,
        loggerFactory,
        optionsAccessor,
        windowsServiceOptionsAccessor
    )
    {
        this.sessionChangeProcessor = sessionChangeProcessor;
        this.agentLogWriter = agentLogWriter;
        this.shutdownEventDetector = shutdownEventDetector;
        this.eventQueue = eventQueue;
        this.eventSender = eventSender;
        this.computerIdentity = computerIdentity;

        logger = loggerFactory.CreateLogger<ClumsWindowsServiceLifetime>();

        CanHandleSessionChangeEvent = true;
        CanShutdown = true;
        CanHandlePowerEvent = true;

        this.agentLogWriter.LogMessageAsync(
            "CUSTOM_WINDOWS_SERVICE_LIFETIME_CREATED"
        ).GetAwaiter().GetResult();
    }

    protected override void OnSessionChange(
        SessionChangeDescription changeDescription
    )
    {
        agentLogWriter.LogMessageAsync(
            $"WINDOWS_SESSION_CALLBACK_ENTERED_Reason={changeDescription.Reason}_Session={changeDescription.SessionId}"
        ).GetAwaiter().GetResult();

        base.OnSessionChange(changeDescription);

        bool queued = sessionChangeProcessor.QueueChange(
            changeDescription
        );

        agentLogWriter.LogMessageAsync(
            $"WINDOWS_SESSION_CALLBACK_QUEUED={queued}"
        ).GetAwaiter().GetResult();

        if (!queued)
        {
            logger.LogWarning(
                "Windows session notification could not be queued."
            );
        }
    }

    protected override void OnShutdown()
    {
        try
        {
            agentLogWriter.LogMessageAsync(
                "WINDOWS_SERVICE_SHUTDOWN_CALLBACK_ENTERED"
            ).GetAwaiter().GetResult();

            logger.LogInformation(
                "Windows service shutdown callback received."
            );

            // Prefer Event ID 1074 to distinguish shutdown from restart.
            string? detectedType =
                shutdownEventDetector.DetectShutdownType(DateTime.Now);

            string eventType;

            if (!string.IsNullOrWhiteSpace(detectedType))
            {
                eventType = detectedType;

                agentLogWriter.LogMessageAsync(
                    $"SHUTDOWN_DETECTION_RESULT={eventType}"
                ).GetAwaiter().GetResult();
            }
            else
            {
                // The operating system notified this service that
                // Windows is shutting down, but Event ID 1074 was absent.
                eventType = "SYSTEM_SHUTDOWN";

                agentLogWriter.LogMessageAsync(
                    "SHUTDOWN_EVENT_FALLBACK_USED=True_Reason=SERVICE_SHUTDOWN_CALLBACK"
                ).GetAwaiter().GetResult();
            }

            // Persist the shutdown event before application cancellation.
            AgentEvent shutdownEvent = new()
            {
                Type = eventType,
                OccurredAt = DateTime.UtcNow
            };

            eventQueue.Enqueue(shutdownEvent);

            agentLogWriter.LogMessageAsync(
                $"SHUTDOWN_EVENT_QUEUED={eventType}_EventId={shutdownEvent.EventId}"
            ).GetAwaiter().GetResult();

            Guid computerUuid = Guid.Parse(
                computerIdentity.GetOrCreateUuid()
            );

            // Allow up to five seconds for final delivery.
            using CancellationTokenSource timeout =
                new(TimeSpan.FromSeconds(5));

            bool deliverySucceeded = true;
            int batches = 0;

            // Send pending batches, including the shutdown event.
            while (eventQueue.Count > 0 && batches < 10)
            {
                deliverySucceeded = eventSender.SendPendingEventsAsync(
                    computerUuid,
                    timeout.Token
                ).GetAwaiter().GetResult();

                batches++;

                if (!deliverySucceeded)
                    break;
            }

            bool allSent =
                deliverySucceeded && eventQueue.Count == 0;

            agentLogWriter.LogMessageAsync(
                $"SHUTDOWN_SEND_RESULT={allSent}_Remaining={eventQueue.Count}_Batches={batches}"
            ).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to process the final Windows shutdown event."
            );

            try
            {
                agentLogWriter.LogMessageAsync(
                    $"SHUTDOWN_CALLBACK_EXCEPTION={ex.GetType().Name}_{ex.Message}"
                ).GetAwaiter().GetResult();
            }
            catch
            {
                // Preserve shutdown even if logging fails.
            }
        }
        finally
        {
            // Stop the application only after the final send attempt.
            base.OnShutdown();
        }
    }

    protected override bool OnPowerEvent(
    PowerBroadcastStatus powerStatus
)
{
    agentLogWriter.LogMessageAsync(
        $"WINDOWS_POWER_EVENT_CALLBACK={powerStatus}"
    ).GetAwaiter().GetResult();

    return true;
}
}
