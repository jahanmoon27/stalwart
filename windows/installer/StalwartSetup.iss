; StalwartSetup.exe: one installer for the Stalwart mail server + Stalwart Control.
; Built by .github/workflows/windows-build.yml:
;   ISCC /DAppVersion=1.2.4 /DStageDir=...\stage /DOutDir=...\dist StalwartSetup.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef StageDir
  #define StageDir "..\..\stage"
#endif
#ifndef OutDir
  #define OutDir "..\..\dist"
#endif

[Setup]
AppId={{6B0E3B7A-5C1E-4F7B-9D2A-57A1C0A7E001}
AppName=Stalwart Mail Server
AppVersion={#AppVersion}
AppVerName=Stalwart Mail Server {#AppVersion}
AppPublisher=Unofficial Windows build of Stalwart
AppPublisherURL=https://stalw.art
DefaultDirName={autopf}\Stalwart
DefaultGroupName=Stalwart
DisableProgramGroupPage=yes
OutputDir={#OutDir}
OutputBaseFilename=StalwartSetup
SetupIconFile={#StageDir}\app.ico
UninstallDisplayIcon={app}\StalwartControl.exe
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
MinVersion=10.0.17763
WizardStyle=modern
CloseApplications=no
LicenseFile={#StageDir}\LICENSE.txt

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
Source: "{#StageDir}\bin\stalwart.exe"; DestDir: "{app}\bin"; Flags: ignoreversion
Source: "{#StageDir}\service\StalwartService.exe"; DestDir: "{app}\service"; Flags: ignoreversion
Source: "{#StageDir}\scripts\*"; DestDir: "{app}\scripts"; Flags: ignoreversion recursesubdirs
Source: "{#StageDir}\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "{#StageDir}\app.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\LICENSES\*"; DestDir: "{app}\LICENSES"; Flags: ignoreversion
Source: "{#StageDir}\redist\vc_redist.x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsVCRedist

[Registry]
Root: HKLM64; Subkey: "SOFTWARE\StalwartWin"; ValueType: string; ValueName: "InstallDir"; ValueData: "{app}"; Flags: uninsdeletekey
Root: HKLM64; Subkey: "SOFTWARE\StalwartWin"; ValueType: string; ValueName: "DataDir"; ValueData: "{code:GetDataDir}"
Root: HKLM64; Subkey: "SOFTWARE\StalwartWin"; ValueType: string; ValueName: "BackupDir"; ValueData: "{code:GetBackupDir}"
Root: HKLM64; Subkey: "SOFTWARE\StalwartWin"; ValueType: dword; ValueName: "BackupKeep"; ValueData: "7"; Flags: createvalueifdoesntexist
Root: HKLM64; Subkey: "SOFTWARE\StalwartWin"; ValueType: string; ValueName: "LocalHost"; ValueData: "mail.local"; Flags: createvalueifdoesntexist
Root: HKLM64; Subkey: "SOFTWARE\StalwartWin"; ValueType: dword; ValueName: "AdminPort"; ValueData: "8080"; Flags: createvalueifdoesntexist
Root: HKLM64; Subkey: "SOFTWARE\StalwartWin"; ValueType: string; ValueName: "Version"; ValueData: "{#AppVersion}"

[Icons]
Name: "{group}\Stalwart Control"; Filename: "{app}\StalwartControl.exe"; IconFilename: "{app}\app.ico"
Name: "{group}\Uninstall Stalwart"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Stalwart Control"; Filename: "{app}\StalwartControl.exe"; IconFilename: "{app}\app.ico"; Tasks: desktopicon

[Run]
Filename: "{tmp}\vc_redist.x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "Installing Microsoft Visual C++ runtime..."; Flags: waituntilterminated; Check: NeedsVCRedist
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\scripts\setup.ps1"" -Mode Install -InstallDir ""{app}"" -DataDir ""{code:GetDataDir}"" -BackupDir ""{code:GetBackupDir}"""; StatusMsg: "Setting up the Stalwart service..."; Flags: runhidden waituntilterminated
Filename: "{app}\StalwartControl.exe"; Parameters: "--show --first-run"; Description: "Open Stalwart Control"; Flags: postinstall nowait skipifsilent

[Code]
var
  FolderPage: TInputDirWizardPage;

function RegDefault(const Name, Fallback: String): String;
begin
  if not RegQueryStringValue(HKLM64, 'SOFTWARE\StalwartWin', Name, Result) then
    Result := Fallback;
end;

procedure InitializeWizard;
begin
  FolderPage := CreateInputDirPage(wpSelectDir,
    'Choose where your mail is stored',
    'All mail, accounts and settings are kept in the data folder.',
    'Pick a data folder for your mail and a backup folder (another drive is safest for backups). ' +
    'You can change both later in Stalwart Control.',
    False, '');
  FolderPage.Add('Mail data folder:');
  FolderPage.Add('Backup folder:');
  FolderPage.Values[0] := RegDefault('DataDir', ExpandConstant('{commonappdata}\Stalwart\data'));
  FolderPage.Values[1] := RegDefault('BackupDir', ExpandConstant('{commonappdata}\Stalwart\backups'));
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = FolderPage.ID) and (CompareText(FolderPage.Values[0], FolderPage.Values[1]) = 0) then
  begin
    MsgBox('The backup folder must be different from the data folder.', mbError, MB_OK);
    Result := False;
  end;
end;

function GetDataDir(Param: String): String;
begin
  Result := FolderPage.Values[0];
end;

function GetBackupDir(Param: String): String;
begin
  Result := FolderPage.Values[1];
end;

function NeedsVCRedist: Boolean;
var
  Installed, Bld: Cardinal;
begin
  Result := True;
  if RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Installed', Installed) and
     RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Bld', Bld) then
    Result := not ((Installed = 1) and (Bld >= 33810));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  { Upgrade: stop the app and service so files can be replaced. }
  Exec('taskkill.exe', '/F /IM StalwartControl.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec('net.exe', 'stop Stalwart', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  DataDir, Extra: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    DataDir := RegDefault('DataDir', '');
    Extra := '';
    if (DataDir <> '') and DirExists(DataDir) and
       (MsgBox('Also delete ALL mail data in:' + #13#10 + DataDir + #13#10#13#10 +
               'Choose No to keep your mail (recommended). Backups are never deleted.',
               mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) then
      Extra := ' -RemoveData';
    Exec('powershell.exe',
      '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\scripts\setup.ps1') +
      '" -Mode Uninstall -InstallDir "' + ExpandConstant('{app}') + '" -DataDir "' + DataDir + '"' + Extra,
      '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
end;
