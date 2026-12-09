using System.Text.Json;

namespace LabMonitorAgent.Tests.Storage;

public class AgentJsonTests
{
    [Fact]
    public void Options_SerializeAndDeserializeUsingSnakeCase()
    {
        AgentEvent agentEvent = new()
        {
            Type = "FILE_DETECTED",
            OccurredAt = new DateTime(2026, 12, 9, 4, 0, 0, DateTimeKind.Utc),
            ComputerUsername = "LAB\\student",
            FileName = "report.pdf",
            FileExtension = ".pdf",
            FileSize = 4096,
            FilePath = @"C:\Users\student\Downloads\report.pdf"
        };

        string json = JsonSerializer.Serialize(agentEvent, AgentJson.Options);

        Assert.Contains("\"event_id\":", json);
        Assert.Contains("\"computer_username\":", json);
        Assert.Contains("\"file_name\":", json);
        Assert.Contains("\"file_size\":4096", json);

        string configJson = """
        {
          "heartbeat_interval_seconds": 15,
          "disconnection_timeout_seconds": 60,
          "latest_agent_version": "1.2.3",
          "computer_id": 7,
          "commands": [{ "id": 10, "type": "RESTART" }]
        }
        """;

        AgentConfig? config = JsonSerializer.Deserialize<AgentConfig>(configJson, AgentJson.Options);

        Assert.NotNull(config);
        Assert.Equal(15, config.HeartbeatIntervalSeconds);
        Assert.Equal(60, config.DisconnectionTimeoutSeconds);
        Assert.Equal("1.2.3", config.LatestAgentVersion);
        Assert.Equal(7, config.ComputerId);
        Assert.Single(config.Commands);
        Assert.Equal("RESTART", config.Commands[0].Type);
    }
}
