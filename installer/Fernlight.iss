; SPDX-License-Identifier: GPL-3.0-or-later
; Built by build-installer.ps1, which passes Version, Stage and Compression.
#define Exe "Fernlight.exe"

[Setup]
AppId={{7B0C8E0F-5C0B-4E43-9E0A-2D6F1A8C9B54}
AppName=Fernlight
AppVersion={#Version}
AppVerName=Fernlight {#Version}
AppPublisher=Fernlight
AppCopyright=Free software under the GNU GPL, version 3 or later
VersionInfoVersion={#Version}
DefaultDirName={autopf}\Fernlight
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputBaseFilename=Fernlight-Setup-{#Version}
SetupIconFile=..\app\Fernlight.ico
UninstallDisplayIcon={app}\{#Exe}
UninstallDisplayName=Fernlight
WizardStyle=modern dynamic
WizardSmallImageFile=..\design\fernlight-profile.png
WizardSmallImageFileDynamicDark=..\design\fernlight-profile.png
Compression={#Compression}
SolidCompression=yes
; Fernlight is asked to close in PrepareToInstall, so that it can let go of the phone properly.
CloseApplications=no

[Tasks]
Name: firewall; Description: "Let iPhones on private networks find this PC (adds a Windows Firewall rule)"
Name: desktopicon; Description: "Put an icon on the desktop"; Flags: unchecked

[InstallDelete]
; An update may need fewer libraries than the version before it.
Type: filesandordirs; Name: "{app}\gstreamer"
Type: filesandordirs; Name: "{app}\dotnet"
Type: filesandordirs; Name: "{app}\licenses"

[Files]
Source: "{#Stage}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\Fernlight"; Filename: "{app}\{#Exe}"
Name: "{autodesktop}\Fernlight"; Filename: "{app}\{#Exe}"; Tasks: desktopicon; Check: WantsDesktopIcon

[Run]
Filename: "{app}\{#Exe}"; Parameters: "--allow-firewall"; StatusMsg: "Letting iPhones find this PC..."; Tasks: firewall; Flags: runhidden
Filename: "{app}\{#Exe}"; Description: "Start Fernlight"; Flags: postinstall nowait skipifsilent

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=all dir=in program=""{app}\{#Exe}"""; Flags: runhidden; RunOnceId: "Firewall"

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  StillRunning = 'Fernlight is still running. Close it, or choose Quit Fernlight from its icon next to the clock, then try again.';

var
  Updating: Boolean;

function InitializeSetup(): Boolean;
begin
  Updating := RegKeyExists(HKA, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7B0C8E0F-5C0B-4E43-9E0A-2D6F1A8C9B54}_is1');
  Result := True;
end;

{ An update keeps what was chosen the first time, without asking again. }
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := Updating and (PageID = wpSelectTasks);
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  if Updating then
    Result := 'Fernlight will be updated to version {#Version}.' + NewLine + 'Your settings and remembered devices stay.'
  else
    Result := MemoDirInfo + NewLine + NewLine + MemoTasksInfo;
end;

{ Doesn't bring back an icon that was deleted since. }
function WantsDesktopIcon(): Boolean;
begin
  Result := not Updating or FileExists(ExpandConstant('{autodesktop}\Fernlight.lnk'));
end;

function CloseFernlight(): Boolean;
var
  Exe: String;
  Code: Integer;
begin
  Exe := ExpandConstant('{app}\{#Exe}');
  Result := not FileExists(Exe) or (Exec(Exe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not CloseFernlight() then
    Result := StillRunning;
end;

function InitializeUninstall(): Boolean;
begin
  Result := CloseFernlight();
  if not Result then
    SuppressibleMsgBox(StillRunning, mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Command, Data: String;
begin
  if Step <> usPostUninstall then
    exit;
  if RegQueryStringValue(HKCU, RunKey, 'Fernlight', Command) and (Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(Command)) > 0) then
    RegDeleteValue(HKCU, RunKey, 'Fernlight');
  Data := ExpandConstant('{localappdata}\Fernlight');
  if DirExists(Data) and (SuppressibleMsgBox('Delete your Fernlight settings and remembered devices too?' + #13#10 +
      'Your recordings and screenshots stay either way.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
    DelTree(Data, True, True, True);
end;
