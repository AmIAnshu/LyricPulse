#ifndef ReleaseVersion
  #error ReleaseVersion is required. Pass /DReleaseVersion=MAJOR.MINOR.PATCH to ISCC.
#endif

#define AppExe "LyricPulse.App.exe"
#define PublishDir "..\publish"
#define ArtifactName "LyricPulse-v" + ReleaseVersion + "-win-x64"
#define PayloadDir PublishDir + "\" + ArtifactName + "-portable"
#define PayloadExists(FileName) FileExists(AddBackslash(SourcePath) + PayloadDir + "\" + FileName)

#if !PayloadExists(AppExe) || !PayloadExists("LyricPulse.App.runtimeconfig.json")
  #error Publish the win-x64 application before building setup.
#endif

#if PayloadExists("hostfxr.dll") || PayloadExists("hostpolicy.dll") || PayloadExists("coreclr.dll")
  #if !PayloadExists("hostfxr.dll") || !PayloadExists("hostpolicy.dll") || !PayloadExists("coreclr.dll")
    #error The bundled .NET runtime is incomplete. Publish the application again before building setup.
  #endif
  #define RuntimeBundled 1
#else
  #define RuntimeBundled 0
#endif

[Setup]
AppId=LyricPulse.Desktop
AppName=LyricPulse
AppVersion={#ReleaseVersion}
VersionInfoVersion={#ReleaseVersion}.0
AppPublisher=LyricPulse Contributors
AppPublisherURL=https://github.com/AmIAnshu/LyricPulse
DefaultDirName={localappdata}\Programs\LyricPulse
UninstallDisplayIcon={app}\{#AppExe}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
AppMutex=Local\LyricPulse.SingleInstance
RestartApplications=no
OutputDir={#PublishDir}
OutputBaseFilename={#ArtifactName}-setup
SetupIconFile=..\src\LyricPulse.App\Assets\LyricPulse.ico
SolidCompression=yes
WizardStyle=modern dynamic

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\LyricPulse"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"

[Code]
const
  DotNetX64RegistryKey = 'SOFTWARE\dotnet\Setup\InstalledVersions\x64';
  DotNetDownloadUrl = 'https://dotnet.microsoft.com/en-us/download/dotnet/10.0';

function HasDotNet10At(const Root: String): Boolean;
var
  RuntimeFolder: String;
  VersionFolder: TFindRec;
begin
  Result := False;
  if Root = '' then
    Exit;

  RuntimeFolder := AddBackslash(Root) + 'shared\Microsoft.NETCore.App\';
  if FindFirst(RuntimeFolder + '10.0.*', VersionFolder) then
  begin
    try
      repeat
        if (StrToIntDef(Copy(VersionFolder.Name, 6, Length(VersionFolder.Name)), -1) >= 0) and
           FileExists(RuntimeFolder + VersionFolder.Name + '\coreclr.dll') then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(VersionFolder);
    finally
      FindClose(VersionFolder);
    end;
  end;
end;

function HasDotNet10X64: Boolean;
var
  InstallLocation: String;
begin
  InstallLocation := GetEnv('DOTNET_ROOT_X64');
  if InstallLocation = '' then
    InstallLocation := GetEnv('DOTNET_ROOT');
  if InstallLocation = '' then
    RegQueryStringValue(HKLM64, DotNetX64RegistryKey, 'InstallLocation', InstallLocation);
  if InstallLocation = '' then
  begin
    InstallLocation := ExpandConstant('{commonpf64}\dotnet');
    if IsArm64 then
      InstallLocation := InstallLocation + '\x64';
  end;
  Result := HasDotNet10At(InstallLocation);
end;

function InitializeSetup: Boolean;
var
  ErrorCode: Integer;
  MessageText: String;
begin
  Result := {#RuntimeBundled} = 1;
  if Result then
    Exit;

  Result := HasDotNet10X64;
  if Result then
    Exit;

  MessageText := 'This edition of LyricPulse requires the Microsoft .NET 10 Runtime (Windows x64).';
  Log(MessageText + ' Download it from ' + DotNetDownloadUrl);
  if WizardSilent then
    Exit;

  if MsgBox(MessageText + #13#10#13#10 +
    'Open Microsoft''s download page? Install the Windows x64 runtime, then run LyricPulse Setup again.',
    mbConfirmation, MB_YESNO) = IDYES then
  begin
    if not ShellExec('open', DotNetDownloadUrl, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode) then
      MsgBox('Open this address in your browser: ' + DotNetDownloadUrl, mbInformation, MB_OK);
  end;
end;
