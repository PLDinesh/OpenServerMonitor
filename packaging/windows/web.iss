[Setup]
AppName=OpenServerMonitor Web
AppVersion={#MyAppVersion}
DefaultDirName={autopf}\OpenServerMonitor\Web
OutputDir=..\..\dist\windows
OutputBaseFilename=openservermonitor-web-{#MyAppVersion}-win-x64-setup
Compression=lzma
SolidCompression=yes
PrivilegesRequired=admin

[Files]
Source: "..\..\publish\web-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Run]
Filename: "sc.exe"; Parameters: "create ""OpenServerMonitor Web"" binPath= ""{app}\openservermonitor-webapi.exe"" start= auto"; Flags: runhidden
Filename: "sc.exe"; Parameters: "start ""OpenServerMonitor Web"""; Flags: runhidden

[UninstallRun]
Filename: "sc.exe"; Parameters: "stop ""OpenServerMonitor Web"""; Flags: runhidden
Filename: "sc.exe"; Parameters: "delete ""OpenServerMonitor Web"""; Flags: runhidden
