; WiredScreen Windows Installer Script (Inno Setup 6)
; Per-user install under %LOCALAPPDATA%\Programs\WiredScreen (no Administrator required).
; Never installs Windows Services, Scheduled Tasks, Virtual Display Drivers, Chrome Extensions,
; and never modifies Firewall, Defender, or SmartScreen.

#define MyAppName "WiredScreen"
#ifndef MyAppVersion
  #define MyAppVersion "1.0.0-rc1"
#endif
#define MyAppPublisher "WiredScreen Project"
#define MyAppExeName "WiredScreen.App.exe"
#ifndef PublishDir
  #define PublishDir "..\..\dist\staging\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\dist\WiredScreen-v1.0.0-rc1"
#endif

[Setup]
AppId={{8D6B7D52-6F9C-4E12-A8F0-9B51D4A7C321}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} v{#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=WiredScreen-Setup-v{#MyAppVersion}-x64
SetupIconFile=..\..\windows\WiredScreen.App\Assets\wiredscreen.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
DisableProgramGroupPage=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Tạo biểu tượng WiredScreen ngoài màn hình (Desktop)"; Flags: unchecked
Name: "startup"; Description: "Khởi động cùng Windows (thu nhỏ vào khay hệ thống)"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Only register per-user HKCU Run when user explicitly checks the startup task.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "WiredScreen"; ValueData: """{app}\{#MyAppExeName}"" --startup --minimized"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Mở WiredScreen sau khi cài đặt"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\WiredScreen');
    if DirExists(DataDir) then
    begin
      if MsgBox('Bạn có muốn xóa toàn bộ cài đặt cá nhân của WiredScreen tại ' + DataDir + ' không?' + #13#10 +
                '(Chọn No để giữ lại cấu hình cho lần cài đặt sau.)', mbConfirmation, MB_YESNO) = IDYES then
      begin
        DelTree(DataDir, True, True, True);
      end;
    end;
  end;
end;
