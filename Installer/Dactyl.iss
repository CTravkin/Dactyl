[Setup]
AppId=CTravkin.Dactyl
AppName=Dactyl
AppVersion={#Version}
AppPublisher=Constantine Travkin
AppPublisherURL=https://github.com/CTravkin/Dactyl
VersionInfoVersion={#Version}.{#Build}
DefaultDirName={code:Destination}
SetupArchitecture=x64
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern dynamic
SetupIconFile=..\Source\Dactyl.ico
WizardSmallImageFile={#Payload}\..\Header.png
WizardSmallImageFileDynamicDark={#Payload}\..\Header.png
WizardImageFile={#Payload}\..\Sidebar.png
WizardImageFileDynamicDark={#Payload}\..\Sidebar.png
OutputBaseFilename=Dactyl_{#Version}
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
ShowLanguageDialog=no
DisableDirPage=no
DisableProgramGroupPage=yes
DisableReadyPage=no
UsePreviousAppDir=not PortableMode
UsePreviousTasks=not PortableMode
Uninstallable=not PortableMode
CreateUninstallRegKey=not PortableMode
UninstallDisplayName=Dactyl
UninstallDisplayIcon={app}\Dactyl.exe
AppMutex=Local\CTravkin.Dactyl.Running
CloseApplications=no
RestartApplications=no
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "pt"; MessagesFile: "compiler:Languages\Portuguese.isl"
Name: "zhcn"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

#include "Messages.iss"

[Tasks]
Name: startmenu; Description: "{cm:StartMenu}"; Check: not PortableMode
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked; Check: not PortableMode

[Files]
Source: "{#Payload}\Dactyl.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\NOTICE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\..\portable.ini"; DestDir: "{app}"; Flags: onlyifdoesntexist; Check: PortableMode

[InstallDelete]
Type: files; Name: "{autoprograms}\Dactyl.lnk"; Tasks: not startmenu; Check: OwnShortcut('{autoprograms}')
Type: files; Name: "{autodesktop}\Dactyl.lnk"; Tasks: not desktopicon; Check: OwnShortcut('{autodesktop}')

[Icons]
Name: "{autoprograms}\Dactyl"; Filename: "{app}\Dactyl.exe"; WorkingDir: "{app}"; Tasks: startmenu; Check: not PortableMode
Name: "{autodesktop}\Dactyl"; Filename: "{app}\Dactyl.exe"; WorkingDir: "{app}"; Tasks: desktopicon; Check: not PortableMode

[Run]
Filename: "{app}\Dactyl.exe"; Description: "{cm:LaunchProgram,Dactyl}"; Flags: postinstall nowait skipifsilent unchecked; Check: ReadyToRun

[Code]
#include Payload + "\..\SetupCommands.iss"
const
  AppKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\CTravkin.Dactyl_is1';
var
  ModePage: TInputOptionWizardPage;
  Portable: Boolean;
  UserDestination: String;

function PortableMode: Boolean;
begin
  Result := Portable;
end;

function Destination(Param: String): String;
begin
  if Portable then Result := ExpandConstant('{sd}\Dactyl')
  else Result := ExpandConstant('{autopf}\Dactyl');
end;

function OwnShortcut(Folder: String): Boolean;
var Link: String;
    Shell, Shortcut: Variant;
begin
  Result := False;
  if Portable or not RegKeyExists(HKA, AppKey) then exit;
  Link := AddBackslash(ExpandConstant(Folder)) + 'Dactyl.lnk';
  if not FileExists(Link) then exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Shortcut := Shell.CreateShortcut(Link);
    Result := CompareText(Shortcut.TargetPath, ExpandConstant('{app}\Dactyl.exe')) = 0;
  except
    Log('Preserving shortcut with unknown target');
  end;
end;

function ReadyToRun: Boolean;
begin
  Result := IsDotNetRuntimeInstalled('Microsoft.WindowsDesktop.App', PackVersionComponents(10,0,0,0), paX64)
    and IsDotNetRuntimeInstalled('Microsoft.NETCore.App', PackVersionComponents(10,0,0,0), paX64);
end;

function HasSwitch(Name: String): Boolean;
var I: Integer;
begin
  Result := True;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then exit;
  Result := False;
end;

function InitializeSetup: Boolean;
begin
  Portable := HasSwitch('/PORTABLE');
  Result := not ((Portable and (IsAdminInstallMode or HasSwitch('/CURRENTUSER'))) or
    (HasSwitch('/ALLUSERS') and HasSwitch('/CURRENTUSER')));
  if not Result then Log('Conflicting installation modes');
end;

procedure InitializeWizard;
begin
  if WizardSilent or Portable or IsAdminInstallMode or HasSwitch('/CURRENTUSER') then exit;
  ModePage := CreateInputOptionPage(wpWelcome, SetupMessage(msgPrivilegesRequiredOverrideTitle),
    SetupMessage(msgPrivilegesRequiredOverrideInstruction), '', True, False);
  ModePage.Add(SetupMessage(msgPrivilegesRequiredOverrideAllUsers));
  ModePage.Add(SetupMessage(msgPrivilegesRequiredOverrideCurrentUser));
  ModePage.Add(CustomMessage('Portable'));
  if RegKeyExists(HKCU, AppKey) then ModePage.SelectedValueIndex := 1
  else ModePage.SelectedValueIndex := 0;
  UserDestination := WizardForm.DirEdit.Text;
end;

function MachineArguments: String;
var I, Split: Integer;
    Arg, Key, Value: String;
begin
  Result := '/ALLUSERS /LANG=' + ActiveLanguage;
  for I := 1 to ParamCount do begin
    Arg := ParamStr(I);
    if CompareText(Arg, '/LOG') = 0 then Result := Result + ' /LOG';
    Split := Pos('=', Arg);
    if Split = 0 then continue;
    Key := Uppercase(Copy(Arg, 1, Split - 1));
    if (Key <> '/DIR') and (Key <> '/TASKS') and (Key <> '/MERGETASKS') and (Key <> '/LOG') then continue;
    Value := Copy(Arg, Split + 1, Length(Arg));
    if (Value = '') or (Pos('"', Value) > 0) then continue;
    // The first wizard keeps its own log open until the elevated wizard exits.
    if Key = '/LOG' then Value := Value + '.allusers.log';
    Result := Result + ' ' + Key + '="' + Value + '"';
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var Code: Integer;
    Started: Boolean;
begin
  Result := True;
  if ModePage = nil then exit;
  if CurPageID <> ModePage.ID then exit;
  if ModePage.SelectedValueIndex = 0 then begin
    // Only this choice hands off to Inno's own administrative installation mode.
    Result := False;
    WizardForm.Hide;
    try
      Started := Exec(ExpandConstant('{srcexe}'), MachineArguments, '', SW_SHOW, ewWaitUntilTerminated, Code);
    finally
      WizardForm.Show;
    end;
    if Started then begin
      Log(Format('All-users setup exited with code %d', [Code]));
      if Code = 0 then WizardForm.Close;
    end
    else if Code <> 1223 then SuppressibleMsgBox(SysErrorMessage(Code), mbError, MB_OK, IDOK);
    exit;
  end;
  Portable := ModePage.SelectedValueIndex = 2;
  if Portable and (ExpandConstant('{param:DIR|}') = '') then WizardForm.DirEdit.Text := Destination('')
  else WizardForm.DirEdit.Text := UserDestination;
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if ModePage <> nil then
    if CurPageID = ModePage.ID then Confirm := False;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := Portable and (PageID = wpSelectTasks);
end;

function SetEnvironmentVariable(Name, Value: String): Boolean;
  external 'SetEnvironmentVariableW@kernel32.dll stdcall';

function ProtectedMachineDir: Boolean;
var Code: Integer;
    Previous: String;
begin
  Result := False;
  // Never concatenate a user-selected path into a PowerShell command.
  Previous := GetEnv('DACTYL_SETUP_TARGET');
  if not SetEnvironmentVariable('DACTYL_SETUP_TARGET', WizardDirValue) then exit;
  try
    Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoProfile -NonInteractive -Command "' + CheckMachineDir + '"', ExpandConstant('{tmp}'),
      SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
  finally
    SetEnvironmentVariable('DACTYL_SETUP_TARGET', Previous);
  end;
end;

function RegisteredUninstaller(Dir: String): Boolean;
var Command, Filename, Base: String;
    I: Integer;
begin
  Result := False;
  // Inno reserves the first free uninsNNN name. Only inspect the registered
  // executable and its matching data file, never execute the registry command.
  if not RegQueryStringValue(HKA, AppKey, 'UninstallString', Command) then exit;
  if Copy(Command, 1, 1) <> '"' then exit;
  Delete(Command, 1, 1);
  I := Pos('"', Command);
  if I = 0 then exit;
  Filename := Copy(Command, 1, I - 1);
  Base := ExtractFileName(Filename);
  if (CompareText(ExtractFilePath(Filename), Dir) <> 0) or (Length(Base) <> 12) or
     (CompareText(Copy(Base, 1, 5), 'unins') <> 0) or (CompareText(Copy(Base, 9, 4), '.exe') <> 0) then exit;
  for I := 6 to 8 do
    if (Base[I] < '0') or (Base[I] > '9') then exit;
  Result := FileExists(Filename) and FileExists(ChangeFileExt(Filename, '.dat'));
end;

function OwnDestination(Dir: String): Boolean;
var Registered: String;
    Marker: AnsiString;
begin
  Result := False;
  if Portable then begin
    if FileExists(Dir + 'Dactyl.exe') and LoadStringFromFile(Dir + 'portable.ini', Marker) then
      Result := Trim(String(Marker)) = '[Dactyl]';
    exit;
  end;
  // A stale registry path alone must not authorize replacing files in a reused folder.
  if RegQueryStringValue(HKA, AppKey, 'InstallLocation', Registered) and (Registered <> '') then
    Result := (CompareText(AddBackslash(Registered), Dir) = 0) and FileExists(Dir + 'Dactyl.exe') and
      RegisteredUninstaller(Dir);
end;

function DestinationConflict(Dir: String): Boolean;
begin
  Result := True;
  if (Portable and FileExists(Dir + 'unins000.dat')) or
     (not Portable and FileExists(Dir + 'portable.ini')) then exit;
  if OwnDestination(Dir) then begin
    Result := False;
    exit;
  end;
  Result := FileExists(Dir + 'Dactyl.exe') or FileExists(Dir + 'LICENSE') or
    FileExists(Dir + 'NOTICE') or FileExists(Dir + 'portable.ini') or
    FileExists(Dir + 'unins000.dat');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Dir, Verb: String;
  Code: Integer;
begin
  Result := '';
  if IsAdminInstallMode and not Portable and not ProtectedMachineDir then begin
    Log('Cannot confirm a protected all-users directory');
    Result := CustomMessage('UnsafeDir');
    exit;
  end;
  Dir := AddBackslash(WizardDirValue);
  if DestinationConflict(Dir) then begin
    Result := CustomMessage('Conflict');
    exit;
  end;
  if not Portable and ((IsAdminInstallMode and RegKeyExists(HKCU, AppKey)) or
      (not IsAdminInstallMode and RegKeyExists(HKLM, AppKey))) then begin
    Result := CustomMessage('Conflict');
    exit;
  end;
  if ReadyToRun then exit;
  if Portable then begin
    SuppressibleMsgBox(CustomMessage('Missing'), mbInformation, MB_OK, IDOK);
    exit;
  end;
  Result := CustomMessage('Missing') + #13#10 + 'https://dotnet.microsoft.com/download/dotnet/10.0';
  if HasSwitch('/VERYSILENT') and not IsAdmin then exit;
  if not WizardSilent then
    if MsgBox(CustomMessage('Download'), mbConfirmation, MB_YESNO) <> IDYES then exit;
  WizardForm.PreparingLabel.Caption := CustomMessage('Fetching');
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -Command "' + FetchRuntime + '"', ExpandConstant('{tmp}'),
    SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then exit;
  if IsAdmin then Verb := 'open' else Verb := 'runas';
  if not ShellExec(Verb, ExpandConstant('{tmp}\windowsdesktop-runtime-x64.exe'),
    '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, Code) then exit;
  if Code = 3010 then NeedsRestart := True;
  if ((Code = 0) or (Code = 3010)) and ReadyToRun then Result := '';
end;
