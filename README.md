# TrustStar · StarTrustDPS

《星痕共鸣》DPS 统计工具 · C# / .NET 8 · WPF（WPF-UI 深色 FluentWindow）· 标准 MVVM

[![Release](https://img.shields.io/github/v/release/TrustNTE/TrustStar)](https://github.com/TrustNTE/TrustStar/releases)
[![Publish](https://github.com/TrustNTE/TrustStar/actions/workflows/publish.yml/badge.svg)](https://github.com/TrustNTE/TrustStar/actions/workflows/publish.yml)

## 功能特性

| 模块 | 说明 |
|---|---|
| 实时统计 | SharpPcap 抓取游戏 TCP 流量（IPv4 分片重组 → TCP 流重组 → 4 字节大端长度切帧 → Protobuf 解析），实时显示全队 DPS / 峰值 DPS / 总伤害 / HPS / 总治疗；内置打桩计时（默认 180 秒，首次出现伤害开始倒计时，到点冻结结果） |
| 伤害排行 | 实时排行列表 + 独立排行弹窗，前三名自动加 🥇 / 🥈 / 🥉 奖牌，按第一名伤害归一化显示彩色占比进度条 |
| 统计表 | 玩家统计表（排名、UID、职业、流派、巡游强度、能力评分、总伤害、秒伤），点击玩家名打开独立详细窗口，含伤害明细与时间曲线图 |
| Buff 监控 | 重点 Buff（意志奥义 / 60 秒限制）监控、实时生效 Buff 列表与最近变动时间线 |
| 软弹弹问答时间 | 抓包识别题目与作答区，在游戏窗口内叠加遮罩显示题目 / 答案，站到 A / B 作答区自动语音播报「正确 / 错误」（支持自定义语音文件，缺省用系统 TTS 兜底） |
| 截图与画中画 | 5 种截图引擎（① WGC / ② PrintWindow / ③ DXGI / ④ BitBlt / ⑤ DWM），抓帧间隔可调；游戏切到后台时可置顶显示画中画 |
| 自动更新 | 主程序 ↔ 更新器双向更新：HMAC 签名令牌 + SHA256 校验 + 下载域名白名单，失败自动回滚并保留 `config.json` 与 `Logs` |

## 下载安装

从 [Releases](https://github.com/TrustNTE/TrustStar/releases) 下载最新版本（以 `v0.0.10` 为例）：

| 文件 | 说明 |
|---|---|
| `TrustStar-setup-v0.0.10.exe` | 安装包（Inno Setup），默认安装到 `%LocalAppData%\TrustStar` |
| `TrustStar_v0.0.10.zip` | 绿色版 / 自动更新包（解压即用，自动更新下载的也是它） |
| `StarTrustDPS.update.exe` | 独立更新器（同时也已打进 zip 和安装包） |
| `notice.json` | 自动更新清单（在线地址见下文） |

运行前置：

- Windows 10 / 11 x64
- [Npcap](https://npcap.com/)：SharpPcap 抓包依赖，安装时勾选 **WinPcap API 兼容模式**
- 主程序 `app.manifest` 为 `requireAdministrator`，启动会弹 UAC（抓包需要管理员权限）

首次运行会在程序目录生成 `config.json` 与 `Logs\`。

## 从源码运行

前置：.NET 8 SDK（或 VS 2022 17.8+ 打开 `StarTrustDPS.sln`）

```powershell
dotnet build StarTrustDPS.sln -c Debug
dotnet run --project src\StarTrustDPS\StarTrustDPS.csproj
```

本地出发布包（主程序 + 更新器一起出）：

```powershell
dotnet publish src\StarTrustDPS\StarTrustDPS.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:Version=0.0.10 -p:FileVersion=0.0.10.0
```

产物在 `src\StarTrustDPS\bin\Release\net8.0-windows10.0.22621.0\win-x64\publish\`：主程序 `TrustStar-Trust与你同在！.exe`、更新器 `StarTrustDPS.update.exe` 与 `Assets\`（`BuildAndCopyUpdater` 目标自动同步发布更新器）。

## 发布与自动打包（GitHub Actions）

- 工作流：[`.github/workflows/publish.yml`](.github/workflows/publish.yml)
- 安装包脚本：[`setup.iss`](setup.iss)（Inno Setup，参考 TrustNTE 的打包脚本）

```powershell
# 版本号只由 tag 决定（v 前缀），例如 v0.0.10
git tag v0.0.10
git push origin v0.0.10
```

推送 `v*` tag 后，GitHub Actions（`windows-latest`）自动完成：

1. `dotnet publish` 单文件自包含发布主程序，`BuildAndCopyUpdater` 同步产出更新器 `StarTrustDPS.update.exe`，并由 `Version` / `FileVersion` 注入版本号
2. 自检两个 exe 的 `FileVersion` / `ProductVersion` 与 tag 一致
3. 把 `publish\` 打成更新包 `TrustStar_v{tag}.zip` 并生成 `.sha256`
4. 用 Inno Setup 编译 `setup.iss` 生成安装包 `TrustStar-setup-{tag}.exe` 并生成 `.sha256`
5. 生成 `notice.json`（写入 zip 与更新器的 SHA256）
6. 创建 GitHub Release 并上传：更新包 zip、安装包 exe、两个 `.sha256`、更新器 exe、`notice.json`
7. 把 `notice.json` 提交回 `main` 分支（自动更新源）

也可以在 Actions 页面手动触发 `workflow_dispatch`：只编译打包并上传为 workflow artifact，不创建 Release、不提交 `notice.json`，用于发版前干跑验收。

### Release 产物

| 产物 | 命名（以 `v0.0.10` 为例） |
|---|---|
| 更新包 zip（在线更新下载用） | `TrustStar_v0.0.10.zip` |
| 安装包 exe | `TrustStar-setup-v0.0.10.exe` |
| 校验文件 | `TrustStar_v0.0.10.zip.sha256`、`TrustStar-setup-v0.0.10.exe.sha256` |
| 更新器 | `StarTrustDPS.update.exe` |
| 更新清单 | `notice.json`（同时提交到 `main` 分支根目录） |

`.gitignore` 已屏蔽本地生成的 `publish/`、`installer/`、`*.zip`、`*.exe` 等打包上传产物，仓库里只保留源码与配置，构建产物一律由 Actions 生成并发布到 Release。

### notice.json（自动更新清单）

在线地址：`https://raw.githubusercontent.com/TrustNTE/TrustStar/main/notice.json`

```json
{
  "version": "0.0.10",
  "release_note": "版本 v0.0.10 更新",
  "download_url_template": "https://github.com/TrustNTE/TrustStar/releases/download/v{version}/TrustStar_v{version}.zip",
  "sha256": {
    "0.0.10": "<zip 的 SHA256，小写十六进制>"
  },
  "updater": {
    "version": "0.0.10",
    "download_url": "https://github.com/TrustNTE/TrustStar/releases/download/v{version}/StarTrustDPS.update.exe",
    "sha256": "<StarTrustDPS.update.exe 的 SHA256>",
    "mandatory": false
  }
}
```

更新流程：

- 主程序设置页「检查更新」读取 `notice.json` → 发现新版本 → 生成 HMAC 签名令牌启动 `StarTrustDPS.update.exe` → 更新器下载 zip、校验 SHA256、解压替换（跳过更新器自身、`config.json`、`Logs`，失败自动回滚）→ 点击「启动主程序」
- 更新器 / 主程序也会检查 `updater` 节点：发现更新器新版本时下载 `StarTrustDPS.update.exe`、校验 SHA256 后自替换（旧文件改名 `.old`）
- 版本号比较读的是 exe 的 `FileVersion`（`主版本.次版本.修订号`），所以打包时必须同时注入 `-p:FileVersion`（工作流已处理）
- 下载地址白名单见 `src\StarTrustDPS.Shared\Updating\UpdateToken.cs` 的 `IsAllowedUrl`（仅 https；`localhost` 允许 http 便于本地联调），更新器本地联调：`.\StarTrustDPS.update.exe --feed=http://localhost:8000/notice.json`
- Release tag 需打在 `main` 最新提交上，否则工作流提交 `notice.json` 回 `main` 时会被拒绝

## 目录结构

```
StarTrustDPS.sln
setup.iss                             Inno Setup 安装包脚本
.github/workflows/publish.yml         GitHub Actions：编译 → 打包 → Release
src/
  StarTrustDPS.Shared/                主程序与更新器共用：更新令牌签名/校验、notice.json 模型
  StarTrustDPS/                       主程序（WPF，标准 MVVM）
    Assets/                           字体 MiSans、LOGO、Data（技能/职业/Buff/玩家名/题库）、Icons（技能/天赋图标）、Profession
    Models/                           AppConfig、DPS / Buff / 问答 / 更新模型
    Services/                         抓包 DpsCaptureService、协议 PacketProcessor/GameProto、统计 DpsStatistics、
                                      更新 UpdateService、截图 Capture/*、Buff / 问答 / 日志 / 配置 / 资源目录服务
    ViewModels/                       Dashboard / Ranking / PlayerStats / BuffMonitor / SoftballQuiz / Settings / ...
    Views/                            MainWindow + Pages + Windows + Controls
  StarTrustDPS.Update/                更新器（独立 WPF 程序，AssemblyName=StarTrustDPS.update）
```

## 素材与数据

- 玩家头像：按 `{玩家UID}.png|jpg|jpeg|webp|bmp` 放进 `Assets\Avatars\`，未命中时 UI 显示名字首字圆形占位
- 名称映射：`Assets\Data\玩家ID名字.csv`
- 软弹弹问答语音：`Assets\Data\softball\voice\` 下放 `correct.*` / `wrong.*`（说明见该目录 `说明.txt`）

## 免责声明

本项目仅供学习与技术交流使用，请勿用于商业用途或破坏游戏公平性。《星痕共鸣》游戏内素材（图标、字体等）版权归原权利方所有，如有侵权请联系删除。使用本工具产生的一切后果由使用者自行承担。