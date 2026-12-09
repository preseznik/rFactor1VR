; rFactor 1 VR installer, built by tools/package.ps1 with Inno Setup 7 (ISCC).
; Modelled on GRID Autosport VR's: the launcher and its renderer go into <game>\rFactor1VR. Game
; files are changed only by the launcher during a VR session and restored when it ends.
#ifndef Stage
  #error Stage must point to the staged rFactor1VR package folder
#endif
#ifndef PackageVersion
  #error PackageVersion must be supplied by tools/package.ps1
#endif
#ifndef ReleaseNotes
  #error ReleaseNotes must be supplied by tools/package.ps1
#endif
; Held by every rFactor1VR.exe that can change game files: the window, a session, a mod install
; (Program.RunningMutex in launcher/Program.cs).
#define RunningMutex "Local\rFactor1VR"
[Setup]
AppId={{0E9E7069-EC17-45F1-BD73-F63B1A7D92BF}
AppName=rFactor 1 VR
AppVersion={#PackageVersion}
AppVerName=rFactor 1 VR {#PackageVersion}
AppPublisher=Bohloney
DefaultDirName={code:DefaultGameDir}
AppendDefaultDirName=no
; Keep the folder choice available when upgrading an existing install.
DisableDirPage=no
DisableProgramGroupPage=yes
DirExistsWarning=no
PrivilegesRequired=admin
; Steam libraries outside Program Files can install per user without elevation (/CURRENTUSER).
PrivilegesRequiredOverridesAllowed=commandline dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
UninstallFilesDir={app}\rFactor1VR\uninstall
UninstallDisplayIcon={app}\rFactor1VR\rFactor1VR.exe
UninstallDisplayName=rFactor 1 VR
OutputDir={#Stage}\..
OutputBaseFilename=rFactor1VR-{#PackageVersion}-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
; No AppMutex: InitializeSetup checks the running mutex itself, after giving the launcher that started
; an update (/FROMLAUNCHER) time to close.
SetupLogging=yes
SetupIconFile=..\launcher\assets\logo.ico
InfoAfterFile={#ReleaseNotes}

[Messages]
WizardSelectDir=Browse rFactor Installation
SelectDirDesc=Keep the detected folder or choose a different rFactor installation.
SelectDirBrowseLabel=Click Next to use this folder, or Browse to choose another installation.
BrowseDialogTitle=Browse rFactor Installation
BrowseDialogLabel=Select the rFactor folder containing rFactor.exe.

[Files]
Source: "{#Stage}\rFactor1VR.exe"; DestDir: "{app}\rFactor1VR"; Flags: ignoreversion
Source: "{#Stage}\*"; DestDir: "{app}\rFactor1VR"; Excludes: "\rFactor1VR.exe"; Flags: ignoreversion recursesubdirs createallsubdirs

[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked

[Icons]
Name: "{autoprograms}\rFactor 1 VR"; Filename: "{app}\rFactor1VR\rFactor1VR.exe"; WorkingDir: "{app}\rFactor1VR"
Name: "{autodesktop}\rFactor 1 VR"; Filename: "{app}\rFactor1VR\rFactor1VR.exe"; WorkingDir: "{app}\rFactor1VR"; Tasks: desktopicon

[Run]
Filename: "{app}\rFactor1VR\rFactor1VR.exe"; Description: "Open rFactor 1 VR"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
var
  SuggestedGame: String;

function DefaultGameDir(Param: String): String;
begin
  if SuggestedGame <> '' then Result := SuggestedGame
  else Result := ExpandConstant('{commonpf32}\Steam\steamapps\common\rFactor');
end;

// The launcher starts Setup for an update with /FROMLAUNCHER and then closes: wait up to 15 seconds
// for it. Then, as AppMutex would, ask for rFactor 1 VR to be closed until it is, or Setup is cancelled.
function InitializeSetup(): Boolean;
var
  I: Integer;
  FromLauncher: Boolean;
begin
  Result := True;
  FromLauncher := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/FROMLAUNCHER') = 0 then FromLauncher := True;
  if FromLauncher then
    for I := 1 to 60 do
    begin
      if not CheckForMutexes('{#RunningMutex}') then break;
      Sleep(250);
    end;
  while CheckForMutexes('{#RunningMutex}') do
    if SuppressibleMsgBox('rFactor 1 VR is running. Close it, then click OK to continue, or Cancel to exit Setup.', mbError, MB_OKCANCEL, IDCANCEL) <> IDOK then
    begin
      Result := False;
      exit;
    end;
end;

procedure InitializeWizard();
var
  ResultCode, I: Integer;
  ExplicitDirectory: Boolean;
  Discovered: AnsiString;
begin
  ExplicitDirectory := False;
  for I := 1 to ParamCount do
    if CompareText(Copy(ParamStr(I), 1, 5), '/DIR=') = 0 then ExplicitDirectory := True;
  WizardForm.SelectDirLabel.Caption := 'Select the existing rFactor 1.255 folder (Steam or the 2007 release) containing rFactor.exe. No game files or saves are included.';
  ExtractTemporaryFile('rFactor1VR.exe');
  if Exec(ExpandConstant('{tmp}\rFactor1VR.exe'), '--discover "' + ExpandConstant('{tmp}\game-path.txt') + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
    if LoadStringFromFile(ExpandConstant('{tmp}\game-path.txt'), Discovered) then
    begin
      SuggestedGame := UTF8Decode(Discovered);
      if not ExplicitDirectory and (SuggestedGame <> '') and not FileExists(WizardDirValue() + '\rFactor.exe') then
        WizardForm.DirEdit.Text := SuggestedGame;
    end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  ErrorText: AnsiString;
begin
  Result := '';
  if CheckForMutexes('{#RunningMutex}') then
  begin
    Result := 'Close rFactor 1 VR (and rFactor, if a VR session is running) before installing.';
    exit;
  end;
  // Checks the rFactor build; refuses while the game runs or a VR session's files are staged.
  if not Exec(ExpandConstant('{tmp}\rFactor1VR.exe'), '--check-install --game "' + WizardDirValue() + '" --error-log "' + ExpandConstant('{tmp}\install-error.txt') + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
  begin
    Result := 'Game-folder check failed. No files were installed.';
    if LoadStringFromFile(ExpandConstant('{tmp}\install-error.txt'), ErrorText) then Result := Result + #13#10 + UTF8Decode(ErrorText);
  end;
end;

function InitializeUninstall(): Boolean;
var
  ResultCode: Integer;
  Launcher: String;
  ErrorText: AnsiString;
begin
  Result := False;
  if CheckForMutexes('{#RunningMutex}') then
  begin
    MsgBox('Close rFactor 1 VR and rFactor, and let rFactor 1 VR restore the game files, before uninstalling.', mbError, MB_OK);
    exit;
  end;
  Launcher := ExpandConstant('{app}\rFactor1VR\rFactor1VR.exe');
  if FileExists(Launcher) and (not Exec(Launcher, '--check-uninstall --game "' + ExpandConstant('{app}') + '" --error-log "' + ExpandConstant('{tmp}\uninstall-error.txt') + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0)) then
  begin
    if LoadStringFromFile(ExpandConstant('{tmp}\uninstall-error.txt'), ErrorText) then
      MsgBox(UTF8Decode(ErrorText) + #13#10 + 'rFactor 1 VR was not uninstalled. Recovery data was preserved.', mbError, MB_OK)
    else
      MsgBox('rFactor 1 VR could not confirm that the game files were restored. It was not uninstalled; recovery data was preserved.', mbError, MB_OK);
    exit;
  end;
  Result := True;
end;
