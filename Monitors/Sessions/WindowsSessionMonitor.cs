
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace LabMonitorAgent;

public sealed record WindowsSessionInfo(
    int SessionId,
    string? StationName,
    string State,
    string? Username
);

public class WindowsSessionMonitor
{

    [DllImport("kernel32.dll")]
private static extern uint WTSGetActiveConsoleSessionId();

    // Windows session states
    private enum WTS_CONNECTSTATE_CLASS
    {
        Active,
        Connected,
        ConnectQuery,
        Shadow,
        Disconnected,
        Idle,
        Listen,
        Reset,
        Down,
        Init
    }

    // Information returned by Windows about a session
    
[StructLayout(LayoutKind.Sequential)]
private struct WTS_SESSION_INFO
{
    public int SessionID;
    public IntPtr pWinStationName;
    public WTS_CONNECTSTATE_CLASS State;
}


    // Windows API: retrieves the computer's sessions
    [DllImport(
    "Wtsapi32.dll",
    SetLastError = true,
    CharSet = CharSet.Unicode
)]
    private static extern bool WTSEnumerateSessions(
        IntPtr hServer,
        int Reserved,
        int Version,
        out IntPtr ppSessionInfo,
        out int pCount
    );

    // Windows API: releases memory allocated by WTSEnumerateSessions
    [DllImport("Wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);


public List<WindowsSessionInfo> GetSessions()
{
    List<WindowsSessionInfo> sessions = [];

    IntPtr sessionInfo = IntPtr.Zero;
    int count = 0;

    bool success = WTSEnumerateSessions(
        IntPtr.Zero,
        0,
        1,
        out sessionInfo,
        out count
    );

    if (!success)
    {
        throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    try
    {
        int dataSize = Marshal.SizeOf<WTS_SESSION_INFO>();
        IntPtr current = sessionInfo;

        for (int i = 0; i < count; i++)
        {
            WTS_SESSION_INFO session =
                Marshal.PtrToStructure<WTS_SESSION_INFO>(current);

            string? username = null;

            try
            {
                username = GetSessionUsername(session.SessionID);
            }
            catch (Win32Exception)
            {
                // Keep the session even if username retrieval fails.
            }

            sessions.Add(new WindowsSessionInfo(
                session.SessionID,
                Marshal.PtrToStringUni(session.pWinStationName),
                session.State.ToString(),
                username
            ));

            current = IntPtr.Add(current, dataSize);
        }
    }
    finally
    {
        if (sessionInfo != IntPtr.Zero)
        {
            WTSFreeMemory(sessionInfo);
        }
    }

    return sessions;
}

// Windows API: retrieves a username from a Windows session
[DllImport("Wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
private static extern bool WTSQuerySessionInformation(
    IntPtr hServer,
    int sessionId,
    WTS_INFO_CLASS wtsInfoClass,
    out IntPtr ppBuffer,
    out int pBytesReturned
);


private enum WTS_INFO_CLASS
{
    WTSUserName = 5,
    WTSDomainName = 7
}


public string? GetSessionUsername(int sessionId)
{
    string? username = QuerySessionInformation(
        sessionId,
        WTS_INFO_CLASS.WTSUserName
    );

    if (string.IsNullOrWhiteSpace(username))
        return null;

    string? domain = null;

    try
    {
        domain = QuerySessionInformation(
            sessionId,
            WTS_INFO_CLASS.WTSDomainName
        );
    }
    catch (Win32Exception)
    {
        // If the domain cannot be retrieved,
        // keep the username instead.
    }

    if (string.IsNullOrWhiteSpace(domain))
        return username;

    return $"{domain}\\{username}";
}

private string? QuerySessionInformation(
    int sessionId,
    WTS_INFO_CLASS infoClass
)
{
    IntPtr buffer = IntPtr.Zero;
    int bytesReturned = 0;

    bool success = WTSQuerySessionInformation(
        IntPtr.Zero,
        sessionId,
        infoClass,
        out buffer,
        out bytesReturned
    );

    if (!success)
        throw new Win32Exception(Marshal.GetLastWin32Error());

    try
    {
        return Marshal.PtrToStringUni(buffer);
    }
    finally
    {
        if (buffer != IntPtr.Zero)
            WTSFreeMemory(buffer);
    }
}
public int? GetActiveSessionId()
{
    uint sessionId = WTSGetActiveConsoleSessionId();

    if (sessionId == 0xFFFFFFFF)
    {
        return null;
    }

    return (int)sessionId;
}

// Retrieves a username from a Windows session

public string? GetActiveUsername()
{
    uint sessionId = WTSGetActiveConsoleSessionId();

    // No session is currently attached to the physical console.
    if (sessionId == 0xFFFFFFFF)
    {
        return null;
    }

    return GetSessionUsername((int)sessionId);
}


}






