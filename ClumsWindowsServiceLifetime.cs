using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using System.ServiceProcess;

namespace LabMonitorAgent;

public class ClumsWindowsServiceLifetime : WindowsServiceLifetime
{
    private readonly SessionChangeProcessor sessionChangeProcessor;
    private readonly AgentEventQueue eventQueue;
    private readonly ShutdownEventDetector shutdownEventDetector;
    private readonly ILogger<ClumsWindowsServiceLifetime> logger;
    private readonly AgentLogWriter agentLogWriter;

    public ClumsWindowsServiceLifetime(
        IHostEnvironment environment,
        IHostApplicationLifetime applicationLifetime,
        ILoggerFactory loggerFactory,
        IOptions<HostOptions> optionsAccessor,
        IOptions<WindowsServiceLifetimeOptions> windowsServiceOptionsAccessor,
        SessionChangeProcessor sessionChangeProcessor,
        AgentEventQueue eventQueue,
        ShutdownEventDetector shutdownEventDetector,
        AgentLogWriter agentLogWriter
    ) : base(
        environment,
        applicationLifetime,
        loggerFactory,
        optionsAccessor,
        windowsServiceOptionsAccessor
    )
    {
        this.sessionChangeProcessor = sessionChangeProcessor;
        this.eventQueue = eventQueue;
        this.shutdownEventDetector = shutdownEventDetector;
        this.agentLogWriter = agentLogWriter;

        logger = loggerFactory.CreateLogger<ClumsWindowsServiceLifetime>();

        CanHandleSessionChangeEvent = true;
        CanShutdown = true;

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
    }

    protected override void OnShutdown()
    {
        try
        {
            string? eventType =
                shutdownEventDetector.DetectShutdownType(DateTime.Now);

            if (eventType != null)
            {
                eventQueue.Enqueue(new AgentEvent
                {
                    Type = eventType,
                    OccurredAt = DateTime.UtcNow
                });
            }
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to save the Windows shutdown event."
            );
        }

        base.OnShutdown();
    }
}