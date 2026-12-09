namespace LabMonitorAgent;

public static class AgentStorage
{
    public const string ProductName = "MonitorWatch";
    public const string HttpClientName = "MonitorWatch";
    public const string ServiceName = "MonitorWatch Agent";

    public static string AgentDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        ProductName,
        "Agent"
    );

    public static string ConfigFilePath => Path.Combine(
        AgentDataDirectory,
        "appsettings.json"
    );

    public static string LogsDirectory => Path.Combine(
        AgentDataDirectory,
        "Logs"
    );

    public static string ResolveDataFilePath(
        string fileName,
        string? overridePath = null
    )
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            EnsureParentDirectory(overridePath);
            return overridePath;
        }

        string directory = AgentDataDirectory;
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, fileName);
    }

    public static void EnsureParentDirectory(string filePath)
    {
        string? parentDirectory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }
    }

    public static void WriteTextAtomically(string filePath, string content)
    {
        EnsureParentDirectory(filePath);
        string temporaryFile = filePath + ".tmp";

        try
        {
            File.WriteAllText(temporaryFile, content);
            File.Move(temporaryFile, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryFile))
            {
                File.Delete(temporaryFile);
            }
        }
    }
}
