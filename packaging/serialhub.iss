; SerialHub installer (Inno Setup 6)
;   ISCC.exe /DVer=1.0.0 serialhub.iss
#define AppName "SerialHub 串口代理"
#ifndef AppVer
  #define AppVer "1.0.0"
#endif

[Setup]
AppId={{7C1E9A54-3B2D-4F6A-9E51-2A8B4D6F0C31}
AppName={#AppName}
AppVersion={#AppVer}
AppVerName={#AppName} {#AppVer}
AppPublisher=SerialHub
DefaultDirName={autopf}\SerialHub
DefaultGroupName=SerialHub
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=SerialHub-Setup-{#AppVer}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\SerialHub.exe
SetupIconFile=..\assets\serialhub.ico
UninstallDisplayName={#AppName}
CloseApplications=yes
RestartApplications=no
AllowUNCPath=no

[Languages]
Name: "cn"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："
Name: "autostart";   Description: "开机自动启动代理（注册 SerialHub 计划任务）"; GroupDescription: "附加任务："; Flags: unchecked

[Files]
Source: "..\SerialHub.exe";   DestDir: "{app}"; Flags: ignoreversion
Source: "..\VERSION";         DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md";       DestDir: "{app}"; Flags: ignoreversion
Source: "..\CHANGELOG.md";    DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\RELEASE_NOTES.md"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\LICENSE";         DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\vendor\GPL-2.0.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\vendor\hub4com-2.1.0.0-source.zip"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\使用说明.txt";      DestDir: "{app}"; Flags: ignoreversion
Source: "..\serialhub.ps1";   DestDir: "{app}"; Flags: ignoreversion
Source: "..\bin\hub4com.exe"; DestDir: "{app}\bin"; Flags: ignoreversion
Source: "..\bin\serialweb.exe"; DestDir: "{app}\bin"; Flags: ignoreversion
Source: "..\bin\com2tcp.bat"; DestDir: "{app}\bin"; Flags: ignoreversion
Source: "..\bin\com2tcp-rfc2217.bat"; DestDir: "{app}\bin"; Flags: ignoreversion
Source: "..\web\*";           DestDir: "{app}\web"; Flags: ignoreversion skipifsourcedoesntexist; Excludes: "*.cs,ports.json"
Source: "..\clients\*";       DestDir: "{app}\clients"; Flags: ignoreversion
Source: "..\etc\serialhub.ini"; DestDir: "{app}\etc"; Flags: onlyifdoesntexist uninsneveruninstall skipifsourcedoesntexist
Source: "..\docs\*";          DestDir: "{app}\docs"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\tools\*";         DestDir: "{app}\tools"; Flags: ignoreversion recursesubdirs; Excludes: "__pycache__\*,*.pyc"

[Dirs]
Name: "{app}\etc"; Permissions: users-modify
Name: "{app}\logs"; Permissions: users-modify

[Icons]
Name: "{group}\SerialHub 串口代理"; Filename: "{app}\SerialHub.exe"; WorkingDir: "{app}"; Comment: "串口网络代理控制面板"
Name: "{group}\卸载 SerialHub";     Filename: "{uninstallexe}"
Name: "{autodesktop}\SerialHub 串口代理"; Filename: "{app}\SerialHub.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
; firewall: remove legacy names first, then add canonical rules (port ranges cover many serial ports)
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""SerialHub TCP 2101-2200"""; Flags: runhidden waituntilterminated; StatusMsg: "配置防火墙..."
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""SerialHub TCP 8080-8200"""; Flags: runhidden waituntilterminated
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""SerialHub TCP 2101"""; Flags: runhidden waituntilterminated
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""SerialHub TCP 8080"""; Flags: runhidden waituntilterminated
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""SerialHub Web TCP 8080"""; Flags: runhidden waituntilterminated
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""SerialHub TCP 2101-2200"" dir=in action=allow protocol=TCP localport=2101-2200 profile=any"; Flags: runhidden waituntilterminated; StatusMsg: "放行 TCP 2101-2200（多串口）..."
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""SerialHub TCP 8080-8200"" dir=in action=allow protocol=TCP localport=8080-8200 profile=any"; Flags: runhidden waituntilterminated; StatusMsg: "放行 TCP 8080-8200（多串口网页）..."
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\serialhub.ps1"" autostart on"; Flags: runhidden waituntilterminated; Tasks: autostart; StatusMsg: "注册开机自启..."
Filename: "{app}\SerialHub.exe"; Description: "立即运行 SerialHub 控制面板"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\serialhub.ps1"" autostart off"; Flags: runhidden waituntilterminated; RunOnceId: "StopService"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""SerialHub TCP 2101-2200"""; Flags: runhidden waituntilterminated; RunOnceId: "Fw2101"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""SerialHub TCP 8080-8200"""; Flags: runhidden waituntilterminated; RunOnceId: "Fw8080"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""SerialHub Web TCP 8080"""; Flags: runhidden waituntilterminated; RunOnceId: "Fw8080b"

[UninstallDelete]
; note: etc\ is kept on purpose - it holds the user port configuration
Type: filesandordirs; Name: "{app}\logs"
Type: filesandordirs; Name: "{app}\bin"
Type: filesandordirs; Name: "{app}\web"
Type: filesandordirs; Name: "{app}\docs"
Type: filesandordirs; Name: "{app}\clients"
