
using System.Net.Http.Json;

namespace LabMonitorAgent;

public class AgentEventSender(
    IHttpClientFactory httpClientFactory,
    AgentEventQueue eventQueue,
    ILogger<AgentEventSender> logger
)
{
    // NORMAL EVENT SENDING
    public async Task<bool> SendPendingEventsAsync(
        Guid computerUuid,
        CancellationToken cancellationToken
    )
    {
        HttpClient client = httpClientFactory.CreateClient(
            AgentStorage.HttpClientName
        );

        List<AgentEvent> batch = eventQueue.GetPendingBatch(100);

        if (batch.Count == 0)
        {
            return true;
        }

        var payload = new
        {
            ComputerUuid = computerUuid,
            Events = batch
        };

        try
        {
            using HttpResponseMessage response = await client.PostAsJsonAsync(
                "api/agent/events",
                payload,
                AgentJson.Options,
                cancellationToken
            );

            if (!response.IsSuccessStatusCode)
            {
                string responseBody = await response.Content.ReadAsStringAsync(
                    cancellationToken
                );

                logger.LogError(
                    "MonitorWatch server rejected event batch. Status={StatusCode}, Reason={Reason}, Response={Response}",
                    (int)response.StatusCode,
                    response.ReasonPhrase,
                    responseBody
                );

                return false;
            }

            eventQueue.Acknowledge(
                batch.Select(e => e.EventId).ToList()
            );

            logger.LogInformation(
                "Successfully sent and acknowledged {count} events.",
                batch.Count
            );

            return true;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to send events. They remain stored for retry."
            );

            return false;
        }
    }

    // INDEPENDENT SHUTDOWN EVENT SENDING
    public async Task<bool> SendShutdownEventAsync(
        Guid computerUuid,
        AgentEvent shutdownEvent,
        CancellationToken cancellationToken
    )
    {
        HttpClient client = httpClientFactory.CreateClient(
            AgentStorage.HttpClientName
        );

        var payload = new
        {
            ComputerUuid = computerUuid,
            Events = new[] { shutdownEvent }
        };

        try
        {
            logger.LogInformation(
                "Sending shutdown event independently. EventId={EventId}",
                shutdownEvent.EventId
            );

            using HttpResponseMessage response = await client.PostAsJsonAsync(
                "api/agent/events",
                payload,
                AgentJson.Options,
                cancellationToken
            );

            if (!response.IsSuccessStatusCode)
            {
                string responseBody = await response.Content.ReadAsStringAsync(
                    cancellationToken
                );

                logger.LogError(
                    "Shutdown event rejected. Status={StatusCode}, Reason={Reason}, Response={Response}",
                    (int)response.StatusCode,
                    response.ReasonPhrase,
                    responseBody
                );

                return false;
            }

            // Remove only the successfully sent shutdown event.
            eventQueue.Acknowledge(
                new List<Guid> { shutdownEvent.EventId }
            );

            logger.LogInformation(
                "Shutdown event successfully sent and acknowledged. EventId={EventId}",
                shutdownEvent.EventId
            );

            return true;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to send shutdown event independently. EventId={EventId}. Event remains queued.",
                shutdownEvent.EventId
            );

            return false;
        }
    }
}
