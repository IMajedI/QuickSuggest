#define MyAppName "QuickSuggest"
#define MyAppVersion "1.2.2"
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
Name: "recommended"; Description: "Recommended (Arabic + Syrian, English, German)"
Name: "custom"; Description: "Custom (choose from Arabic & Dialects + World Languages)"; Flags: iscustom

[Components]
Name: "core"; Description: "QuickSuggest Core Application"; Types: recommended custom; Flags: fixed

; === Arabic & Regional Dialects (Top Section) ===
Name: "ar_group"; Description: "Arabic & Dialects (fetched from open source)"; Types: recommended custom
Name: "ar_group\ar"; Description: "Arabic - Standard / MSA (RTL)"; Types: recommended
Name: "ar_group\ar_syrian"; Description: "Arabic - Syrian / Levantine Dialect (RTL)"; Types: recommended
Name: "ar_group\ar_egyptian"; Description: "Arabic - Egyptian Dialect (RTL)"; Types: custom
Name: "ar_group\ar_gulf"; Description: "Arabic - Gulf / Khaleeji Dialect (RTL)"; Types: custom
Name: "ar_group\ar_maghrebi"; Description: "Arabic - Maghrebi / North African Dialect (RTL)"; Types: custom

; === World Languages (fetched live from open source FrequencyWords / QuickSuggest) ===
Name: "world"; Description: "World Languages (fetched from open source)"; Types: recommended custom
Name: "world\en"; Description: "English"; Types: recommended
Name: "world\de"; Description: "German / Deutsch"; Types: recommended
Name: "world\fr"; Description: "French / Francais"; Types: custom
Name: "world\es"; Description: "Spanish / Espanol"; Types: custom
Name: "world\tr"; Description: "Turkish / Turkce"; Types: custom
Name: "world\it"; Description: "Italian / Italiano"; Types: custom
Name: "world\pt"; Description: "Portuguese (European)"; Types: custom
Name: "world\pt_br"; Description: "Portuguese (Brazilian)"; Types: custom
Name: "world\nl"; Description: "Dutch / Nederlands"; Types: custom
Name: "world\pl"; Description: "Polish / Polski"; Types: custom
Name: "world\ru"; Description: "Russian"; Types: custom
Name: "world\uk"; Description: "Ukrainian"; Types: custom
Name: "world\fa"; Description: "Persian / Farsi (RTL)"; Types: custom
Name: "world\ur"; Description: "Urdu (RTL)"; Types: custom
Name: "world\he"; Description: "Hebrew (RTL)"; Types: custom
Name: "world\el"; Description: "Greek"; Types: custom
Name: "world\sv"; Description: "Swedish / Svenska"; Types: custom
Name: "world\no"; Description: "Norwegian / Norsk"; Types: custom
Name: "world\da"; Description: "Danish / Dansk"; Types: custom
Name: "world\fi"; Description: "Finnish / Suomi"; Types: custom
Name: "world\cs"; Description: "Czech"; Types: custom
Name: "world\sk"; Description: "Slovak"; Types: custom
Name: "world\ro"; Description: "Romanian"; Types: custom
Name: "world\hu"; Description: "Hungarian"; Types: custom
Name: "world\bg"; Description: "Bulgarian"; Types: custom
Name: "world\hr"; Description: "Croatian"; Types: custom
Name: "world\sr"; Description: "Serbian"; Types: custom
Name: "world\bs"; Description: "Bosnian"; Types: custom
Name: "world\sq"; Description: "Albanian"; Types: custom
Name: "world\id"; Description: "Indonesian"; Types: custom
Name: "world\ms"; Description: "Malay"; Types: custom
Name: "world\vi"; Description: "Vietnamese"; Types: custom
Name: "world\tl"; Description: "Tagalog / Filipino"; Types: custom
Name: "world\hi"; Description: "Hindi"; Types: custom
Name: "world\bn"; Description: "Bengali"; Types: custom
Name: "world\ca"; Description: "Catalan"; Types: custom
Name: "world\et"; Description: "Estonian"; Types: custom
Name: "world\lv"; Description: "Latvian"; Types: custom
Name: "world\lt"; Description: "Lithuanian"; Types: custom
Name: "world\sl"; Description: "Slovenian"; Types: custom
Name: "world\is"; Description: "Icelandic"; Types: custom
Name: "world\ka"; Description: "Georgian"; Types: custom
Name: "world\hy"; Description: "Armenian"; Types: custom
Name: "world\af"; Description: "Afrikaans"; Types: custom
Name: "world\eu"; Description: "Basque"; Types: custom
Name: "world\eo"; Description: "Esperanto"; Types: custom
Name: "world\kk"; Description: "Kazakh"; Types: custom
Name: "world\mk"; Description: "Macedonian"; Types: custom

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Start QuickSuggest automatically when Windows starts"; GroupDescription: "Startup:"

[Files]
; Core binaries & runtime (dictionaries are fetched live from open source based on selected components!)
Source: "..\publish\win-x64\*"; DestDir: "{app}"; Excludes: "dictionaries\*.txt"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: core

; Copy all open-source language & dialect datasets downloaded during setup into {app}\dictionaries\
Source: "{tmp}\qs_dicts\*.txt"; DestDir: "{app}\dictionaries"; Flags: external skipifsourcedoesntexist ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Add Languages & Dialects Guide"; Filename: "{app}\dictionaries\HOW_TO_ADD_LANGUAGES.md"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "QuickSuggest"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
var
  DownloadPage: TDownloadWizardPage;

const
  RepoBase = 'https://raw.githubusercontent.com/IMajedI/QuickSuggest/main/dictionaries/';
  FreqBase = 'https://raw.githubusercontent.com/hermitdave/FrequencyWords/master/content/2018/';
  DialectBase = 'https://huggingface.co/datasets/drelhaj/Arabic-Dialects/resolve/main/dialects-frequency-lists/Dialects%20Tokens%20WITH%20Frequency%20Count/';

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(
    'Downloading Languages & Dialects',
    'Fetching your selected open-source wordlists from GitHub / Hugging Face...',
    nil);
end;

procedure QueueIfSelected(const CompName, Url, DestFileName: String);
begin
  if WizardIsComponentSelected(CompName) then
    DownloadPage.Add(Url, 'qs_dicts\' + DestFileName, '');
end;

procedure QueueFreqWordlist(const Code: String);
begin
  QueueIfSelected('world\' + Code, FreqBase + Code + '/' + Code + '_50k.txt', Code + '.txt');
end;

procedure QueueFreqFull(const Code: String);
begin
  QueueIfSelected('world\' + Code, FreqBase + Code + '/' + Code + '_full.txt', Code + '.txt');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = wpReady then
  begin
    ForceDirectories(ExpandConstant('{tmp}\qs_dicts'));
    DownloadPage.Clear;

    // Arabic & Regional Dialects
    QueueIfSelected('ar_group\ar', RepoBase + 'ar.txt', 'ar.txt');
    QueueIfSelected('ar_group\ar_syrian', RepoBase + 'ar_syrian.txt', 'ar_syrian.txt');
    QueueIfSelected('ar_group\ar_egyptian', DialectBase + 'all-EGY_FreqList.txt', 'ar_egyptian.txt');
    QueueIfSelected('ar_group\ar_gulf', DialectBase + 'all-GLF_FreqList.txt', 'ar_gulf.txt');
    QueueIfSelected('ar_group\ar_maghrebi', DialectBase + 'all-NOR_FreqList.txt', 'ar_maghrebi.txt');

    // Curated cleaned English & German
    QueueIfSelected('world\en', RepoBase + 'en.txt', 'en.txt');
    QueueIfSelected('world\de', RepoBase + 'de.txt', 'de.txt');

    // World Languages (hermitdave/FrequencyWords 2018 — verified _50k.txt & _full.txt)
    QueueFreqWordlist('fr'); QueueFreqWordlist('es'); QueueFreqWordlist('tr'); QueueFreqWordlist('it');
    QueueFreqWordlist('pt'); QueueFreqWordlist('pt_br'); QueueFreqWordlist('nl'); QueueFreqWordlist('pl');
    QueueFreqWordlist('ru'); QueueFreqWordlist('uk'); QueueFreqWordlist('fa'); QueueFreqFull('ur');
    QueueFreqWordlist('he'); QueueFreqWordlist('el'); QueueFreqWordlist('sv'); QueueFreqWordlist('no');
    QueueFreqWordlist('da'); QueueFreqWordlist('fi'); QueueFreqWordlist('cs'); QueueFreqWordlist('sk');
    QueueFreqWordlist('ro'); QueueFreqWordlist('hu'); QueueFreqWordlist('bg'); QueueFreqWordlist('hr');
    QueueFreqWordlist('sr'); QueueFreqWordlist('bs'); QueueFreqWordlist('sq'); QueueFreqWordlist('id');
    QueueFreqWordlist('ms'); QueueFreqWordlist('vi'); QueueFreqFull('tl'); QueueFreqFull('hi');
    QueueFreqWordlist('bn'); QueueFreqWordlist('ca'); QueueFreqWordlist('et'); QueueFreqWordlist('lv');
    QueueFreqWordlist('lt'); QueueFreqWordlist('sl'); QueueFreqWordlist('is'); QueueFreqWordlist('ka');
    QueueFreqFull('hy'); QueueFreqFull('af'); QueueFreqWordlist('eu'); QueueFreqFull('eo');
    QueueFreqFull('kk'); QueueFreqWordlist('mk');

    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
      except
        if DownloadPage.AbortedByUser then
        begin
          Result := False;
        end
        else
        begin
          // Graceful offline fallback: continue installing app; user can download languages inside the app anytime
          MsgBox('Some language downloads could not be reached right now (' + GetExceptionMessage + ').' + #13#10 + #13#10 +
                 'QuickSuggest will still finish installing — you can download any language or dialect anytime from the tray icon -> Manage Languages & Dialects.',
                 mbInformation, MB_OK);
          Result := True;
        end;
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;
