using LabMonitorAgent.Tests.Helpers;
using Microsoft.Extensions.Configuration;

namespace LabMonitorAgent.Tests.Monitors;

public class WindowsDownloadsFolderProviderTests
{
    [Fact]
    public void GetWatchedFolders_ExpandsDeduplicatesAndSkipsMissingConfiguredPaths()
    {
        using TempDirectoryScope temp = new();
        string existingA = temp.GetPath("DownloadsA");
        string existingB = temp.GetPath("DownloadsB");
        Directory.CreateDirectory(existingA);
        Directory.CreateDirectory(existingB);

        string envVarName = $"CLUMS_TEST_DIR_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(envVarName, existingB);

        try
        {
            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Monitoring:WatchedFolders:0"] = existingA,
                    ["Monitoring:WatchedFolders:1"] = existingA.ToUpperInvariant(),
                    ["Monitoring:WatchedFolders:2"] = $"%{envVarName}%",
                    ["Monitoring:WatchedFolders:3"] = temp.GetPath("DoesNotExist"),
                    ["Monitoring:WatchedFolders:4"] = "   "
                })
                .Build();

            WindowsDownloadsFolderProvider provider = new(config);
            List<WatchedFolder> folders = provider.GetWatchedFolders();

            Assert.Equal(2, folders.Count);
            Assert.Contains(folders, f => string.Equals(f.FolderPath, existingA, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(folders, f => string.Equals(f.FolderPath, existingB, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Environment.SetEnvironmentVariable(envVarName, null);
        }
    }
}
