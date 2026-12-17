; ---------------------------------------------------------------------------
; StepTrail – Inno-Setup-Skript
; Installiert pro Benutzer (keine Administratorrechte) nach
;   %LOCALAPPDATA%\Programs\StepTrail
; und verknüpft .stepguide-Dateien (nur für den aktuellen Benutzer).
;
; Bauen: ..\installer\build-installer.ps1 (veröffentlicht die App und ruft ISCC auf)
; ---------------------------------------------------------------------------

#ifndef AppVersion
  #define AppVersion "1.0.0"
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
AppPublisher={#AppName}
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Keine Adminrechte: {autopf} wird zu %LOCALAPPDATA%\Programs, Registry zu HKCU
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
; Läuft StepTrail noch? Dann bittet das Setup, es zu schließen (gleicher Name wie SingleInstance.MutexName).
AppMutex=StepTrail.SingleInstance
CloseApplications=yes
ChangesAssociations=yes

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "association"; Description: ".stepguide-Dateien mit StepTrail öffnen"; GroupDescription: "Dateizuordnung:"

[Files]
Source: "{#PublishDir}\*"; Excludes: "*.pdb"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; HKA = HKCU bei Installation ohne Adminrechte
Root: HKA; Subkey: "Software\Classes\.stepguide"; ValueType: string; ValueName: ""; ValueData: "{#ProgId}"; Flags: uninsdeletevalue; Tasks: association
Root: HKA; Subkey: "Software\Classes\.stepguide\OpenWithProgids"; ValueType: string; ValueName: "{#ProgId}"; ValueData: ""; Flags: uninsdeletevalue; Tasks: association
Root: HKA; Subkey: "Software\Classes\{#ProgId}"; ValueType: string; ValueName: ""; ValueData: "StepTrail-Anleitung"; Flags: uninsdeletekey; Tasks: association
Root: HKA; Subkey: "Software\Classes\{#ProgId}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: association
Root: HKA; Subkey: "Software\Classes\{#ProgId}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: association

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Update aus der App heraus (still, /STEPTRAILUPDATE): StepTrail danach automatisch wieder starten
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: IsAppUpdate

[UninstallDelete]
; Nur temporäre Arbeitskopien geöffneter .stepguide-Dateien. Aufnahmen (Dokumente\StepTrail),
; Einstellungen (%APPDATA%\StepTrail) und Protokoll bleiben bewusst erhalten.
Type: filesandordirs; Name: "{localappdata}\StepTrail\Packages"

[Code]
{ Von StepTrail selbst gestartet (Updater)? Dann still installieren und die App danach neu starten. }
function IsAppUpdate: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/STEPTRAILUPDATE') = 0 then
      Result := True;
end;

{ Der Updater startet das Setup und beendet StepTrail direkt danach. Bis zu 30 s warten, bis die App
  wirklich zu ist – sonst würde die AppMutex-Prüfung im stillen Modus das Setup abbrechen. }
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
