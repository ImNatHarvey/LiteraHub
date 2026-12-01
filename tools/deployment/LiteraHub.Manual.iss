
#define MyAppName "LiteraHub"
#define MyAppVersion "1.0.0-rc.1"
#define MyAppPublisher "LiteraHub Development Team"
#define MyAppURL "https://github.com/ImNatHarvey/LiteraHub"
#define MyAppExeName "LiteraHub.WinForms.exe"

[Setup]
AppId=LiteraHub.Desktop
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases

DefaultDirName={localappdata}\Programs\LiteraHub
DefaultGroupName=LiteraHub
DisableProgramGroupPage=yes
PrivilegesRequired=lowest

ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763

OutputDir=..\Releases
OutputBaseFilename=LiteraHub-1.0.0-rc.1-win-x64-Setup

SetupIconFile=LiteraHub-Logo.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName=LiteraHub

Compression=lzma2
SolidCompression=yes
WizardStyle=modern dynamic

CloseApplications=yes
RestartApplications=no
AllowNoIcons=yes

VersionInfoVersion=1.0.0.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=LiteraHub Library Management System
VersionInfoProductName=LiteraHub
VersionInfoProductVersion=1.0.0.0
VersionInfoProductTextVersion={#MyAppVersion}
VersionInfoCopyright=Copyright (C) 2026 LiteraHub Development Team

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"

[Files]
Source: "..\Publish\*"; DestDir: "{app}"; Excludes: "appsettings.json,*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\Publish\appsettings.json"; DestDir: "{app}"; Flags: onlyifdoesntexist uninsneveruninstall

[Icons]
Name: "{group}\LiteraHub"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\Uninstall LiteraHub"; Filename: "{uninstallexe}"
Name: "{autodesktop}\LiteraHub"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch LiteraHub"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent
