[Setup]
AppName=DeskLink
AppVersion=1.0.2
AppPublisher=DeskLink
AppId={{8E7F3B1A-2D4C-4F6E-9A8B-1C3D5E7F9A0B}
DefaultDirName={autopf}\DeskLink
DefaultGroupName=DeskLink
UninstallDisplayIcon={app}\DeskLink.exe
OutputDir=G:\desktool
OutputBaseFilename=DeskLink-Setup-1.0.2
Compression=lzma2
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
DisableProgramGroupPage=yes

[Files]
Source: "G:\desktool\DeskTool\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\DeskLink"; Filename: "{app}\DeskLink.exe"; WorkingDir: "{app}"
Name: "{group}\卸载 DeskLink"; Filename: "{uninstallexe}"
Name: "{commondesktop}\DeskLink"; Filename: "{app}\DeskLink.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\DeskLink.exe"; Description: "运行 DeskLink"; Flags: postinstall nowait skipifsilent shellexec
