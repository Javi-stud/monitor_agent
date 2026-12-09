using System.Net;
using System.Text.Json;
using LabMonitorAgent.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace LabMonitorAgent.Tests.Communication;

public class AgentEventSenderTests
{
    [Fact]
    public async Task SendPendingEventsAsync_ReturnsTrueWithoutHttpRequest_WhenQueueIsEmpty()
    {
        using TempDirectoryScope temp = new();
        AgentEventQueue queue = new(temp.GetPath("queue.json"));
        StubHttpMessageHandler handler = new(HttpStatusCode.OK);
        AgentEventSender sender = new(
            new StubHttpClientFactory(handler),
            queue,
            NullLogger<AgentEventSender>.Instance
        );

        bool result = await sender.SendPendingEventsAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.True(result);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SendPendingEventsAsync_PostsEventsAndAcknowledgesOnSuccess()
    {
        using TempDirectoryScope temp = new();
        AgentEventQueue queue = new(temp.GetPath("queue.json"));
        AgentEvent queuedEvent = new() { Type = "FILE_DETECTED", FileName = "styles.css", FileSize = 33368 };
        queue.Enqueue(queuedEvent);

        StubHttpMessageHandler handler = new(HttpStatusCode.OK);
        AgentEventSender sender = new(
            new StubHttpClientFactory(handler),
            queue,
            NullLogger<AgentEventSender>.Instance
        );

        Guid computerUuid = Guid.NewGuid();
        bool result = await sender.SendPendingEventsAsync(computerUuid, CancellationToken.None);

        Assert.True(result);
        Assert.Equal(0, queue.Count);
        CapturedHttpRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/agent/events", request.RequestUri?.AbsolutePath);

        using JsonDocument doc = JsonDocument.Parse(request.Body!);
        Assert.Equal(computerUuid, doc.RootElement.GetProperty("computer_uuid").GetGuid());
        Assert.Equal(
            queuedEvent.EventId,
            doc.RootElement.GetProperty("events")[0].GetProperty("event_id").GetGuid()
        );
    }

    [Fact]
    public async Task SendPendingEventsAsync_RetainsEvents_WhenServerRejectsOrRequestThrows()
    {
        using TempDirectoryScope temp = new();
        AgentEventQueue queue = new(temp.GetPath("queue.json"));
        queue.Enqueue(new AgentEvent { Type = "FILE_DETECTED", FileName = "a.zip" });

        AgentEventSender failingStatusSender = new(
            new StubHttpClientFactory(new StubHttpMessageHandler(HttpStatusCode.InternalServerError, "boom")),
            queue,
            NullLogger<AgentEventSender>.Instance
        );

        Assert.False(await failingStatusSender.SendPendingEventsAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(1, queue.Count);

        AgentEventSender throwingSender = new(
            new StubHttpClientFactory(new StubHttpMessageHandler((_, _) => throw new HttpRequestException("offline"))),
            queue,
            NullLogger<AgentEventSender>.Instance
        );

        Assert.False(await throwingSender.SendPendingEventsAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public async Task SendShutdownEventAsync_AcknowledgesOnlyShutdownEvent_LeavingOtherEventsQueued()
    {
        using TempDirectoryScope temp = new();
        AgentEventQueue queue = new(temp.GetPath("queue.json"));
        AgentEvent regularEvent = new() { Type = "FILE_DETECTED", FileName = "keep.pdf" };
        AgentEvent shutdownEvent = new() { Type = "SYSTEM_SHUTDOWN" };
        queue.Enqueue(regularEvent);
        queue.Enqueue(shutdownEvent);

        StubHttpMessageHandler handler = new(HttpStatusCode.OK);
        AgentEventSender sender = new(
            new StubHttpClientFactory(handler),
            queue,
            NullLogger<AgentEventSender>.Instance
        );

        bool result = await sender.SendShutdownEventAsync(Guid.NewGuid(), shutdownEvent, CancellationToken.None);

        Assert.True(result);
        Assert.Equal(1, queue.Count);
        Assert.Equal(regularEvent.EventId, Assert.Single(queue.GetPendingBatch(10)).EventId);
    }
}
