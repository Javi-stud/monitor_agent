using System.Runtime.InteropServices;

namespace LabMonitorAgent;

public sealed record WindowsProcessInfo(
    int ProcessId,
    int SessionId,
    string ProcessName
);

public sealed class WindowsProcessEnumerator : IWindowsProcessEnumerator
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(
        uint dwFlags,
        uint th32ProcessID
    );

    [DllImport(
    "kernel32.dll",
    SetLastError = true,
    CharSet = CharSet.Unicode,
    ExactSpelling = true
)]
    private static extern bool Process32FirstW(
        IntPtr hSnapshot,
        ref PROCESSENTRY32 lppe
    );

    [DllImport(
        "kernel32.dll",
        SetLastError = true,
        CharSet = CharSet.Unicode,
    ExactSpelling = true
    )]
    private static extern bool Process32NextW(
        IntPtr hSnapshot,
        ref PROCESSENTRY32 lppe
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(
        uint dwProcessId,
        out uint pSessionId
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    
public List<WindowsProcessInfo> GetProcesses()
{
    List<WindowsProcessInfo> processes = [];

    IntPtr snapshot = CreateToolhelp32Snapshot(
        TH32CS_SNAPPROCESS,
        0
    );

    if (snapshot == INVALID_HANDLE_VALUE)
    {
        throw new System.ComponentModel.Win32Exception(
            Marshal.GetLastWin32Error()
        );
    }

    try
    {
        PROCESSENTRY32 entry = new()
        {
            dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>()
        };

        if (!Process32FirstW(snapshot, ref entry))
        {
            int error = Marshal.GetLastWin32Error();

            if (error != 18)
            {
                throw new System.ComponentModel.Win32Exception(error);
            }

            return processes;
        }

        do
        {
            bool sessionFound = ProcessIdToSessionId(
    entry.th32ProcessID,
    out uint sessionId
);

if (!sessionFound)
{
    int error = Marshal.GetLastWin32Error();

    // Error 5: Access denied (protected process).
    // Error 87: Invalid parameter (process may have exited).
    // Skip these processes and continue enumeration.
    if (error != 5 && error != 87)
    {
        throw new System.ComponentModel.Win32Exception(error);
    }
}
else
{
    processes.Add(new WindowsProcessInfo(
        (int)entry.th32ProcessID,
        (int)sessionId,
        System.IO.Path.GetFileNameWithoutExtension(
            entry.szExeFile
        )
    ));
}

            entry.dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>();

        } while (Process32NextW(snapshot, ref entry));

        int lastError = Marshal.GetLastWin32Error();

        if (lastError != 18)
        {
            throw new System.ComponentModel.Win32Exception(lastError);
        }
    }
    finally
    {
        CloseHandle(snapshot);
    }

    return processes;
}

}