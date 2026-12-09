
using System.Text.Json;
using System.Net.Http.Json;

namespace LabMonitorAgent;

public class Worker(
    ILogger<Worker> logger,
    AgentLogWriter logWriter,
    ComputerInfo computerInfo,
    NetworkInfo networkInfo,
    ComputerIdentity computerIdentity,
    IHttpClientFactory httpClientFactory,
    BackendMonitor backendMonitor,
    AgentEventSender eventSender
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await logWriter.LogEventAsync("AGENT_STARTED");
        logger.LogInformation("Agent Started");

        HttpClient client = httpClientFactory.CreateClient(
            AgentStorage.HttpClientName
        );

        ComputerDetails computer = new ComputerDetails
{
    ComputerUuid = computerIdentity.GetOrCreateUuid(),
    ComputerName = computerInfo.GetComputerName(),
    IpAddress = "",
    MacAddress = "",
    AgentVersion = typeof(Worker).Assembly.GetName().Version?.ToString() ?? "1.0.0"
};

// Wait for the network adapter to become available.
for (int attempt = 1; attempt <= 10; attempt++)
{
    computer.IpAddress = networkInfo.GetEthernetIPAddress();
    computer.MacAddress = networkInfo.GetEthernetMacAddress();

    if (computer.IpAddress != "No active Ethernet IPv4 address found")
    {
        string message =
            $"NETWORK_DETECTED Attempt={attempt} IP={computer.IpAddress} MAC={computer.MacAddress}";

        logger.LogInformation("{message}", message);
        await logWriter.LogMessageAsync(message);

        break;
    }

    string warning = $"NETWORK_NOT_READY Attempt={attempt}/10";

    logger.LogWarning("{warning}", warning);
    await logWriter.LogMessageAsync(warning);

    if (attempt < 10)
    {
        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
    }
}

        string json = JsonSerializer.Serialize(
            computer,
            new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                WriteIndented = true
            }
        );

        logger.LogInformation("Computer Information JSON:");
        logger.LogInformation("{json}", json);

        logger.LogInformation("Computer UUID: {uuid}", computer.ComputerUuid);
        logger.LogInformation("Computer Name: {name}", computer.ComputerName);
        logger.LogInformation("IP Address: {ip}", computer.IpAddress);
        logger.LogInformation("MAC Address: {mac}", computer.MacAddress);

        string? activeUsername = computerInfo.GetActiveUsername();

        if (string.IsNullOrWhiteSpace(activeUsername))
        {
            logger.LogInformation("No active Windows user detected.");
        }
        else
        {
            logger.LogInformation(
                "Active Windows user: {username}",
                activeUsername
            );
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // STEP 1: Check backend availability
                bool isAvailable = await backendMonitor.IsAvailableAsync(
                    stoppingToken
                );

                if (!isAvailable)
                {
                    logger.LogWarning(
                        "Backend unavailable. Retrying in 30 seconds."
                    );

                    await Task.Delay(
                        TimeSpan.FromSeconds(30),
                        stoppingToken
                    );

                    continue;
                }

                logger.LogInformation("Backend is available!");

                // STEP 2: Register computer
                AgentConfig config;

                try
                {
                    using HttpResponseMessage response = await client.PostAsJsonAsync(
                        "api/agent/register",
                        computer,
                        AgentJson.Options,
                        stoppingToken
                    );

                    response.EnsureSuccessStatusCode();

                    AgentConfig? registration =
                        await response.Content.ReadFromJsonAsync<AgentConfig>(
                            AgentJson.Options,
                            stoppingToken
                        );

                    if (registration == null)
                    {
                        throw new InvalidOperationException(
                            "The server returned an empty registration response."
                        );
                    }

                    config = registration;

                    logger.LogInformation("Computer registered successfully.");
                }
                catch (OperationCanceledException)
                    when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Computer registration failed.");

                    await Task.Delay(
                        TimeSpan.FromSeconds(30),
                        stoppingToken
                    );

                    continue;
                }

                // STEP 3: Send heartbeats
                bool connectionLost = false;

                while (!stoppingToken.IsCancellationRequested)
                {
                    int heartbeatSeconds = config.HeartbeatIntervalSeconds > 0
                        ? config.HeartbeatIntervalSeconds
                        : 30;

                    await Task.Delay(
                        TimeSpan.FromSeconds(heartbeatSeconds),
                        stoppingToken
                    );

                    var heartbeat = new
                    {
                        ComputerUuid = computer.ComputerUuid,
                        AgentVersion = computer.AgentVersion
                    };

                    // STEP 3A: Send heartbeat
                    try
                    {
                        using HttpResponseMessage response = await client.PostAsJsonAsync(
                            "api/agent/heartbeat",
                            heartbeat,
                            AgentJson.Options,
                            stoppingToken
                        );

                        response.EnsureSuccessStatusCode();

                        logger.LogInformation("Heartbeat sent successfully.");
                    }
                    catch (OperationCanceledException)
                        when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Heartbeat failed. Reconnecting...");
                        connectionLost = true;
                        break;
                    }

                    // STEP 3B: Send pending events
                    try
                    {
                        bool eventsSent = await eventSender.SendPendingEventsAsync(
                            Guid.Parse(computer.ComputerUuid),
                            stoppingToken
                        );

                        if (!eventsSent)
                        {
                            logger.LogWarning(
                                "Some events remain queued for the next retry."
                            );
                        }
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
                            "Event delivery failed. Events will be retried."
                        );
                    }
                }

                if (stoppingToken.IsCancellationRequested)
                    break;

                if (connectionLost)
                {
                    logger.LogWarning(
                        "Connection lost. Returning to backend availability checks."
                    );
                }
            }
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            // Expected when the agent is shutting down.
        }
        finally
        {
            await logWriter.LogEventAsync("AGENT_STOPPED");
            logger.LogInformation("Agent Stopped");
        }
    }
}
