using LabMonitorAgent.Tests.Helpers;

namespace LabMonitorAgent.Tests.Storage;

public class AgentLogWriterTests
{
    [Fact]
    public async Task LogEventAndMessage_AppendTimestampedEntriesToFile()
    {
        using TempDirectoryScope temp = new();
        string logFile = temp.GetPath("logs", "agent.log");

        AgentLogWriter writer = new(logFile);
        await writer.LogEventAsync("AGENT_STARTED");
        await writer.LogMessageAsync("CUSTOM_MESSAGE=42");

        string[] lines = await File.ReadAllLinesAsync(logFile);
        Assert.Equal(2, lines.Length);
        Assert.Contains("AGENT_STARTED", lines[0]);
        Assert.Contains("CUSTOM_MESSAGE=42", lines[1]);
    }
}
