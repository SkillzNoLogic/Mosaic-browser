; Mosaic for Windows: the installer (Inno Setup 6.3 or later).
;
; One installer per architecture, built from a published folder by
; windows\scripts\release\installer.ps1:
;
;   ISCC.exe /DAppVersion=0.3.1 /DArch=x64 /DSourceDir=<publish\win-x64> /DOutputDir=<folder> Mosaic.iss
;
; Installs for the current user only, into %LOCALAPPDATA%\Programs\Mosaic, with no
; administrator prompt. That folder is the user's own, which is what lets Mosaic's built-in
; updater (Settings > About & Updates) replace it later; the updater carries the uninstaller
; files (unins000.*) into each new version. Uninstalling removes the app, its shortcuts and the
; default-browser registration Mosaic may have written, and asks before deleting the user's data.

#ifndef AppVersion
  #error Pass /DAppVersion=<version>, the same as windows\Directory.Build.props
#endif
#ifndef Arch
  #error Pass /DArch=x64 or /DArch=arm64
#endif
#ifndef SourceDir
  #error Pass /DSourceDir=<the published folder that holds Mosaic.exe>
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

#define AppName "Mosaic"
#define AppExe "Mosaic.exe"
#define RepoUrl "https://github.com/SkillzNoLogic/Mosaic-browser"

[Setup]
; Never change AppId: it is how a newer installer finds and upgrades an installed Mosaic.
AppId={{9E9A8343-6338-443D-820C-F31392F976DA}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
AppCopyright=Copyright (C) 2026 Mosaic contributors. GNU GPL v3 or later.
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup

PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
; A fixed folder: the uninstaller deletes it whole (the updater may have added files), so it
; must never be a folder the user picked for something else.
DisableDirPage=yes
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableReadyPage=yes
UsedUserAreasWarning=no

#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
; Windows 10 version 1809, the Windows App SDK's minimum.
MinVersion=10.0.17763

; Mosaic (and its WebView2 and Firefox child processes) must not be running while files change.
CloseApplications=force
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no
SetupMutex=MosaicSetup

OutputDir={#OutputDir}
OutputBaseFilename=Mosaic-{#AppVersion}-windows-{#Arch}-setup
SetupIconFile=..\src\Mosaic.App\Assets\Mosaic.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Files of an older version that this one no longer ships (the uninstaller files are kept).
Type: filesandordirs; Name: "{app}\Resources"
Type: filesandordirs; Name: "{app}\Assets"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Everything in the install folder, including files a later version added through the updater.
Type: filesandordirs; Name: "{app}"

[Code]
const
  BrowserExtensions = '.htm,.html,.shtml,.xht,.xhtml,.pdf,.svg,.webp';

function RegistrationPointsHere(): Boolean;
var
  Command: String;
begin
  // Remove the default-browser registration only if it is this copy's (or is incomplete).
  if not RegQueryStringValue(HKCU, 'Software\Classes\MosaicURL\shell\open\command', '', Command) then
    Result := True
  else
    Result := Pos(Lowercase(ExpandConstant('{app}\{#AppExe}')), Lowercase(Command)) > 0;
end;

procedure RemoveBrowserRegistration();
var
  Rest, Extension: String;
  Comma: Integer;
begin
  // What Mosaic's Settings > General > "Make Mosaic the default browser" writes
  // (Mosaic.Core.WindowsIntegration.DefaultBrowserRegistration), all under HKCU.
  if not RegistrationPointsHere() then Exit;
  RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Clients\StartMenuInternet\Mosaic');
  RegDeleteValue(HKCU, 'Software\RegisteredApplications', 'Mosaic');
  RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\MosaicHTML');
  RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\MosaicURL');
  Rest := BrowserExtensions;
  while Rest <> '' do
  begin
    Comma := Pos(',', Rest);
    if Comma = 0 then
    begin
      Extension := Rest;
      Rest := '';
    end
    else
    begin
      Extension := Copy(Rest, 1, Comma - 1);
      Delete(Rest, 1, Comma);
    end;
    RegDeleteValue(HKCU, 'Software\Classes\' + Extension + '\OpenWithProgids', 'MosaicHTML');
  end;
  // The notification identity (Features/System/LegacyToasts.cs).
  RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\AppUserModelId\Mosaic.Browser');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataFolder: String;
begin
  if CurUninstallStep = usUninstall then
    RemoveBrowserRegistration();
  if CurUninstallStep = usPostUninstall then
  begin
    DataFolder := ExpandConstant('{localappdata}\Mosaic');
    if DirExists(DataFolder) and not UninstallSilent() then
      if MsgBox('Also delete your Mosaic data?' + #13#10#13#10 +
                'This removes your bookmarks, history, saved passwords, sessions, settings and the ' +
                'Firefox engine Mosaic downloaded (' + DataFolder + '). Choose No to keep them for a later install.',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataFolder, True, True, True);
  end;
end;
