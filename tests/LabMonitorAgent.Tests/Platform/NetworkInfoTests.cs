namespace LabMonitorAgent.Tests.Platform;

public class NetworkInfoTests
{
    [Fact]
    public void GetEthernetMethods_ReturnNonEmptyStatusStrings()
    {
        NetworkInfo networkInfo = new();

        string ip = networkInfo.GetEthernetIPAddress();
        string mac = networkInfo.GetEthernetMacAddress();

        Assert.False(string.IsNullOrWhiteSpace(ip));
        Assert.False(string.IsNullOrWhiteSpace(mac));
    }
}
