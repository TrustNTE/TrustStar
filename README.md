# TrustStar · StarTrustDPS

《星痕共鸣》DPS 统计工具 · C# / .NET 8 · WPF（WPF-UI 深色 FluentWindow）· 标准 MVVM

[![Release](https://img.shields.io/github/v/release/TrustNTE/TrustStar)](https://github.com/TrustNTE/TrustStar/releases)
[![Publish](https://github.com/TrustNTE/TrustStar/actions/workflows/publish.yml/badge.svg)](https://github.com/TrustNTE/TrustStar/actions/workflows/publish.yml)

## 功能特性

| 模块 | 说明 |
|---|---|
| 抓包与统计 | SharpPcap 抓取游戏 TCP 流量（IPv4 分片重组 → TCP 流重组 → 4 字节大端长度切帧 → Protobuf 解析），实时累计全队 DPS / HPS / 总伤害 / 总治疗；在启动页「启动」按钮下方可选择抓包引擎（启用/禁用）与网卡，启动截图器时同时开启抓包 |
| 伤害排行 | 独立排行弹窗，前三名自动加 🥇 / 🥈 / 🥉 奖牌，按第一名伤害归一化显示彩色占比进度条 |
| 统计表 | 玩家统计表（排名、UID、职业、流派、巡游强度、能力评分、总伤害、秒伤），点击玩家名打开独立详细窗口，含伤害明细与时间曲线图 |
| Buff 监控 | 重点 Buff（意志奥义 / 60 秒限制）监控、实时生效 Buff 列表与最近变动时间线 |
| 软弹弹问答时间 | 抓包识别题目与作答区，在游戏窗口内叠加遮罩显示题目 / 答案，站到 A / B 作答区自动语音播报「正确 / 错误」（支持自定义语音文件，缺省用系统 TTS 兜底） |
| 截图与画中画 | 5 种截图引擎（① WGC / ② PrintWindow / ③ DXGI / ④ BitBlt / ⑤ DWM），抓帧间隔可调；游戏切到后台时可置顶显示画中画；同时启动星痕共鸣（通过注册表寻找 WeGame） |
| 自动更新 | 固定引导器模型（单更新器 exe）：HMAC 签名令牌 + SHA256 校验 + 下载域名白名单 + 更新器哈希 pin 校验；更新器替换文件时跳过自身，随包附带的 `StarTrustDPS.update.exe.new` 由新主程序启动时按内容替换，失败自动回滚并保留 `config.json` 与 `Logs` |

## 下载安装

从 [Releases](https://github.com/TrustNTE/TrustStar/releases) 下载最新版本（以 `vX.Y.Z` 为例）：

| 文件 | 说明 |
|---|---|
| `TrustStar-setup-vX.Y.Z.exe` | 安装包（Inno Setup），默认安装到 `%LocalAppData%\TrustStar` |
| `TrustStar_vX.Y.Z.zip` | 绿色版 / 自动更新包（解压即用，自动更新下载的也是它；内含固定引导器更新器 `StarTrustDPS.update.exe` 与待替换副本 `StarTrustDPS.update.exe.new`） |

> Release 下载页只放上面两个文件；更新器 `StarTrustDPS.update.exe` 不单独发布，自动更新清单 `notice.json` 放在仓库 `main` 分支，在线读取，不打进 Release。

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

本地出发布包（主程序 + 固定版本更新器一起出）：

```powershell
dotnet publish src\StarTrustDPS\StarTrustDPS.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:Version=0.0.10 -p:FileVersion=0.0.10.0
```

产物在 `src\StarTrustDPS\bin\Release\net8.0-windows10.0.22621.0\win-x64\publish\`：主程序 `TrustStar-Trust与你同在！.exe`、更新器 `StarTrustDPS.update.exe` 与 `Assets\`（本地构建未注入 `UpdaterSha256`，`BuildAndCopyUpdater` 目标会按固定版本 `0.0.10` 同步发布更新器；发布版由 CI 两阶段构建注入哈希，见下文）。

## 发布与自动打包（GitHub Actions）

- 工作流：[`.github/workflows/publish.yml`](.github/workflows/publish.yml)
- 安装包脚本：[`setup.iss`](setup.iss)（Inno Setup，参考 TrustNTE 的打包脚本）

```powershell
# 版本号只由 tag 决定（v 前缀），例如 v0.0.11
git tag v0.0.11
git push origin v0.0.11
```

推送 `v*` tag 后，GitHub Actions（`windows-latest`）自动完成：

1. **第一阶段**：`dotnet publish` 单文件发布更新器 `StarTrustDPS.update.exe`（固定版本 `0.0.10`，不随主程序 tag 变化），算出它的 SHA256
2. **第二阶段**：`dotnet publish` 单文件发布主程序，并通过 `-p:UpdaterSha256=<更新器SHA256>` 把哈希注入主程序程序集元数据（`AssemblyMetadata("UpdaterSha256")`）
3. 把第一阶段产出的更新器拷进 `publish\`，整理更新包目录，并附带一份 `StarTrustDPS.update.exe.new`（主程序启动时按内容决定是否替换旧更新器）
4. 自检：主程序 exe 名 / 版本号正确；更新器 `FileVersion` 固定为 `0.0.10.0`；注入哈希与实际 `StarTrustDPS.update.exe` 的 SHA256 一致，且主程序中间程序集 DLL 里确实包含该哈希（CI 漏传 `-p:UpdaterSha256` 由 csproj 的 `RequireUpdaterSha256InCI` 守卫直接报错）
5. 把 `publish\` 打成更新包 `TrustStar_v{tag}.zip` 并计算 zip 的 SHA256（只写入 `notice.json`，不生成校验文件）
6. 用 Inno Setup 编译 `setup.iss` 生成安装包 `TrustStar-setup-{tag}.exe`
7. 生成 `notice.json`（只含主程序版本、说明、下载模板与 zip 的 SHA256，不配置增量清单字段）
8. 创建 GitHub Release 并只上传两个资产：更新包 zip、安装包 exe
9. 把 `notice.json` 提交回 `main` 分支（自动更新源）

也可以在 Actions 页面手动触发 `workflow_dispatch`：只编译打包并上传为 workflow artifact，不创建 Release、不提交 `notice.json`，用于发版前干跑验收。

### Release 产物

| 产物 | 命名（以 `vX.Y.Z` 为例） |
|---|---|
| 更新包 zip（在线更新下载用，内含主程序与固定更新器） | `TrustStar_vX.Y.Z.zip` |
| 安装包 exe | `TrustStar-setup-vX.Y.Z.exe` |

> Release 只有上面两个资产，不放 `.sha256` 校验文件、不放 `TrustStar_files.json` 等增量清单、也不放 `notice.json`；`notice.json` 只放在仓库 `main` 分支根目录，更新器 `StarTrustDPS.update.exe` 随 zip / 安装包分发。

`.gitignore` 已屏蔽本地生成的 `publish/`、`installer/`、`*.zip`、`*.exe` 等打包上传产物，仓库里只保留源码与配置，构建产物一律由 Actions 生成并发布到 Release。

### notice.json（自动更新清单）

在线地址：`https://raw.githubusercontent.com/TrustNTE/TrustStar/main/notice.json`

```json
{
  "version": "0.0.11",
  "release_note": "版本 v0.0.11 更新",
  "download_url_template": "https://github.com/TrustNTE/TrustStar/releases/download/v{version}/TrustStar_v{version}.zip",
  "sha256": {
    "0.0.11": "<zip 的 SHA256，小写十六进制>"
  }
}
```

更新流程（固定引导器模型，参考 TrustNTE）：

- 主程序启动 3 秒后 / 设置页「检查更新」读取仓库 `main` 的 `notice.json` → 版本号（主程序程序集版本）比远端旧 → 弹更新窗口
- 点「立即更新」：主程序用 HMAC-SHA256 令牌（主程序版本 / zip 下载地址 / zip 的 SHA256 / 30 分钟过期）唤起同目录的 `StarTrustDPS.update.exe`，并带 `--restart-from-pid=<主程序PID>`，随后主程序退出
- **更新器哈希校验（fail-closed）**：发布版主程序的程序集元数据里带 CI 注入的 `UpdaterSha256`，启动更新器前会计算 `StarTrustDPS.update.exe` 的 SHA256 并比对，不一致直接拒绝启动；本地开发构建未注入该值，跳过校验
- 更新器：单实例互斥锁 → 校验令牌（HMAC / 过期 / 域名白名单）→ 等主程序退出（最长 45 秒）→ 下载 zip → 校验 SHA256 → 校验 zip 结构（条目数 / 路径穿越 / 2GB 上限）→ 解压 → 逐文件备份到 `%ProgramData%\TrustStar\<安装目录哈希>\UpdateBackup\` 并原子替换（跳过 `config.json`、`StarTrustDPS.update.exe`、`Logs` 等）→ 任一文件失败按 journal 回滚
- 成功后点「启动主程序」打开新版本
- **更新器避免自我更新的冲突**：更新器版本固定 `0.0.10`，替换文件时跳过它自己（否则哈希变化会导致旧版主程序拒绝拉起更新器）；更新包内随附 `StarTrustDPS.update.exe.new`，新主程序启动时比对内容，不同则用它替换旧更新器、相同则保留
- 下载地址白名单见 `src\StarTrustDPS.Shared\Updating\UpdateToken.cs` 的 `IsAllowedUrl`（仅 https；`localhost` 允许 http 便于本地联调）
- 本地联调更新器（仅 Debug 构建支持 `--url/--sha256/--version` 参数）：`.\StarTrustDPS.update.exe --url=http://localhost:8000/TrustStar_v0.0.10.zip --sha256=<64位哈希> --version=0.0.10`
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
    ViewModels/                       Start / CaptureEngine / Ranking / PlayerStats / BuffMonitor / SoftballQuiz / Settings / ...
    Views/                            MainWindow + Pages + Windows + Controls
  StarTrustDPS.Update/                更新器（独立 WPF 程序，AssemblyName=StarTrustDPS.update）
```

## 素材与数据

- 玩家头像：按 `{玩家UID}.png|jpg|jpeg|webp|bmp` 放进 `Assets\Avatars\`，未命中时 UI 显示名字首字圆形占位
- 名称映射：`Assets\Data\玩家ID名字.csv`
- 软弹弹问答语音：`Assets\Data\softball\voice\` 下放 `correct.*` / `wrong.*`（说明见该目录 `说明.txt`）

## 免责声明

本项目仅供学习与技术交流使用，请勿用于商业用途或破坏游戏公平性。《星痕共鸣》游戏内素材（图标、字体等）版权归原权利方所有，如有侵权请联系删除。使用本工具产生的一切后果由使用者自行承担。