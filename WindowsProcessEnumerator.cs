using System.Management;

namespace LabMonitorAgent;

public sealed record WindowsProcessInfo(
    int ProcessId,
    int SessionId,
    string ProcessName
);

public sealed class WindowsProcessEnumerator : IWindowsProcessEnumerator
{
    public List<WindowsProcessInfo> GetProcesses()
    {
        List<WindowsProcessInfo> processes = [];

        using ManagementObjectSearcher searcher = new(
            "SELECT ProcessId, Name, SessionId FROM Win32_Process"
        );

        using ManagementObjectCollection results = searcher.Get();

        foreach (ManagementObject process in results)
        {
            using (process)
            {
                object? processIdValue = process["ProcessId"];
                object? sessionIdValue = process["SessionId"];
                string? executableName = process["Name"] as string;

                if (processIdValue == null ||
                    sessionIdValue == null ||
                    string.IsNullOrWhiteSpace(executableName))
                {
                    continue;
                }

                processes.Add(new WindowsProcessInfo(
                    Convert.ToInt32(processIdValue),
                    Convert.ToInt32(sessionIdValue),
                    Path.GetFileNameWithoutExtension(executableName)
                ));
            }
        }

        return processes;
    }
}