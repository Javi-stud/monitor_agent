    using Microsoft.Extensions.DependencyInjection.Extensions;
    using Microsoft.Extensions.Hosting.WindowsServices;
    using LabMonitorAgent;

    var builder = Host.CreateApplicationBuilder(args);
    builder.Logging.AddEventLog();
    builder.Logging.SetMinimumLevel(LogLevel.Debug);

    builder.Services.Configure<HostOptions>(options =>
    {
        options.BackgroundServiceExceptionBehavior =
            BackgroundServiceExceptionBehavior.StopHost;
    });

    if (WindowsServiceHelpers.IsWindowsService())
    {
        builder.Configuration.AddJsonFile(
            @"C:\ProgramData\MonitorWatch\Agent\appsettings.json",
            optional: false,
            reloadOnChange: false
        );
    }
    else
    {
        builder.Configuration.AddJsonFile(
            "appsettings.Development.json",
            optional: false,
            reloadOnChange: true
        );
    }

    builder.Services.AddWindowsService(options =>
    {
        options.ServiceName = "MonitorWatch Agent";
    });


    if (WindowsServiceHelpers.IsWindowsService())
    {
        builder.Services.Replace(
            ServiceDescriptor.Singleton<IHostLifetime, ClumsWindowsServiceLifetime>()
        );
    }

    var backendUrl = builder.Configuration["Backend:BaseUrl"];
    var agentApiKey = builder.Configuration["Backend:AgentApiKey"];

    if (string.IsNullOrWhiteSpace(backendUrl))
        throw new InvalidOperationException("Backend URL is missing.");

    if (string.IsNullOrWhiteSpace(agentApiKey))
        throw new InvalidOperationException("Agent API key is missing.");

    builder.Services.AddHttpClient("MonitorWatch", client =>
    {
        client.BaseAddress = new Uri(backendUrl);
        client.DefaultRequestHeaders.Add("X-Agent-Key", agentApiKey);
    });

    builder.Services.AddSingleton<ComputerIdentity>();
    builder.Services.AddSingleton<NetworkInfo>();
    builder.Services.AddSingleton<WindowsSessionMonitor>();
    builder.Services.AddSingleton<SessionStateTracker>();
    builder.Services.AddSingleton<AgentEventQueue>();
    builder.Services.AddSingleton<ShutdownEventDetector>();
    builder.Services.AddSingleton<AgentEventSender>();
    builder.Services.AddSingleton<ComputerInfo>();
    builder.Services.AddSingleton<AgentLogWriter>();
    builder.Services.AddSingleton<BackendMonitor>();
    builder.Services.AddSingleton<ISoftwareInventoryReader, WindowsRegistrySoftwareReader>();
    builder.Services.AddSingleton<IWatchedFolderProvider, WindowsDownloadsFolderProvider>();

    // NEW: Register the session processor
    builder.Services.AddSingleton<SessionChangeProcessor>();

    // NEW: Run the same processor as a background service
    builder.Services.AddHostedService<SessionChangeProcessor>(
        provider => provider.GetRequiredService<SessionChangeProcessor>()
    );

    builder.Services.AddHostedService<SoftwareMonitor>();
    builder.Services.AddHostedService<FileActivityMonitor>();
    builder.Services.AddHostedService<Worker>();


    var host = builder.Build();

    var agentLogWriter = host.Services.GetRequiredService<AgentLogWriter>();
    var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();

    lifetime.ApplicationStarted.Register(() =>
    {
        agentLogWriter.LogMessageAsync(
            "HOST_APPLICATION_STARTED"
        ).GetAwaiter().GetResult();
    });

    lifetime.ApplicationStopping.Register(() =>
    {
        agentLogWriter.LogMessageAsync(
            "HOST_APPLICATION_STOPPING"
        ).GetAwaiter().GetResult();
    });

    lifetime.ApplicationStopped.Register(() =>
    {
        agentLogWriter.LogMessageAsync(
            "HOST_APPLICATION_STOPPED"
        ).GetAwaiter().GetResult();
    });

    try
    {
        host.Run();
    }
    catch (Exception ex)
    {
        try
        {
            agentLogWriter.LogMessageAsync(
                $"HOST_RUN_EXCEPTION={ex}"
            ).GetAwaiter().GetResult();
        }
        catch
        {
            // Preserve the original exception.
        }

        throw;
    }
