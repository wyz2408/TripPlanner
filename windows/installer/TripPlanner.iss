#ifndef PublishDir
  #error PublishDir must point to a clean Release publish directory
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif
#define AppName "旅行规划"
#define AppVersion "1.0.0"
#define ProgId "TripPlanner.Native.Project"

[Setup]
AppId={{0D793D33-EBF4-4EC9-AD11-A585B8900FF8}
AppName={#AppName}
AppVersion={#AppVersion}
VersionInfoVersion=1.0.0.0
DefaultDirName={localappdata}\Programs\TripPlanner
DefaultGroupName={#AppName}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=TripPlanner-1.0.0-win-x64-Setup
SetupIconFile=..\src\Trip.WinUI\Assets\icon.ico
UninstallDisplayIcon={app}\TripPlanner.WinUI.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
ChangesAssociations=yes
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
ShowLanguageDialog=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式："

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "data\*,projects\*,*.trip,*.trippack,*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\TripPlanner.WinUI.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\TripPlanner.WinUI.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Classes\.trip"; ValueType: string; ValueName: ""; ValueData: "{#ProgId}"; Flags: createvalueifdoesntexist
Root: HKCU; Subkey: "Software\Classes\.trip\OpenWithProgids"; ValueType: string; ValueName: "{#ProgId}"; ValueData: ""; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\{#ProgId}"; ValueType: string; ValueName: ""; ValueData: "旅行规划项目"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\{#ProgId}\DefaultIcon"; ValueType: string; ValueData: "{app}\Assets\project.ico"
Root: HKCU; Subkey: "Software\Classes\{#ProgId}\shell\open\command"; ValueType: string; ValueData: """{app}\TripPlanner.WinUI.exe"" ""%1"""
Root: HKCU; Subkey: "Software\TripPlanner\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#AppName}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\TripPlanner\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "查看和编辑离线旅行行程"
Root: HKCU; Subkey: "Software\TripPlanner\Capabilities\FileAssociations"; ValueType: string; ValueName: ".trip"; ValueData: "{#ProgId}"
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "TripPlanner"; ValueData: "Software\TripPlanner\Capabilities"; Flags: uninsdeletevalue

; No startup tasks, Run keys, services, or scheduled tasks are registered.
; User-created data/ and projects/ are not installer-owned and survive uninstall.
[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  CurrentAssociation: String;
begin
  if CurUninstallStep = usUninstall then
    if RegQueryStringValue(HKCU, 'Software\Classes\.trip', '', CurrentAssociation) then
      if CurrentAssociation = '{#ProgId}' then
      begin
        RegDeleteValue(HKCU, 'Software\Classes\.trip', '');
        RegDeleteKeyIfEmpty(HKCU, 'Software\Classes\.trip');
      end;
end;
