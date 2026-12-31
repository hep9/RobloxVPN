; ROshield installer (Inno Setup 6.3+). Build with build\package.ps1.
; One installer: app files, automatic prerequisites (.NET 10 Desktop Runtime, VC++ x64,
; WireGuard, WebView2) and a post-install setup assistant.
#ifndef MyAppVersion
  #define MyAppVersion "2.4.0"
#endif
#ifndef MyAppVersionInfo
  #define MyAppVersionInfo "2.4.0.0"
#endif
#ifndef MyOutputDir
  #define MyOutputDir "..\dist\release"
#endif
#define MyAppName "ROshield"
#define MyAppPublisher "ROshield"
#define MyAppExeName "Launcher\RobloxVpn.Launcher.exe"
; The display brand is ROshield. The AppId, install directory, service names and the
; VersionInfoProductName below intentionally keep the old Roblox VPN identity so that
; existing 2.5.18 installations upgrade in place and their already-installed update helper
; (which checks for "Roblox VPN" in ProductName) accepts this installer.
#define MyAppId "{{B6C8B7E2-7D0A-4A3E-9B7F-6A1C5D2E4F80}"
#define MyCompatProductName "ROshield (Roblox VPN compatible)"
#define DotnetUrl "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.exe"
#define DotnetFile "windowsdesktop-runtime-10.0.16-win-x64.exe"
#define DotnetSha "CB64D47D25E65B95D9A33ACACABC8742BF432DB2CC687E0642765566FC3A3FD3"
#define VcUrl "https://download.visualstudio.microsoft.com/download/pr/ced55bd0-7b56-4221-832d-ba87f2f40e8c/CC0FF0EB1DC3F5188AE6300FAEF32BF5BEEBA4BDD6E8E445A9184072096B713B/VC_redist.x64.exe"
#define VcFile "VC_redist.x64.exe"
#define VcSha "CC0FF0EB1DC3F5188AE6300FAEF32BF5BEEBA4BDD6E8E445A9184072096B713B"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion={#MyAppVersionInfo}
VersionInfoTextVersion={#MyAppVersion}
VersionInfoProductName={#MyCompatProductName}
DefaultDirName={autopf}\RobloxVPN
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
OutputDir={#MyOutputDir}
OutputBaseFilename=ROshield-Setup-{#MyAppVersion}
SetupIconFile=..\src\RobloxVpn.Launcher\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.19041
LicenseFile=..\LICENSE
CloseApplications=no
RestartApplications=no
SetupLogging=yes
AppComments=ROshield isolates Roblox in a dedicated Windows account with per-account WFP network isolation and a WireGuard VPN. Host internet and LAN are never blocked.

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"

[CustomMessages]
english.LaunchSetup=Open the ROshield Setup Assistant
arabic.LaunchSetup=تشغيل معالج إعداد ROshield
english.SetupShortcut=ROshield - Setup and Repair
arabic.SetupShortcut=ROshield - إعداد وإصلاح
english.DesktopIcon=Create a desktop shortcut
arabic.DesktopIcon=إنشاء اختصار على سطح المكتب
english.UninstallShortcut=Uninstall ROshield
arabic.UninstallShortcut=إزالة تثبيت ROshield

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\stage\app\Launcher\*"; DestDir: "{app}\Launcher"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\stage\app\Cli\*"; DestDir: "{app}\Cli"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\stage\app\Guard\*"; DestDir: "{app}\Guard"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\stage\app\Browser\*"; DestDir: "{app}\Browser"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\stage\app\scripts\*"; DestDir: "{app}\scripts"; Flags: ignoreversion
Source: "..\stage\app\Audio\*"; DestDir: "{app}\Audio"; Flags: ignoreversion
Source: "..\stage\app\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\stage\app\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\stage\app\USER_GUIDE.md"; DestDir: "{app}"; Flags: ignoreversion
; Prerequisites extracted only when needed (see PrepareToInstall).
Source: "..\vendor\wireguard\wireguard-amd64-1.1.1.msi"; Flags: dontcopy
Source: "..\vendor\webview2\MicrosoftEdgeWebview2Setup.exe"; Flags: dontcopy

[Dirs]
Name: "{app}\cache"; Permissions: admins-full system-full

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:SetupShortcut}"; Filename: "{app}\{#MyAppExeName}"; Parameters: "--setup"
Name: "{group}\{cm:UninstallShortcut}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--setup"; Description: "{cm:LaunchSetup}"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoLogo -NoProfile -ExecutionPolicy Bypass -File ""{app}\scripts\Uninstall-RobloxVpn.ps1"""; Flags: runhidden waituntilterminated; RunOnceId: "RobloxVpnCleanup"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\cache"
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{commonappdata}\RobloxVPN"

[Code]
function IsDotnetInstalled(): Boolean;
var
  FindRec: TFindRec;
  P: String;
begin
  Result := False;
  // {commonpf64} is required here: the 64-bit runtime lives in the 64-bit Program Files.
  P := ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*');
  if FindFirst(P, FindRec) then
  begin
    Log('IsDotnetInstalled: found ' + FindRec.Name);
    Result := True;
    FindClose(FindRec);
  end
  else
    Log('IsDotnetInstalled: no 10.x Desktop Runtime in ' + P);
end;

function NeedsDotnet(): Boolean;
begin
  Result := not IsDotnetInstalled();
end;

function VcKeyIsCurrent(const RootKey: Integer): Boolean;
var
  V: DWORD;
  Minor: DWORD;
begin
  Result := False;
  if RegQueryDWordValue(RootKey, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Installed', V) and (V = 1) and
     RegQueryDWordValue(RootKey, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Minor', Minor) and (Minor >= 30) then
    Result := True;
end;

function NeedsVc(): Boolean;
begin
  Result := not (VcKeyIsCurrent(HKLM64) or VcKeyIsCurrent(HKLM32));
end;

function IsWebView2Installed(): Boolean;
var
  Pv: String;
begin
  Result := False;
  if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Pv) and (Pv <> '') and (Pv <> '0.0.0.0') then
    Result := True
  else if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Pv) and (Pv <> '') and (Pv <> '0.0.0.0') then
    Result := True
  else if RegQueryStringValue(HKCU, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Pv) and (Pv <> '') and (Pv <> '0.0.0.0') then
    Result := True;
end;

function NeedsWebView2(): Boolean;
begin
  Result := not IsWebView2Installed();
end;

function NeedsWireGuard(): Boolean;
begin
  Result := not FileExists(ExpandConstant('{commonpf64}\WireGuard\wireguard.exe'));
end;

function QuietExec(const FileName, Params: String): Integer;
var
  ResultCode: Integer;
begin
  if Exec(FileName, Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := ResultCode
  else
    Result := -1;
end;

function InstallDownloaded(const Url, BaseName, Sha, Params: String): Boolean;
var
  ResultCode: Integer;
  Attempt: Integer;
  Downloaded: Boolean;
begin
  Result := False;
  Downloaded := False;
  for Attempt := 1 to 2 do
  begin
    if not Downloaded then
    begin
      try
        DownloadTemporaryFile(Url, BaseName, Sha, nil);
        Downloaded := True;
      except
        if Attempt = 2 then
        begin
          MsgBox('Could not download ' + BaseName + ':' + #13#10 + GetExceptionMessage, mbError, MB_OK);
          exit;
        end;
        if MsgBox('Could not download ' + BaseName + ':' + #13#10 + GetExceptionMessage + #13#10#13#10 +
                  'Check your internet connection.', mbError, MB_RETRYCANCEL) <> IDRETRY then
          exit;
      end;
    end;
  end;
  ResultCode := QuietExec(ExpandConstant('{tmp}\' + BaseName), Params);
  Result := (ResultCode = 0) or (ResultCode = 3010) or (ResultCode = 1641);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Result := '';

  if FileExists(ExpandConstant('{commonappdata}\RobloxVPN\state\session.json')) then
  begin
    if MsgBox('ROshield appears to be running a protected session (Roblox or the browser may be open).' + #13#10#13#10 +
              'Setup will stop that session and close Roblox before updating. Continue?',
              mbConfirmation, MB_YESNO) <> IDYES then
    begin
      Result := 'Installation cancelled. Close ROshield and run setup again.';
      exit;
    end;
  end;

  if NeedsVc() then
  begin
    WizardForm.StatusLabel.Caption := 'Installing Microsoft Visual C++ 2022 Redistributable (x64)...';
    if not InstallDownloaded('{#VcUrl}', '{#VcFile}', '{#VcSha}', '/install /quiet /norestart') then
    begin
      Result := 'Could not install the Microsoft Visual C++ Redistributable (x64). Install it manually from https://aka.ms/vs/17/release/vc_redist.x64.exe and run setup again.';
      exit;
    end;
  end;

  if NeedsDotnet() then
  begin
    WizardForm.StatusLabel.Caption := 'Downloading and installing .NET 10 Desktop Runtime (x64, about 60 MB)...';
    if not InstallDownloaded('{#DotnetUrl}', '{#DotnetFile}', '{#DotnetSha}', '/install /quiet /norestart') then
    begin
      Result := 'Could not install .NET 10 Desktop Runtime (x64). Install it manually from https://dotnet.microsoft.com/download/dotnet/10.0 and run setup again.';
      exit;
    end;
    Sleep(1200);
    if NeedsDotnet() then
    begin
      Result := '.NET 10 Desktop Runtime was installed but was not detected. Restart Windows and run setup again.';
      exit;
    end;
  end;

  if NeedsWireGuard() then
  begin
    WizardForm.StatusLabel.Caption := 'Installing WireGuard for Windows...';
    ExtractTemporaryFile('wireguard-amd64-1.1.1.msi');
    ResultCode := QuietExec('msiexec.exe', '/i "' + ExpandConstant('{tmp}\wireguard-amd64-1.1.1.msi') + '" /qn /norestart');
    if not ((ResultCode = 0) or (ResultCode = 3010) or (ResultCode = 1641)) or NeedsWireGuard() then
    begin
      Result := 'Could not install WireGuard for Windows (msiexec exit code ' + IntToStr(ResultCode) +
                '). Install it manually from https://www.wireguard.com/install/ and run setup again.';
      exit;
    end;
  end;

  if NeedsWebView2() then
  begin
    WizardForm.StatusLabel.Caption := 'Installing Microsoft Edge WebView2 Runtime...';
    ExtractTemporaryFile('MicrosoftEdgeWebview2Setup.exe');
    ResultCode := QuietExec(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe'), '/silent /install');
    Sleep(800);
  end;

  WizardForm.StatusLabel.Caption := 'Stopping ROshield services...';
  ResultCode := QuietExec('net.exe', 'stop RobloxVpnGuard');
  QuietExec('taskkill.exe', '/F /IM RobloxVpn.Launcher.exe');
  QuietExec('taskkill.exe', '/F /IM RobloxVpn.Cli.exe');
  QuietExec('net.exe', 'stop "WireGuardTunnel$RobloxVPN"');
  Sleep(1500);
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
  if FileExists(ExpandConstant('{commonappdata}\RobloxVPN\state\session.json')) then
    Result := MsgBox('ROshield is currently running a protected session. Uninstall will stop Roblox and remove the VPN isolation. Continue?',
                     mbConfirmation, MB_YESNO) = IDYES;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    // Upgrade path: the old guard service exists (stopped in PrepareToInstall). Start it
    // right away so protection is ready even if the user skips the setup assistant.
    // On a fresh install the service is created later by the setup assistant.
    if RegKeyExists(HKLM64, 'SYSTEM\CurrentControlSet\Services\RobloxVpnGuard') then
      QuietExec('sc.exe', 'start RobloxVpnGuard');
  end;
end;
