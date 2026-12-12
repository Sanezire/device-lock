; Installer for Iraac's Lock. Built by GitHub Actions:
;   ISCC.exe /DAppVersion=1.2.0 /DSource=..\..\publish IraacsLock.iss
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef Source
  #define Source "..\..\publish"
#endif

[Setup]
AppId={{6F1C2A9E-3B7D-4C55-9E21-8A4D0B7F2E13}
AppName=Iraac's Lock
AppVersion={#AppVersion}
AppVerName=Iraac's Lock {#AppVersion}
AppPublisher=Sanezire
DefaultDirName={autopf}\Iraac's Lock
DefaultGroupName=Iraac's Lock
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\..\dist
OutputBaseFilename=IraacsLock-Setup-{#AppVersion}
SetupIconFile=..\src\RemoteLock.App\Assets\app.ico
UninstallDisplayIcon={app}\RemoteLock.exe
UninstallDisplayName=Iraac's Lock
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=no
; The startup entry is per user on purpose: the app's own setting turns the same entry on and off.
UsedUserAreasWarning=no

[Tasks]
Name: startup; Description: "Start Iraac's Lock when I sign in to Windows"

[Files]
Source: "{#Source}\RemoteLock.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Iraac's Lock"; Filename: "{app}\RemoteLock.exe"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "RemoteLock"; \
  ValueData: """{app}\RemoteLock.exe"" --background"; Tasks: startup; Flags: uninsdeletevalue

[Run]
; Phones on the home Wi-Fi (private networks) and over Tailscale (any network, Tailscale addresses only).
; Each rule is removed first so reinstalling never leaves duplicates.
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Iraac's Lock (private networks)"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Iraac's Lock (Tailscale)"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""Iraac's Lock (private networks)"" dir=in action=allow program=""{app}\RemoteLock.exe"" profile=private enable=yes"; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""Iraac's Lock (Tailscale)"" dir=in action=allow program=""{app}\RemoteLock.exe"" profile=any remoteip=100.64.0.0/10,fd7a:115c:a1e0::/48 enable=yes"; Flags: runhidden
Filename: "{app}\RemoteLock.exe"; Description: "Open Iraac's Lock now"; Flags: postinstall nowait skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Iraac's Lock (private networks)"""; Flags: runhidden; RunOnceId: "FirewallPrivate"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Iraac's Lock (Tailscale)"""; Flags: runhidden; RunOnceId: "FirewallTailscale"

[Code]
procedure StopApp();
var
  Code: Integer;
begin
  { The tray app asks for the password to quit, so the installer ends it directly. }
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM RemoteLock.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopApp();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopApp();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  Data := ExpandConstant('{localappdata}\RemoteLock');
  if not DirExists(Data) then Exit;
  { Kept unless chosen: a reinstall then keeps the password, paired phones and history. }
  if SuppressibleMsgBox('Also delete your Iraac''s Lock settings, password, paired phones and activity history?' + #13#10#13#10 +
       'Choose No to keep them for a later reinstall.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
    DelTree(Data, True, True, True);
end;
