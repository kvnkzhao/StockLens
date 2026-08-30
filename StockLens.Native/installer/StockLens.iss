#ifndef SourceDir
  #define SourceDir "..\artifacts\portable\StockLens"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

[Setup]
AppId={{754EEB5F-F991-4DB4-9D30-C731EA940C21}
AppName=StockLens
AppVersion=1.0.0
AppPublisher=StockLens Personal Project
DefaultDirName={localappdata}\Programs\StockLens
DefaultGroupName=StockLens
UninstallDisplayName=StockLens
OutputDir={#OutputDir}
OutputBaseFilename=StockLens-Setup-1.0.0-win-x64
Compression=lzma2/ultra64
SolidCompression=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
DisableProgramGroupPage=yes
CloseApplications=yes
RestartApplications=no
SetupLogging=yes

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\StockLens"; Filename: "{app}\StockLens.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\StockLens"; Filename: "{app}\StockLens.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: checkedonce

[Run]
Filename: "{app}\StockLens.exe"; Description: "Launch StockLens"; Flags: nowait postinstall skipifsilent
