namespace LabMonitorAgent;

public interface IWindowsProcessEnumerator
{
    List<WindowsProcessInfo> GetProcesses();
}