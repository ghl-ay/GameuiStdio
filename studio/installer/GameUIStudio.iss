#define MyAppName "Game UI Studio"
#define MyAppPublisher "Game UI Studio contributors"
#define MyAppExeName "GameUIStudioHost.exe"

#ifndef AppVersion
  #define AppVersion "0.1.2"
#endif

#ifndef RuntimeSource
  #define RuntimeSource "C:\ComfyUI"
#endif

[Setup]
AppId={{8D6A47E4-53D2-4EE2-B7FD-3F2E4C2A6A21}
AppName={#MyAppName}
AppVersion={#AppVersion}
AppVerName={#MyAppName} {#AppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\GameUIStudio
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist\installer
OutputBaseFilename=GameUIStudio-Setup-x64
SetupIconFile=..\host\GameUIStudio.Host\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
LicenseFile=..\..\LICENSE
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
UsePreviousAppDir=yes
UsePreviousTasks=yes
AllowNoIcons=yes
LZMAUseSeparateProcess=yes

[Languages]
Name: "chinesesimp"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："; Flags: checkedonce
Name: "startup"; Description: "登录 Windows 后启动 Game UI Studio"; GroupDescription: "附加任务："; Flags: unchecked

[Files]
Source: "..\dist\host\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "post_install.ps1"; DestDir: "{app}\installer"; Flags: ignoreversion
Source: "MicrosoftEdgeWebview2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "..\..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

; ComfyUI runtime with models/output/input/user data excluded. Models are distributed separately.
Source: "{#RuntimeSource}\*"; DestDir: "{app}\runtime\ComfyUI"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "ComfyUI\models\*,ComfyUI\output\*,ComfyUI\input\*,ComfyUI\temp\*,ComfyUI\user\*,ComfyUI\logs\*,ComfyUI\tests\*,ComfyUI\tests-unit\*,ComfyUI\.cache\*,ComfyUI\custom_nodes\*,ComfyUI\.venv\Lib\site-packages\comfyui_workflow_templates_media*\*,*.pyc"

; Only the BiRefNet custom node is required by the bundled workflows.
Source: "{#RuntimeSource}\ComfyUI\custom_nodes\comfyui_birefnet_ll\*"; DestDir: "{app}\runtime\ComfyUI\ComfyUI\custom_nodes\comfyui_birefnet_ll"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pyc"

[Icons]
Name: "{group}\Game UI Studio"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\卸载 Game UI Studio"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Game UI Studio"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "GameUIStudio"; ValueData: """{app}\{#MyAppExeName}"" --background"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; Flags: runhidden waituntilterminated; Check: NeedsWebView2; StatusMsg: "正在安装 Microsoft Edge WebView2 Runtime..."
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\installer\post_install.ps1"" -InstallDir ""{app}"" -ModelDir ""{app}\models"""; Flags: runhidden waituntilterminated; StatusMsg: "正在配置 ComfyUI 与模型目录..."
Filename: "{app}\{#MyAppExeName}"; Description: "启动 Game UI Studio"; Flags: nowait postinstall skipifsilent

[Code]
function NeedsWebView2: Boolean;
var
  Version: String;
begin
  Result :=
    not RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) and
    not RegQueryStringValue(HKLM64, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) and
    not RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version);
end;
