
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

    public ClumsWindowsServiceLifetime(
        IHostEnvironment environment,
        IHostApplicationLifetime applicationLifetime,
        ILoggerFactory loggerFactory,
        IOptions<HostOptions> optionsAccessor,
        IOptions<WindowsServiceLifetimeOptions> windowsServiceOptionsAccessor,
        SessionChangeProcessor sessionChangeProcessor,
        AgentEventQueue eventQueue,
        ShutdownEventDetector shutdownEventDetector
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

        logger = loggerFactory.CreateLogger<ClumsWindowsServiceLifetime>();

        CanHandleSessionChangeEvent = true;
        CanShutdown = true;
    }

    protected override void OnSessionChange(
        SessionChangeDescription changeDescription
    )
    {
        base.OnSessionChange(changeDescription);

        bool queued = sessionChangeProcessor.QueueChange(
            changeDescription
        );

        if (!queued)
        {
            // The processor is no longer accepting notifications.
        }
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
