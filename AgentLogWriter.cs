
namespace LabMonitorAgent;

public class AgentLogWriter
{
    private readonly string logDirectory;
    private readonly string logFilePath;

    private readonly SemaphoreSlim writeLock = new(1, 1);

    public AgentLogWriter(string? testLogFilePath = null)
    {
        if (!string.IsNullOrWhiteSpace(testLogFilePath))
        {
            logFilePath = testLogFilePath;
            logDirectory = Path.GetDirectoryName(logFilePath)
                ?? AppContext.BaseDirectory;
        }
        else
        {
            logDirectory = Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.CommonApplicationData
                ),
                "MonitorWatch",
                "Agent",
                "Logs"
            );

            logFilePath = Path.Combine(
                logDirectory,
                "monitorwatch-agent-log.txt"
            );
        }
    }

    public Task LogEventAsync(string eventName)
    {
        return AppendAsync(eventName);
    }

    public Task LogMessageAsync(string message)
    {
        return AppendAsync(message);
    }

    private async Task AppendAsync(string message)
    {
        await writeLock.WaitAsync();

        try
        {
            Directory.CreateDirectory(logDirectory);

            string timestamp = DateTimeOffset.Now.ToString(
                "yyyy-MM-dd HH:mm:ss zzz"
            );

            string logEntry =
                $"[{timestamp}] {message}{Environment.NewLine}";

            await File.AppendAllTextAsync(
                logFilePath,
                logEntry
            );
        }
        finally
        {
            writeLock.Release();
        }
    }
}
