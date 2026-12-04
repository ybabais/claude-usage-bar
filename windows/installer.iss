; Inno Setup script for Claude Usage (Windows). Built by GitHub Actions: iscc /DAppVersion=1.2.3 installer.iss
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

[Setup]
AppId={{6F1C2E7A-3B8D-4C55-9A1E-2D7C1B9E4F10}
AppName=Claude Usage
AppVersion={#AppVersion}
AppVerName=Claude Usage {#AppVersion}
AppPublisher=ybabais
AppPublisherURL=https://github.com/ybabais/claude-usage-bar
AppSupportURL=https://github.com/ybabais/claude-usage-bar/issues
DefaultDirName={localappdata}\ClaudeUsage
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=ClaudeUsage-Setup
SetupIconFile=..\assets\ClaudeUsage.ico
UninstallDisplayIcon={app}\ClaudeUsage.exe
UninstallDisplayName=Claude Usage
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
french.StartupTask=Lancer Claude Usage au démarrage de Windows
english.StartupTask=Start Claude Usage when Windows starts

[Tasks]
Name: "startup"; Description: "{cm:StartupTask}"

[Files]
Source: "build\ClaudeUsage.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "build\Microsoft.Web.WebView2.Core.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "build\Microsoft.Web.WebView2.WinForms.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "build\loaders\arm64\WebView2Loader.dll"; DestDir: "{app}"; Flags: ignoreversion; Check: IsArm64
Source: "build\loaders\x64\WebView2Loader.dll"; DestDir: "{app}"; Flags: ignoreversion; Check: IsX64
Source: "build\loaders\x86\WebView2Loader.dll"; DestDir: "{app}"; Flags: ignoreversion; Check: IsX86

[Icons]
Name: "{userprograms}\Claude Usage"; Filename: "{app}\ClaudeUsage.exe"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ClaudeUsage"; ValueData: """{app}\ClaudeUsage.exe"""; Flags: uninsdeletevalue; Tasks: startup
Root: HKCU; Subkey: "Software\ClaudeUsage"; Flags: uninsdeletekey

[Run]
Filename: "{app}\ClaudeUsage.exe"; Description: "{cm:LaunchProgram,Claude Usage}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/IM ClaudeUsage.exe /F"; Flags: runhidden; RunOnceId: "StopClaudeUsage"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
