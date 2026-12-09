
namespace LabMonitorAgent;

public class AgentEvent
{
    public Guid EventId { get; set; } = Guid.NewGuid();

    public string Type { get; set; } = "";

    public DateTime OccurredAt { get; set; }

    public string? ComputerUsername { get; set; }

    // Software information
    public string? SoftwareName { get; set; }

    public string? SoftwareVersion { get; set; }

    public DateTime? SoftwareInstallDate { get; set; }

    // File information
    public string? FileName { get; set; }

    public string? FileExtension { get; set; }

    public long? FileSize { get; set; }

    public string? FilePath { get; set; }
}
