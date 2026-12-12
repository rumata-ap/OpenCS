[Setup]
AppId=OpenCS
AppName=OpenCS
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
AppSupportURL=https://docs.opencs.propgs.ru/
DefaultDirName={localappdata}\Programs\OpenCS
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
WizardStyle=modern
SetupIconFile=..\OpenCS\Images\OpenCS.ico
UninstallDisplayIcon={app}\OpenCS.exe
OutputDir={#ReleaseDir}
OutputBaseFilename=OpenCS-{#AppVersion}-win-x64-Setup
Compression=lzma2/normal
SolidCompression=yes

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#ReleaseDir}\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "..\gpl-3.0.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\OpenCS"; Filename: "{app}\OpenCS.exe"; WorkingDir: "{app}"
