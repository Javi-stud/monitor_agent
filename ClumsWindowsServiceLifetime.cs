
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using System.ServiceProcess;

namespace LabMonitorAgent;

public class ClumsWindowsServiceLifetime : WindowsServiceLifetime
{
    private readonly SessionChangeProcessor sessionChangeProcessor;
    private readonly AgentLogWriter agentLogWriter;
    private readonly ILogger<ClumsWindowsServiceLifetime> logger;

    public ClumsWindowsServiceLifetime(
        IHostEnvironment environment,
        IHostApplicationLifetime applicationLifetime,
        ILoggerFactory loggerFactory,
        IOptions<HostOptions> optionsAccessor,
        IOptions<WindowsServiceLifetimeOptions> windowsServiceOptionsAccessor,
        SessionChangeProcessor sessionChangeProcessor,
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

        if (!queued)
        {
            logger.LogWarning(
                "Windows session notification could not be queued."
            );
        }
    }

    protected override void OnShutdown()
    {
        agentLogWriter.LogMessageAsync(
            "WINDOWS_SERVICE_SHUTDOWN_CALLBACK_ENTERED"
        ).GetAwaiter().GetResult();

        logger.LogInformation(
            "Windows service shutdown callback received. Shutdown events are handled by ShutdownEventWatcher."
        );

        base.OnShutdown();
    }
}
