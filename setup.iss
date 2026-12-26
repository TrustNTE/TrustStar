; TrustStar（星痕共鸣 DPS 统计工具）Inno Setup 安装包脚本
; 用法：ISCC.exe /DAppVersion=0.0.10 setup.iss   （在仓库根目录执行，依赖根目录的 publish\）
; GitHub Actions 见 .github/workflows/publish.yml

#define MyAppName "TrustStar"
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
; 主程序 exe 名必须与 StarTrustDPS.Update\Program.cs 的 AppDisplayName + ".exe" 一致，否则更新后无法自动启动
#define MyAppExeName "TrustStar-Trust与你同在！.exe"
#define MyAppIcon "src\StarTrustDPS\Assets\titlelogo.ico"

[Setup]
AppId={{2F198074-2FC5-4C8E-844D-16EB5DAC7752}
AppName={#MyAppName}
AppVersion={#AppVersion}
DefaultDirName={localappdata}\{#MyAppName}
DisableProgramGroupPage=yes
OutputBaseFilename=TrustStar-setup
OutputDir=installer
; 安装包图标
SetupIconFile={#MyAppIcon}
; 卸载程序图标
UninstallIconFile={#MyAppIcon}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} v{#AppVersion} (星痕共鸣 DPS 统计工具)
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标:"

[Files]
; 安装包已经直接带上最新更新器，不需要自更新占位文件 StarTrustDPS.update.exe.new，排除掉避免安装包多塞一份更新器
Source: "publish\*"; Excludes: "StarTrustDPS.update.exe.new"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autoprograms}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "运行 {#MyAppName}"; Flags: nowait postinstall skipifsilent runascurrentuser

; 卸载时不能删除整个 {app}：config.json / Logs / Assets\Avatars 是用户数据。
; Inno Setup 会自动删除 [Files] 安装的程序文件，这里不再递归清空目录。