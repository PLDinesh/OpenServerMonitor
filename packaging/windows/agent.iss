[Setup]
AppName=OpenServerMonitor Agent
AppVersion={#MyAppVersion}
DefaultDirName={autopf}\OpenServerMonitor\Agent
OutputDir=..\..\dist\windows
OutputBaseFilename=openservermonitor-agent-{#MyAppVersion}-win-x64-setup
Compression=lzma
SolidCompression=yes
PrivilegesRequired=admin

[Files]
Source: "..\..\publish\agent-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Run]
Filename: "sc.exe"; Parameters: "create ""OpenServerMonitor Agent"" binPath= ""{app}\openservermonitor-agent.exe"" start= auto"; Flags: runhidden
Filename: "sc.exe"; Parameters: "start ""OpenServerMonitor Agent"""; Flags: runhidden

[UninstallRun]
Filename: "sc.exe"; Parameters: "stop ""OpenServerMonitor Agent"""; Flags: runhidden
Filename: "sc.exe"; Parameters: "delete ""OpenServerMonitor Agent"""; Flags: runhidden
