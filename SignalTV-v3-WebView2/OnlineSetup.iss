#define AppFiles "obj\OnlineSetup\App"
#define NetVersion "10.0.16"
#define EdgeVersion "159.0.4402.55"
#define EdgeFolder "Microsoft.WebView2.FixedVersionRuntime." + EdgeVersion + ".x64"

[Setup]
AppId=DinboxTV.Online.x64
AppName=Dinbox TV
AppVersion=1.1.10
AppVerName=Dinbox TV
AppPublisher=Dinbox TV
DefaultDirName={localappdata}\Programs\Dinbox TV
DefaultGroupName=Dinbox TV
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableWelcomePage=no
UsePreviousAppDir=no
UsePreviousTasks=yes
OutputDir=..
OutputBaseFilename=DinboxTV-OnlineSetup
SetupIconFile=Assets\Dinbox.ico
UninstallDisplayIcon={app}\DinboxTV.exe
Uninstallable=not IsPortable
CreateUninstallRegKey=not IsPortable
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
RestartApplications=no
SetupLogging=no

[Messages]
WelcomeLabel1=Install Dinbox TV
WelcomeLabel2=Watch live TV and browse the programme guide in one window.%n%nSetup downloads the video player and any missing Microsoft runtimes over HTTPS. It checks each download before installation.%n%nYour existing Dinbox TV profile and favourites will be preserved. Close Dinbox TV before installing.
FinishedLabel=Dinbox TV passed its startup and playback component checks. You can open it now or later from the Start menu. You do not need to install VLC separately.

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked; Check: not IsPortable

[Files]
Source: "{#AppFiles}\DinboxTV.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#AppFiles}\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#AppFiles}\DinboxTV.*.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#AppFiles}\runtimes\win-x64\native\WebView2Loader.dll"; DestDir: "{app}\runtimes\win-x64\native"; Flags: ignoreversion
Source: "{#AppFiles}\*.txt"; DestDir: "{app}\Licenses"; Flags: ignoreversion
Source: "Assets\WebPlayback\*.txt"; DestDir: "{app}\Licenses"; Flags: ignoreversion
Source: "OnlineSetup\*.txt"; DestDir: "{app}\Licenses"; Flags: ignoreversion
Source: "{tmp}\Player\*"; DestDir: "{app}\Player"; Excludes: "include\*,*.lib"; Flags: external recursesubdirs ignoreversion
Source: "{tmp}\Runtime\*"; DestDir: "{app}\Runtime"; Flags: external recursesubdirs ignoreversion; Check: NeedDotNet
Source: "{tmp}\Browser\*"; DestDir: "{app}\Browser"; Flags: external recursesubdirs ignoreversion; Check: NeedEdge

[Icons]
Name: "{userprograms}\Dinbox TV"; Filename: "{app}\DinboxTV.exe"; WorkingDir: "{app}"; Check: not IsPortable
Name: "{userdesktop}\Dinbox TV"; Filename: "{app}\DinboxTV.exe"; WorkingDir: "{app}"; Tasks: desktopicon; Check: not IsPortable

[Run]
Filename: "{app}\DinboxTV.exe"; Description: "Open Dinbox TV"; Flags: nowait postinstall skipifsilent; Check: not IsPortable

[Code]
var
  Downloads: TDownloadWizardPage;
  Unpacking: TOutputProgressWizardPage;
  LocalNet, LocalEdge, Prepared: Boolean;

function IsPortable: Boolean;
begin
  Result := ExpandConstant('{param:PORTABLE|0}') <> '0';
end;

function NeedDotNet: Boolean;
begin
  Result := LocalNet;
end;

function NeedEdge: Boolean;
begin
  Result := LocalEdge;
end;

procedure CheckStagedApp;
var
  Code: Integer;
  Reason: String;
begin
  { Run the packaged app with the staged runtimes before touching an existing install. }
  ExtractTemporaryFile('DinboxTV.exe');
  ExtractTemporaryFile('DinboxTV.dll');
  ExtractTemporaryFile('DinboxTV.deps.json');
  ExtractTemporaryFile('DinboxTV.runtimeconfig.json');
  ExtractTemporaryFile('Microsoft.Web.WebView2.Core.dll');
  ExtractTemporaryFile('Microsoft.Web.WebView2.Wpf.dll');
  ExtractTemporaryFile('Microsoft.Web.WebView2.WinForms.dll');
  ExtractTemporaryFile('WebView2Loader.dll');
  if not Exec(ExpandConstant('{tmp}\DinboxTV.exe'), '--check-bundle', ExpandConstant('{tmp}'),
              SW_HIDE, ewWaitUntilTerminated, Code) then
    RaiseException('Windows could not start Dinbox TV. ' + SysErrorMessage(Code) +
      ' (Windows error ' + IntToStr(Code) + ').');
  Log('Bundle check exit code ' + IntToStr(Code));
  case Code of
    0: exit;
    9: Reason := 'The sign-in screen did not open correctly.';
    10: Reason := 'The channel logos could not be loaded.';
    11: Reason := 'The included VLC player or a decoder is missing or could not start. A separate VLC installation is not required.';
    12..15: Reason := 'The Microsoft Edge WebView2 browser could not open a local test page.';
    16: Reason := 'Dinbox TV took too long to start.';
  else
    Reason := 'Dinbox TV could not start. Check the Microsoft .NET 10 Desktop Runtime for x64.';
  end;
  RaiseException(Reason + ' (Startup check ' + IntToStr(Code) + ').' + #13#10 +
    'Please run setup again or use the standalone edition. If this continues, report the check number.');
end;

function HasDesktop: Boolean;
var
  Root, V: String;
  F: TFindRec;
begin
  Result := False;
  Root := ExpandConstant('{commonpf64}\dotnet\');
  if FindFirst(Root + 'shared\Microsoft.WindowsDesktop.App\10.0.*', F) then
  try
    repeat
      V := F.Name;
      if (StrToIntDef(Copy(V, 6, Length(V)), -1) >= 16) and
         FileExists(Root + 'shared\Microsoft.WindowsDesktop.App\' + V + '\PresentationFramework.dll') and
         FileExists(Root + 'shared\Microsoft.NETCore.App\' + V + '\coreclr.dll') and
         FileExists(Root + 'host\fxr\' + V + '\hostfxr.dll') then begin
        Result := True;
        exit;
      end;
    until not FindNext(F);
  finally
    FindClose(F);
  end;
end;

function HasBrowser(Root: Integer): Boolean;
var
  Version: String;
  V, Minimum: Int64;
begin
  Result := RegQueryStringValue(Root, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version)
    and StrToVersion(Version, V) and StrToVersion('{#EdgeVersion}', Minimum)
    and (ComparePackedVersion(V, Minimum) >= 0);
end;

procedure InitializeWizard;
begin
  LocalNet := (ExpandConstant('{param:PORTABLE|0}') = '1') or (not HasDesktop);
  LocalEdge := (ExpandConstant('{param:PORTABLE|0}') = '1') or not (HasBrowser(HKLM32) or HasBrowser(HKCU));
  Downloads := CreateDownloadPage('Downloading Dinbox TV components', 'Each file is checked before it is unpacked.', nil);
  Downloads.ShowBaseNameInsteadOfUrl := True;
  Unpacking := CreateOutputProgressPage('Preparing Dinbox TV', 'Unpacking the verified files for this installation.');
end;

function UpdateReadyMemo(Space, NL, UserInfo, DirInfo, TypeInfo, Components, GroupInfo, TasksInfo: String): String;
var
  MB: Integer;
begin
  MB := 145;
  Result := DirInfo + NL + NL + 'VideoLAN player for HD and 4K playback' + NL;
  if LocalNet then begin
    MB := MB + 76;
    Result := Result + 'Microsoft .NET 10 Desktop' + NL;
  end;
  if LocalEdge then begin
    MB := MB + 438;
    Result := Result + 'Microsoft Edge WebView2' + NL;
  end;
  Result := Result + NL + 'Estimated download size is ' + IntToStr(MB) + ' MB.' + NL +
    'Allow up to 4 GB of free space during installation.' + NL + NL + TasksInfo;
end;

procedure ExtractPackage(const Tool, Args, FileName: String);
var
  Code: Integer;
begin
  if not Exec(ExpandConstant('{sys}\') + Tool, Args, ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Code)
     or (Code <> 0) or not FileExists(ExpandConstant('{tmp}\') + FileName) then
    RaiseException('Could not unpack ' + FileName + '. Check free disk space and try again.');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if Prepared then exit;
  Log(Format('Private runtimes: .NET=%d, WebView2=%d', [Ord(LocalNet), Ord(LocalEdge)]));
  Downloads.Clear;
  Downloads.Add('https://api.nuget.org/v3-flatcontainer/videolan.libvlc.windows/3.0.24/videolan.libvlc.windows.3.0.24.nupkg',
    'VideoLAN.zip', '3da3f37ee2b2b10e5c788d830a3b513658c36521ea1b0f966ed86eb69f41ef3c');
  if LocalNet then begin
    Downloads.Add('https://builds.dotnet.microsoft.com/dotnet/Runtime/{#NetVersion}/dotnet-runtime-{#NetVersion}-win-x64.zip',
      'NetRuntime.zip', 'd1259eddbd6dcbceee3ec848373bbd22dffc49961807fea1912e2da29ce61e74');
    Downloads.Add('https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/{#NetVersion}/windowsdesktop-runtime-{#NetVersion}-win-x64.zip',
      'WindowsDesktop.zip', 'a9cd791a6f2439f13042effa8ac18904910510ac923d30771b5fed16d58c3df2');
  end;
  if LocalEdge then
    Downloads.Add('https://msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/23187849-6448-4ddb-a795-f73e2e5381e5/{#EdgeFolder}.cab',
      'WebView2.cab', '959cd7b6a485455e48c4434c8a91d41d35d2f46412ab4c9a75def82320be3fe4');
  Downloads.Show;
  try
    try
      Downloads.Download;
    except
      if Downloads.AbortedByUser then Result := 'Download cancelled.'
      else Result := Downloads.LastBaseNameOrUrl + ' - ' + GetExceptionMessage + #13#10 +
        'Check your connection and try again. You can also use the standalone edition.';
      exit;
    end;
  finally
    Downloads.Hide;
  end;
  Unpacking.Show;
  try
    try
      Unpacking.SetText('Preparing the VideoLAN player...', '');
      Unpacking.SetProgress(0, 4);
      ForceDirectories(ExpandConstant('{tmp}\Player'));
      ExtractPackage('tar.exe', '-xf VideoLAN.zip -C Player --strip-components 2 build/x64', 'Player\libvlc.dll');
      Unpacking.SetProgress(1, 4);
      if LocalNet then begin
        Unpacking.SetText('Preparing .NET Desktop...', '');
        ForceDirectories(ExpandConstant('{tmp}\Runtime'));
        ExtractPackage('tar.exe', '-xf NetRuntime.zip -C Runtime', 'Runtime\host\fxr\{#NetVersion}\hostfxr.dll');
        ExtractPackage('tar.exe', '-xf WindowsDesktop.zip -C Runtime', 'Runtime\shared\Microsoft.WindowsDesktop.App\{#NetVersion}\PresentationFramework.dll');
      end;
      Unpacking.SetProgress(2, 4);
      if LocalEdge then begin
        Unpacking.SetText('Preparing Microsoft Edge WebView2...', '');
        if DirExists(ExpandConstant('{tmp}\Browser')) and
           not RenameFile(ExpandConstant('{tmp}\Browser'), ExpandConstant('{tmp}\{#EdgeFolder}')) then
          RaiseException('WebView2 is still in use. Close setup and try again.');
        ExtractPackage('expand.exe', 'WebView2.cab -F:* .', '{#EdgeFolder}\msedgewebview2.exe');
        if not RenameFile(ExpandConstant('{tmp}\{#EdgeFolder}'), ExpandConstant('{tmp}\Browser')) then
          RaiseException('Could not prepare the WebView2 browser. Please run setup again.');
      end;
      Unpacking.SetProgress(3, 4);
      Unpacking.SetText('Checking the sign-in screen, video player and browser...', '');
      CheckStagedApp;
      Unpacking.SetProgress(4, 4);
      Prepared := True;
    except
      Result := GetExceptionMessage;
    end;
  finally
    Unpacking.Hide;
  end;
end;
