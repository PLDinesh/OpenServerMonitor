[Setup]
AppName=OpenServerMonitor Manager
AppVersion={#MyAppVersion}
DefaultDirName={autopf}\OpenServerMonitor\Manager
OutputDir=..\..\dist\windows
OutputBaseFilename=openservermonitor-manager-{#MyAppVersion}-win-x64-setup
Compression=lzma
SolidCompression=yes
PrivilegesRequired=admin

[Files]
Source: "..\..\publish\manager-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Run]
Filename: "sc.exe"; Parameters: "create ""OpenServerMonitor Manager"" binPath= ""{app}\openservermonitor-manager.exe"" start= auto"; Flags: runhidden
Filename: "sc.exe"; Parameters: "start ""OpenServerMonitor Manager"""; Flags: runhidden

[UninstallRun]
Filename: "sc.exe"; Parameters: "stop ""OpenServerMonitor Manager"""; Flags: runhidden
Filename: "sc.exe"; Parameters: "delete ""OpenServerMonitor Manager"""; Flags: runhidden
