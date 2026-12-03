; StroopwafelCast for Windows: installs the app and runs it as a service (docs/windows.md).
; Built by .github/workflows/windows.yml from a win-x64 publish with ffmpeg and the notices in it:
;   iscc /DVersion=1.0.0 /DFileVersion=1.0.0 /DSource=<publish folder> /DOutput=<folder> windows\StroopwafelCast.iss
; Install: the files, then the data folder (%ProgramData%\StroopwafelCast, SYSTEM and Administrators only), a starter
; settings.json, the service (LocalSystem, delayed start, restarted when it fails), a firewall rule for private and
; domain networks, and it waits until the server answers. An upgrade stops the service first and keeps its account.
; Uninstall: stops and removes the service and the rule, and asks before deleting the data (default: keep).

#ifndef Version
  #define Version "0.0.0"
#endif
#ifndef FileVersion
  #define FileVersion "0.0.0"
#endif
#ifndef Source
  #define Source "..\publish"
#endif
#ifndef Output
  #define Output "..\dist"
#endif
#define AppExe "StroopwafelCast.Api.exe"
#define Port "8097"

[Setup]
AppId={{08CD8746-0949-4C41-BCB7-D867FCD9437D}
AppName=StroopwafelCast
AppVersion={#Version}
AppVerName=StroopwafelCast {#Version}
AppPublisher=StroopwafelCast
AppPublisherURL=https://github.com/StroopwafelCast/stroopwafelcast
AppSupportURL=https://github.com/StroopwafelCast/stroopwafelcast/blob/main/docs/install.md#windows
VersionInfoVersion={#FileVersion}
DefaultDirName={autopf}\StroopwafelCast
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
SetupIconFile=stroopwafelcast.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName=StroopwafelCast
OutputDir={#Output}
OutputBaseFilename=StroopwafelCast-{#Version}-win-x64-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 1809 / Server 2019 and later.
MinVersion=10.0.17763
PrivilegesRequired=admin
; The service is stopped and started here, not by the Restart Manager.
CloseApplications=no
RestartApplications=no

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; What an older version left that this one may not have (the web app's hashed files, other versions' notices).
Type: filesandordirs; Name: "{app}\wwwroot"
Type: filesandordirs; Name: "{app}\third-party"
Type: filesandordirs; Name: "{app}\third-party-programs"
Type: filesandordirs; Name: "{app}\ffmpeg"

[INI]
Filename: "{app}\StroopwafelCast.url"; Section: "InternetShortcut"; Key: "URL"; String: "http://localhost:{#Port}/"

[Icons]
Name: "{autoprograms}\StroopwafelCast"; Filename: "{app}\StroopwafelCast.url"; IconFilename: "{app}\{#AppExe}"

[UninstallDelete]
Type: files; Name: "{app}\StroopwafelCast.url"

[Run]
Filename: "http://localhost:{#Port}/"; Description: "Open StroopwafelCast in the browser"; Flags: postinstall shellexec nowait skipifsilent runasoriginaluser

[Code]
const
  ServiceName = 'StroopwafelCast';

function Run(const Exe, Params: String): Integer;
var
  Code: Integer;
begin
  if not Exec(Exe, Params, '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Code := -1;
  Log(Format('%s %s: %d', [Exe, Params, Code]));
  Result := Code;
end;

function Sc(const Params: String): Integer;
begin
  Result := Run(ExpandConstant('{sys}\sc.exe'), Params);
end;

function Netsh(const Params: String): Integer;
begin
  Result := Run(ExpandConstant('{sys}\netsh.exe'), 'advfirewall firewall ' + Params);
end;

function ServiceExists: Boolean;
begin
  Result := Sc('query ' + ServiceName) = 0;
end;

{ Waits until it has stopped: a recording finishes first (up to 45 s), and its ffmpeg ends with it. }
procedure StopService;
begin
  Run(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -Command "Stop-Service -Name ' + ServiceName + ' -ErrorAction SilentlyContinue"');
end;

function DataDir: String;
begin
  Result := ExpandConstant('{commonappdata}\StroopwafelCast');
end;

{ What a new install starts with: every line an example to turn on. Comments are allowed (the JSON reader skips them). }
function SettingsTemplate: String;
var
  NL: String;
begin
  NL := #13#10;
  Result :=
    '// StroopwafelCast''s settings on this computer, read when the service starts: after a change, restart it' + NL +
    '// (Services, StroopwafelCast, Restart). Remove the // in front of a line to use it. More in the install guide:' + NL +
    '// https://github.com/StroopwafelCast/stroopwafelcast/blob/main/docs/install.md#windows' + NL +
    '{' + NL +
    '  // Where it listens. The firewall rule lets StroopwafelCast in on any port.' + NL +
    '  // "Urls": "http://*:8097",' + NL +
    '  "StroopwafelCast": {' + NL +
    '    // Your own TMDB key (StroopwafelCast has one built in; empty turns TMDB off).' + NL +
    '    // "Tmdb": { "ApiKey": "your-own-key" },' + NL +
    '    // Video conversion: Auto (an NVIDIA card when it works, else the processor), Nvenc or Cpu, and how many at once.' + NL +
    '    // "Transcoding": { "Hardware": "Auto", "MaxTranscodes": 2 },' + NL +
    '  }' + NL +
    '}' + NL;
end;

function ServerAnswers: Boolean;
var
  Http: Variant;
begin
  Result := False;
  try
    Http := CreateOleObject('WinHttp.WinHttpRequest.5.1');
    Http.SetTimeouts(2000, 2000, 2000, 2000);
    Http.Open('GET', 'http://localhost:{#Port}/api/health', False);
    Http.Send('');
    Result := Http.Status = 200;
  except
    Result := False;
  end;
end;

{ So that Open in the browser finds it running (the first start migrates the database). }
procedure WaitForServer(Seconds: Integer);
var
  I: Integer;
begin
  for I := 1 to Seconds do
  begin
    if ServerAnswers then
      exit;
    Sleep(1000);
  end;
  Log('StroopwafelCast didn''t answer on port {#Port} in time');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if ServiceExists then
  begin
    WizardForm.PreparingLabel.Caption := 'Stopping StroopwafelCast...';
    StopService;
  end;
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Exe: String;
begin
  if CurStep <> ssPostInstall then
    exit;
  Exe := ExpandConstant('{app}\{#AppExe}');
  WizardForm.StatusLabel.Caption := 'Setting up the StroopwafelCast service...';

  { The data: the database and the keys hold saved passwords, so only SYSTEM and Administrators (by SID: the names
    are translated). }
  ForceDirectories(DataDir);
  Run(ExpandConstant('{sys}\icacls.exe'), '"' + DataDir + '" /inheritance:r /grant:r *S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F /Q');
  if not FileExists(DataDir + '\settings.json') then
    SaveStringToFile(DataDir + '\settings.json', SettingsTemplate, False);

  { An upgrade keeps the service and the account it runs as (someone may have chosen their own, for a NAS). }
  if ServiceExists then
    Sc('config ' + ServiceName + ' binPath= "\"' + Exe + '\""')
  else
    Sc('create ' + ServiceName + ' binPath= "\"' + Exe + '\"" start= delayed-auto DisplayName= "StroopwafelCast"');
  Sc('description ' + ServiceName + ' "StroopwafelCast media server: films, series, music, live TV and radio in the browser, on port {#Port}."');
  Sc('failure ' + ServiceName + ' reset= 86400 actions= restart/10000/restart/30000/restart/60000');

  { TCP for the web app and music apps, UDP for apps finding the server (docs/discovery.md); not on public networks. }
  Netsh('delete rule name="StroopwafelCast"');
  Netsh('add rule name="StroopwafelCast" dir=in action=allow program="' + Exe + '" enable=yes profile=private,domain');

  WizardForm.StatusLabel.Caption := 'Starting StroopwafelCast...';
  Sc('start ' + ServiceName);
  WaitForServer(90);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    StopService;
    Sc('delete ' + ServiceName);
    Netsh('delete rule name="StroopwafelCast"');
  end;
  if (CurUninstallStep = usPostUninstall) and DirExists(DataDir) then
    if SuppressibleMsgBox('Also delete StroopwafelCast''s data: the database with your libraries, users and watch history, ' +
      'its settings, images and logs?' + #13#10#13#10 + DataDir, mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      DelTree(DataDir, True, True, True);
end;
