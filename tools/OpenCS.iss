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
ChangesAssociations=yes

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ru.ProjectFileType=Проект OpenCS
en.ProjectFileType=OpenCS Project

[Files]
Source: "{#ReleaseDir}\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "..\gpl-3.0.txt"; DestDir: "{app}"; Flags: ignoreversion

[Registry]
Root: HKA; Subkey: "Software\Classes\.ocs"; ValueType: string; ValueName: ""; ValueData: "OpenCS.Project"; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\.ocs\OpenWithProgids"; ValueType: string; ValueName: "OpenCS.Project"; ValueData: ""; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\OpenCS.Project"; ValueType: string; ValueName: ""; ValueData: "{cm:ProjectFileType}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\OpenCS.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\Images\OpenCSDoc.ico,0"
Root: HKA; Subkey: "Software\Classes\OpenCS.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\OpenCS.exe"" ""%1"""

[Icons]
Name: "{autoprograms}\OpenCS"; Filename: "{app}\OpenCS.exe"; WorkingDir: "{app}"
