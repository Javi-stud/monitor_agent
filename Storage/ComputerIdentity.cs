
namespace LabMonitorAgent;

public class ComputerIdentity
{
    private readonly string identityFilePath;

    public ComputerIdentity() : this(filePathOverride: null)
    {
    }

    internal ComputerIdentity(string? filePathOverride)
    {
        identityFilePath = AgentStorage.ResolveDataFilePath(
            "computer-id.txt",
            filePathOverride
        );
    }

    public string GetOrCreateUuid()
    {
        AgentStorage.EnsureParentDirectory(identityFilePath);

        if (File.Exists(identityFilePath))
        {
            string savedUuid = File.ReadAllText(identityFilePath).Trim();

            if (Guid.TryParse(savedUuid, out Guid existingUuid))
            {
                return existingUuid.ToString();
            }
        }

        string newUuid = Guid.NewGuid().ToString();

        File.WriteAllText(identityFilePath, newUuid);

        return newUuid;
    }
}
