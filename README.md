# CLUMS Windows Monitoring Agent
## Installation and Deployment Guide

### 1. Overview

The CLUMS Windows Monitoring Agent is a background application installed on each laboratory computer.

It communicates with the CLUMS backend server through an HTTP REST API over the school's local network.

Once installed, the agent automatically:
- Starts when Windows starts.
- Registers the computer with the CLUMS backend.
- Sends heartbeat information.
- Monitors application usage and user sessions.
- Reports supported shutdown and disconnection events.
- Queues pending events when communication is temporarily unavailable.

### 2. System Requirements

Before installation, make sure the computer has:

- Windows 10 or Windows 11 (64-bit).
- Administrator access for installation.
- A working LAN connection to the CLUMS server.
- Access to the CLUMS backend at `192.168.3.32:8005`.

**Internet connection is not required.** The agent communicates with the backend through the local network.

The published self-contained agent does not require a separate .NET runtime installation.

### 3. Extract the ZIP File

1. Download the CLUMS Agent ZIP file.
2. Right-click the ZIP file.
3. Select **Extract All**.
4. Open the extracted folder.

Make sure the folder contains the published application files, including:

- `LabMonitorAgent.exe`
- `LabMonitorAgent.dll`
- Required application dependencies and configuration files, if included.

Do not run the executable yet.

### 4. Check Network Connectivity

Open PowerShell and execute:

```powershell
Test-NetConnection 192.168.3.32 -Port 8005
```

Look for:

```text
TcpTestSucceeded : True
```

If the result is `False`, check the LAN connection and whether the server is accessible.

### 5. Create the Installation Folders

Open **PowerShell as Administrator**.

Execute:

```powershell
New-Item -ItemType Directory -Force -Path "C:\Program Files\CLUMS\Agent"

New-Item -ItemType Directory -Force -Path "C:\ProgramData\CLUMS\Agent"
```

Copy the published application files from the extracted ZIP folder into:

```text
C:\Program Files\CLUMS\Agent
```

Do not put the application files inside the ProgramData folder.

### 6. Configure the Agent

Inside:

```text
C:\ProgramData\CLUMS\Agent
```

Create a file named:

```text
appsettings.json
```

Open it using Notepad and enter:

```json
{
  "Backend": {
    "BaseUrl": "http://192.168.3.32:8005",
    "AgentApiKey": "YOUR_AGENT_API_KEY"
  }
}
```

Replace `YOUR_AGENT_API_KEY` with the valid agent API key provided by the CLUMS administrator.

Save the file.

**Important:** Keep the API key private. Do not share it with unauthorized users.

### 7. Install the Windows Service

Open PowerShell as Administrator.

Execute:

```powershell
sc.exe create "CLUMS Lab Monitor Agent" binPath= "\"C:\Program Files\CLUMS\Agent\LabMonitorAgent.exe\"" start= auto obj= "NT AUTHORITY\LocalService" DisplayName= "CLUMS Lab Monitor Agent"
```

This creates the Windows Service with:

- Service name: `CLUMS Lab Monitor Agent`
- Startup type: Automatic
- Service account: LocalService
- Executable: `LabMonitorAgent.exe`

The LocalService account is used to avoid running the agent with unnecessary administrator privileges.

### 8. Start the Agent

Execute:

```powershell
Start-Service -Name "CLUMS Lab Monitor Agent"
```

Check its status:

```powershell
Get-Service -Name "CLUMS Lab Monitor Agent"
```

Expected status:

```text
Status : Running
```

The agent should now operate in the background.

### 9. Verify Agent Communication

Check the agent logs:

```powershell
Get-Content "C:\ProgramData\CLUMS\Agent\Logs\agent-log.txt" -Tail 100
```

Look for successful registration, heartbeat, and event transmission messages.

Then open the CLUMS dashboard:

```text
http://192.168.3.32:8005
```

Check whether the newly registered computer appears in the system.

### 10. Important Files and Locations

| File or Folder | Purpose |
|---|---|
| `C:\Program Files\CLUMS\Agent` | Agent application files |
| `C:\ProgramData\CLUMS\Agent\appsettings.json` | Server URL and API key |
| `C:\ProgramData\CLUMS\Agent\Logs` | Agent log files |
| `C:\ProgramData\CLUMS\Agent\pending-events.json` | Events waiting to be transmitted |
| `C:\ProgramData\CLUMS\Agent\computer-id.txt` | Persistent computer identity, if generated |

**Important:** Each laboratory computer must have its own identity and configuration.

Never copy the entire ProgramData folder from one laboratory PC to another. Doing so could cause computers to share an identity or pending event queue.

### 11. Troubleshooting

**Problem: Service fails to start**

Check:

```powershell
Get-Service "CLUMS Lab Monitor Agent"
```

Inspect the agent log:

```powershell
Get-Content "C:\ProgramData\CLUMS\Agent\Logs\agent-log.txt" -Tail 100
```

**Problem: Backend is unreachable**

Check:

```powershell
Test-NetConnection 192.168.3.32 -Port 8005
```

Make sure the computer is connected to the correct LAN.

**Problem: Invalid API key**

Check the `AgentApiKey` value in:

```text
C:\ProgramData\CLUMS\Agent\appsettings.json
```

Ask the CLUMS administrator to verify the configured key.

**Problem: Agent is not appearing on the dashboard**

Check the agent logs for registration errors and verify that the backend is running.

### 12. Updating the Agent

When a new agent version is released:

1. Download and extract the updated ZIP.
2. Open PowerShell as Administrator.
3. Stop the existing service:

```powershell
Stop-Service -Name "CLUMS Lab Monitor Agent"
```

4. Replace the application files inside:

```text
C:\Program Files\CLUMS\Agent
```

5. Preserve the existing ProgramData folder and its contents.
6. Start the service again:

```powershell
Start-Service -Name "CLUMS Lab Monitor Agent"
```

7. Verify that the service is running and check the logs.

Do not delete the existing computer identity, configuration, or pending events during an update.

### 13. Uninstalling the Agent

If the agent needs to be removed:

Stop the service:

```powershell
Stop-Service -Name "CLUMS Lab Monitor Agent"
```

Delete the Windows Service:

```powershell
sc.exe delete "CLUMS Lab Monitor Agent"
```

After confirming that the service has been removed, the application folder can be deleted:

```text
C:\Program Files\CLUMS\Agent
```

The ProgramData folder can be retained for records or removed separately when authorized.

---

## Deployment Checklist

- [ ] ZIP file downloaded and extracted.
- [ ] Network connectivity verified.
- [ ] Application files copied to Program Files.
- [ ] `appsettings.json` created.
- [ ] Correct API key configured.
- [ ] Windows Service installed.
- [ ] Windows Service started successfully.
- [ ] Agent logs checked.
- [ ] Computer appears on the CLUMS dashboard.

**Deployment Complete**

The CLUMS Windows Monitoring Agent is now installed and configured to communicate with the CLUMS backend server.
