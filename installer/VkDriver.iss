#define AppName "VK Driver"
#define AppPublisher "IoriMaboroshi"
#define RepoUrl "https://github.com/IoriMaboroshi/vkdriver-winui3-unofficial"
#define AppId "{{AF6E261D-3F2A-49AB-A0C4-8C9F2C4A7B16}"

#ifndef AppVersion
  #define AppVersion "0.1.4"
#endif

#ifndef AppFileVersion
  #define AppFileVersion AppVersion + ".0"
#endif

[Setup]
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Installer
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
VersionInfoVersion={#AppFileVersion}
DefaultDirName={localappdata}\Programs\VkDriver
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts
OutputBaseFilename=VkDriver-Setup-{#AppVersion}-win-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\VkDriver.App\Assets\logo.ico
UninstallDisplayIcon={app}\VkDriver.App.exe
UninstallDisplayName={#AppName}
LicenseFile=..\LICENSE
InfoBeforeFile=PREINSTALL.txt
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes
AllowNoIcons=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "..\artifacts\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\VkDriver.App.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\VkDriver.App.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\VkDriver.App.exe"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent
