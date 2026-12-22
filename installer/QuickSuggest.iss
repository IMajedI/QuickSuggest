#define MyAppName "QuickSuggest"
#define MyAppVersion "1.1.0"
#define MyAppPublisher "QuickSuggest Open Source"
#define MyAppURL "https://github.com/IMajedI/QuickSuggest"
#define MyAppExeName "QuickSuggest.exe"

[Setup]
AppId={{7E8B6A94-5D4A-4C9B-B6A8-8A9B2F1D4C31}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=output
OutputBaseFilename=QuickSuggest-Setup-{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no
UninstallDisplayIcon={app}\{#MyAppExeName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Types]
Name: "full"; Description: "Full installation (all languages & dialects)"
Name: "custom"; Description: "Custom installation (choose languages & dialects)"; Flags: iscustom

[Components]
Name: "core"; Description: "QuickSuggest Core Application"; Types: full custom; Flags: fixed
Name: "lang"; Description: "Languages & Dialects"; Types: full custom
Name: "lang\en"; Description: "English (65,000 words)"; Types: full custom
Name: "lang\de"; Description: "German / Deutsch (65,000 words, proper noun casing)"; Types: full custom
Name: "lang\ar"; Description: "Arabic - Standard (44,000 words, RTL)"; Types: full
Name: "lang\ar_syrian"; Description: "Arabic - Syrian / Levantine Dialect (4,100 words, RTL)"; Types: full

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Start QuickSuggest automatically when Windows starts"; GroupDescription: "Startup:"

[Files]
; Core binaries & runtime (exclude dictionary .txt files so only user-selected languages/dialects are installed)
Source: "..\publish\win-x64\*"; DestDir: "{app}"; Excludes: "dictionaries\*.txt"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: core

; Selected Language & Dialect Datasets
Source: "..\publish\win-x64\dictionaries\en.txt"; DestDir: "{app}\dictionaries"; Flags: ignoreversion; Components: lang\en
Source: "..\publish\win-x64\dictionaries\de.txt"; DestDir: "{app}\dictionaries"; Flags: ignoreversion; Components: lang\de
Source: "..\publish\win-x64\dictionaries\ar.txt"; DestDir: "{app}\dictionaries"; Flags: ignoreversion; Components: lang\ar
Source: "..\publish\win-x64\dictionaries\ar_syrian.txt"; DestDir: "{app}\dictionaries"; Flags: ignoreversion; Components: lang\ar_syrian

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Add Languages & Dialects Guide"; Filename: "{app}\dictionaries\HOW_TO_ADD_LANGUAGES.md"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "QuickSuggest"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
