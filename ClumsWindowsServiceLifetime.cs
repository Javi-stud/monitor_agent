
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using System.ServiceProcess;

namespace LabMonitorAgent;

public class ClumsWindowsServiceLifetime : WindowsServiceLifetime
{
    private readonly SessionChangeProcessor sessionChangeProcessor;

    public ClumsWindowsServiceLifetime(
        IHostEnvironment environment,
        IHostApplicationLifetime applicationLifetime,
        ILoggerFactory loggerFactory,
        IOptions<HostOptions> optionsAccessor,
        IOptions<WindowsServiceLifetimeOptions> windowsServiceOptionsAccessor,
        SessionChangeProcessor sessionChangeProcessor
    ) : base(
        environment,
        applicationLifetime,
        loggerFactory,
        optionsAccessor,
        windowsServiceOptionsAccessor
    )
    {
        this.sessionChangeProcessor = sessionChangeProcessor;

        CanHandleSessionChangeEvent = true;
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
}
