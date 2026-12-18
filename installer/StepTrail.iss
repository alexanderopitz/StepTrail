; ---------------------------------------------------------------------------
; StepTrail – Inno Setup script
; Installs per user (no administrator rights) to
;   %LOCALAPPDATA%\Programs\StepTrail
; and associates .stepguide files (for the current user only).
;
; Build: ..\installer\build-installer.ps1 (publishes the app and calls ISCC)
; ---------------------------------------------------------------------------

#ifndef AppVersion
  #define AppVersion "1.0.1"
#endif
#ifndef PublishDir
  #define PublishDir "publish"
#endif

#define AppName      "StepTrail"
#define AppExe       "StepTrail.exe"
#define ProgId       "StepTrail.Guide"

[Setup]
AppId={{6F3B2A51-0C4E-4E39-9C7B-3D2B8E1F5A10}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Alexander Opitz
AppPublisherURL=https://github.com/alexanderopitz/StepTrail
AppSupportURL=https://github.com/alexanderopitz/StepTrail/issues
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; No admin rights: {autopf} becomes %LOCALAPPDATA%\Programs, the registry becomes HKCU
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=output
OutputBaseFilename={#AppName}-Setup-{#AppVersion}
SetupIconFile=..\StepTrail\Assets\StepTrail.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Is StepTrail still running? Then setup asks to close it (same name as SingleInstance.MutexName).
AppMutex=StepTrail.SingleInstance
CloseApplications=yes
ChangesAssociations=yes
; Setup language follows the Windows language; English is the default.
ShowLanguageDialog=auto

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[CustomMessages]
en.AssociationTask=Open .stepguide files with StepTrail
en.AssociationGroup=File association:
en.GuideFileType=StepTrail guide
de.AssociationTask=.stepguide-Dateien mit StepTrail öffnen
de.AssociationGroup=Dateizuordnung:
de.GuideFileType=StepTrail-Anleitung

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "association"; Description: "{cm:AssociationTask}"; GroupDescription: "{cm:AssociationGroup}"

[Files]
Source: "{#PublishDir}\*"; Excludes: "*.pdb"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; HKA = HKCU when installing without admin rights
Root: HKA; Subkey: "Software\Classes\.stepguide"; ValueType: string; ValueName: ""; ValueData: "{#ProgId}"; Flags: uninsdeletevalue; Tasks: association
Root: HKA; Subkey: "Software\Classes\.stepguide\OpenWithProgids"; ValueType: string; ValueName: "{#ProgId}"; ValueData: ""; Flags: uninsdeletevalue; Tasks: association
Root: HKA; Subkey: "Software\Classes\{#ProgId}"; ValueType: string; ValueName: ""; ValueData: "{cm:GuideFileType}"; Flags: uninsdeletekey; Tasks: association
Root: HKA; Subkey: "Software\Classes\{#ProgId}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: association
Root: HKA; Subkey: "Software\Classes\{#ProgId}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: association

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Update from within the app (silent, /STEPTRAILUPDATE): start StepTrail again automatically afterwards
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: IsAppUpdate

[UninstallDelete]
; Only temporary working copies of opened .stepguide files. Recordings (Documents\StepTrail),
; settings (%APPDATA%\StepTrail) and the log are deliberately kept.
Type: filesandordirs; Name: "{localappdata}\StepTrail\Packages"

[Code]
{ Started by StepTrail itself (updater)? Then install silently and restart the app afterwards. }
function IsAppUpdate: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/STEPTRAILUPDATE') = 0 then
      Result := True;
end;

{ The updater starts setup and closes StepTrail right after. Wait up to 30 s until the app has really
  exited – otherwise the AppMutex check would abort setup in silent mode. }
function InitializeSetup: Boolean;
var
  Waited: Integer;
begin
  if IsAppUpdate then
  begin
    Waited := 0;
    while CheckForMutexes('StepTrail.SingleInstance') and (Waited < 30000) do
    begin
      Sleep(250);
      Waited := Waited + 250;
    end;
  end;
  Result := True;
end;
