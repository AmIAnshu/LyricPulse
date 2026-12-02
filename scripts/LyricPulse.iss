#ifndef ReleaseVersion
  #error ReleaseVersion is required. Pass /DReleaseVersion=MAJOR.MINOR.PATCH to ISCC.
#endif

#define AppExe "LyricPulse.App.exe"
#define PublishDir "..\publish"
#define ArtifactName "LyricPulse-v" + ReleaseVersion + "-win-x64"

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
WizardStyle=modern

[Files]
Source: "{#PublishDir}\{#ArtifactName}-portable\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\LyricPulse"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
