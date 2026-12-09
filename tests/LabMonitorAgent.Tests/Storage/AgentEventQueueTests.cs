using LabMonitorAgent.Tests.Helpers;

namespace LabMonitorAgent.Tests.Storage;

public class AgentEventQueueTests
{
    [Fact]
    public void EnqueueAndAcknowledge_PersistAcrossInstancesAndMaintainFifoOrder()
    {
        using TempDirectoryScope temp = new();
        string queueFile = temp.GetPath("pending-events.json");

        AgentEventQueue queue = new(queueFile);
        AgentEvent first = new() { Type = "STUDENT_LOGIN", ComputerUsername = "alice" };
        AgentEvent second = new() { Type = "FILE_DETECTED", FileName = "notes.pdf", FileSize = 1234 };
        AgentEvent third = new() { Type = "STUDENT_LOGOUT", ComputerUsername = "alice" };

        queue.Enqueue(first);
        queue.Enqueue(second);
        queue.Enqueue(third);

        Assert.Equal(3, queue.Count);
        List<AgentEvent> batch = queue.GetPendingBatch(2);
        Assert.Equal([first.EventId, second.EventId], batch.Select(e => e.EventId));

        queue.Acknowledge([first.EventId]);
        Assert.Equal(2, queue.Count);

        AgentEventQueue reloaded = new(queueFile);
        Assert.Equal(2, reloaded.Count);
        Assert.Equal(
            [second.EventId, third.EventId],
            reloaded.GetPendingBatch(10).Select(e => e.EventId)
        );
    }
}
