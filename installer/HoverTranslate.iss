; HoverTranslate Windows installer (Inno Setup 6)
; Build from the repository root:
;   ISCC.exe /DAppVersion=1.1.0 installer\HoverTranslate.iss
; Output: dist\HoverTranslate-Setup-<version>.exe

#ifndef AppVersion
  #error AppVersion must be defined (use /DAppVersion=1.1.0)
#endif

#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "HoverTranslate"
#define AppPublisher "Mohamed Khairy"
#define AppURL "https://github.com/mkerieba/HoverTranslate"
#define AppExe "HoverTranslate.exe"

[Setup]
AppId={{609340E3-0D5A-404A-B0B0-B6C52873E7E0}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}
AppUpdatesURL={#AppURL}/releases
AppCopyright=Copyright (C) 2026 Mohamed Khairy
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir={#OutputDir}
OutputBaseFilename=HoverTranslate-Setup-{#AppVersion}
SetupIconFile=..\app.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
WizardSizePercent=120
MinVersion=10.0
CloseApplications=yes
CloseApplicationsFilter=HoverTranslate.exe
RestartApplications=no
UsePreviousAppDir=yes
UsePreviousGroup=yes
UsePreviousTasks=yes
UsePreviousLanguage=yes
AllowNoIcons=yes
LicenseFile=..\LICENSE
VersionInfoVersion={#AppVersion}
VersionInfoDescription=HoverTranslate Setup
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
SetupLogging=yes

[Languages]
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
arabic.CreateDesktopIcon=إنشاء اختصار على سطح المكتب
english.CreateDesktopIcon=Create a desktop shortcut
arabic.StartWithWindows=تشغيل HoverTranslate مع بداية ويندوز
english.StartWithWindows=Start HoverTranslate with Windows
arabic.AdditionalIcons=اختصارات إضافية:
english.AdditionalIcons=Additional shortcuts:
arabic.LaunchProgram=تشغيل %1 الآن
english.LaunchProgram=Launch %1 now

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce
Name: "startup"; Description: "{cm:StartWithWindows}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\HoverTranslate.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\enar.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\enar_sci.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\app.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\CHANGELOG.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\VERSION"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\start.bat"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{group}\HoverTranslate"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\app.ico"
Name: "{group}\README"; Filename: "{app}\README.md"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\HoverTranslate"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\app.ico"; Tasks: desktopicon
Name: "{userstartup}\HoverTranslate"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\app.ico"; Tasks: startup

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\HoverTranslate.ini"
Type: files; Name: "{app}\HoverTranslate.exe.old"
Type: files; Name: "{app}\*.old"
Type: dirifempty; Name: "{app}"
