using LabMonitorAgent.Tests.Helpers;

namespace LabMonitorAgent.Tests.Storage;

public class AgentStorageTests
{
    [Fact]
    public void ResolveDataFilePath_WithOverride_CreatesParentDirectoryAndReturnsOverride()
    {
        using TempDirectoryScope temp = new();
        string overridePath = temp.GetPath("nested", "data", "custom.json");

        string resolved = AgentStorage.ResolveDataFilePath("ignored.json", overridePath);

        Assert.Equal(overridePath, resolved);
        Assert.True(Directory.Exists(Path.GetDirectoryName(overridePath)));
    }

    [Fact]
    public void WriteTextAtomically_WritesAndOverwritesWithoutLeavingTempFile()
    {
        using TempDirectoryScope temp = new();
        string targetPath = temp.GetPath("sub", "state.json");

        AgentStorage.WriteTextAtomically(targetPath, "{\"v\":1}");
        AgentStorage.WriteTextAtomically(targetPath, "{\"v\":2}");

        Assert.Equal("{\"v\":2}", File.ReadAllText(targetPath));
        Assert.False(File.Exists(targetPath + ".tmp"));
    }
}
