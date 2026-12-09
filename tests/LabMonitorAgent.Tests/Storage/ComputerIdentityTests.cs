using LabMonitorAgent.Tests.Helpers;

namespace LabMonitorAgent.Tests.Storage;

public class ComputerIdentityTests
{
    [Fact]
    public void GetOrCreateUuid_CreatesPersistsAndReusesValidGuid()
    {
        using TempDirectoryScope temp = new();
        string idFile = temp.GetPath("computer-id.txt");

        ComputerIdentity first = new(idFile);
        string createdUuid = first.GetOrCreateUuid();

        Assert.True(Guid.TryParse(createdUuid, out _));

        ComputerIdentity second = new(idFile);
        Assert.Equal(createdUuid, second.GetOrCreateUuid());
    }

    [Fact]
    public void GetOrCreateUuid_ReplacesCorruptFileContentWithValidGuid()
    {
        using TempDirectoryScope temp = new();
        string idFile = temp.GetPath("computer-id.txt");
        File.WriteAllText(idFile, "not-a-guid");

        ComputerIdentity identity = new(idFile);
        string regenerated = identity.GetOrCreateUuid();

        Assert.True(Guid.TryParse(regenerated, out _));
        Assert.Equal(regenerated, File.ReadAllText(idFile).Trim());
    }
}
