; Inno Setup script for Claude Usage (Windows). Built by GitHub Actions: iscc /DAppVersion=1.2.3 installer.iss
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

[Setup]
AppId={{6F1C2E7A-3B8D-4C55-9A1E-2D7C1B9E4F10}
AppName=Claude Usage
AppVersion={#AppVersion}
AppVerName=Claude Usage {#AppVersion}
AppPublisher=Mathis Quideau
VersionInfoCompany=Mathis Quideau
VersionInfoDescription=Claude Usage Setup
VersionInfoProductName=Claude Usage
VersionInfoCopyright=Copyright (c) 2026 Mathis Quideau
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
; Interface : style moderne qui suit le thème clair/sombre de Windows (Inno Setup 6.6+), images aux couleurs de l'app.
WizardStyle=modern dynamic
DisableWelcomePage=no
WizardImageFile=installer\wizard-100.bmp,installer\wizard-150.bmp,installer\wizard-200.bmp
WizardImageStretch=no
WizardSmallImageFile=installer\small-100.bmp,installer\small-150.bmp,installer\small-200.bmp
WizardSmallImageFileDynamicDark=installer\small-dark-100.bmp,installer\small-dark-150.bmp,installer\small-dark-200.bmp
CloseApplications=force
RestartApplications=no

[Languages]
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
french.WelcomeLabel1=Bienvenue dans Claude Usage
french.WelcomeLabel2=Claude Usage affiche ton utilisation de Claude — la session de 5 heures et la limite de la semaine — dans la zone de notification, à côté de l'heure.%n%nL'installation prend quelques secondes et ne demande pas de droits administrateur.
french.FinishedHeadingLabel=Claude Usage est prêt
french.FinishedLabel=L'icône aux deux anneaux est maintenant en bas à droite, près de l'heure. Au premier lancement, connecte-toi à ton compte Claude dans la petite fenêtre qui s'ouvre.%n%nAstuce : si l'icône est cachée derrière la flèche ^, fais-la glisser dans la barre des tâches.
english.WelcomeLabel1=Welcome to Claude Usage
english.WelcomeLabel2=Claude Usage shows your Claude usage — the 5-hour session and the weekly limit — in the system tray, next to the clock.%n%nSetup takes a few seconds and needs no administrator rights.
english.FinishedHeadingLabel=Claude Usage is ready
english.FinishedLabel=The two-ring icon is now in the bottom-right corner, next to the clock. On first launch, sign in to your Claude account in the small window that opens.%n%nTip: if the icon is hidden behind the ^ arrow, drag it onto the taskbar.

[CustomMessages]
french.StartupTask=Lancer Claude Usage au démarrage de Windows
english.StartupTask=Start Claude Usage when Windows starts

[Tasks]
Name: "startup"; Description: "{cm:StartupTask}"

[Files]
Source: "build\ClaudeUsage.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\i18n\*.json"; DestDir: "{app}\i18n"; Flags: ignoreversion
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
; Mise à jour silencieuse lancée par l'app : on la relance automatiquement.
Filename: "{app}\ClaudeUsage.exe"; Flags: nowait runasoriginaluser; Check: WizardSilent

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/IM ClaudeUsage.exe /F"; Flags: runhidden; RunOnceId: "StopClaudeUsage"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
