# TrustStar（星痕共鸣）

《星痕共鸣》伤害统计、副本监控与自动化辅助工具 · C# / .NET 8 · WPF（WPF-UI 深色 FluentWindow）· 采用 MVVM 架构设计

[![Release](https://img.shields.io/github/v/release/TrustNTE/TrustStar)](https://github.com/TrustNTE/TrustStar/releases)
[![Publish](https://github.com/TrustNTE/TrustStar/actions/workflows/publish.yml/badge.svg)](https://github.com/TrustNTE/TrustStar/actions/workflows/publish.yml)
[![CNB](https://img.shields.io/badge/CNB-cnb.cool%2FTrustNTE%2FTrustStar-blue)](https://cnb.cool/TrustNTE/TrustStar)

## 功能特性

| 模块 | 说明 |
|---|---|
| 抓包与统计 | SharpPcap 抓取游戏 TCP 流量（IPv4 分片重组 → TCP 流重组 → 4 字节大端长度切帧 → Protobuf 解析），实时累计全队 DPS / HPS / 总伤害 / 总治疗；启动页可选择抓包引擎（启用/禁用）与网卡，启动截图器时同时开启抓包 |
| 伤害排行 | 独立排行弹窗，前三名显示奖牌，按第一名伤害归一化显示彩色占比进度条 |
| 玩家统计 | 玩家统计表（排名、UID、职业、流派、巡游强度、能力评分、总伤害、秒伤等），点击玩家名打开独立详情窗口，含伤害明细与时间曲线 |
| Buff 监控 | 重点 Buff（意志奥义 / 60 秒限制）监控、实时生效 Buff 列表与最近变动时间线 |
| 副本监控 | 按当前赛季副本方案识别首领技能与关键机制，支持语音播报、文字提示与智能播报配置，缺失技能可对照解包技能表补全 |
| 冒险索引 | 集中管理不稳定空间、自动钓鱼、任务追踪、自动采集与首领讨伐五个玩法模块，模块卡片默认收起并可展开查看详情 |
| 不稳定空间筛选器 | 按实时抓包识别卡尼曼试炼 / 镜中审判副本，至少勾选 2 个副本后启动筛选，支持自动战斗、通关计数与赛季商店购买配置（每通关 N 次购买一次，可优先购买本周限购商品） |
| 任务追踪 | 基于完整任务表（S5 与全量任务步骤）显示当前步骤、目标与距离，支持主界面按住 V 追踪；击败 / 破坏类步骤按规则处理离开载具（G）与自动战斗（H）切换 |
| 战斗监控台 | 工具箱入口打开集成大窗口：人物属性抓包与职业流派、Buff / 技能 / 赛季刻痕监控、关键触发监控与副本监控；游戏内遮罩由解包映射与实时抓包驱动，赛季刻痕只显示当前携带项，负面 Debuff 动态识别并同步替换 |
| 软弹弹问答 | 抓包识别题目与作答区，在游戏窗口内叠加遮罩显示题目 / 答案，站到 A / B 作答区自动语音播报「正确 / 错误」（支持自定义语音文件，缺省用系统 TTS 兜底） |
| 版本活动 / 异次元惩戒 | 活动时间窗自动运行异次元惩戒：主界面判断 → 前往嘉年华 → 异次元活动页 → 活动追踪导航 → 走到 NPC 咪夏旁 → 满足无人 / 报名冷却已过 / 在 NPC 旁三条件后按 F 报名 → 进入活动地图走到木桩旁等待开始 → 按技能循环输出 → 结束后返回 NPC 旁再次报名；非活动时间自动停下 |
| 实时触发 | 基于截图引擎与 UI 模板匹配的实时状态检测，支持触发语音播报与自定义触发规则，统一经窗口前台保护入口执行 |
| 截图与画中画 | 5 种截图引擎（WGC / PrintWindow / DXGI / BitBlt / DWM），抓帧间隔可调；游戏切到后台时可置顶显示画中画；支持查找并启动《星痕共鸣》（WeGame / 注册表） |
| 主界面判断与自救 | 模板匹配判断是否在主界面，匹配异常时按 ESC / P 键逐级重试，仍失败则截图 + OCR 保存现场并重启游戏，最多结束游戏窗口 2 次；全程只操作《星痕共鸣》窗口 |
| 窗口前台保护 | 所有模板点击、按键模拟、脚本/宏回放统一走前台保护：默认临时置顶游戏窗口，动作结束立即释放，避免抢占焦点或误点其他窗口；设置页可切换为暂停等待 |
| 工具箱 | 模组计算器、职业流派推荐、脚本 / 宏回放、活动日历等辅助工具，按抓包识别的当前职业与流派动态计算 |
| 自动更新 | 固定引导器模型（单更新器 exe）：HMAC 签名令牌 + SHA256 校验 + 域名白名单 + 更新器哈希 pin 校验；CNB 国内镜像优先、文件级增量更新，失败自动回退完整包；支持 GitHub Releases、Mirror酱、网盘与 QQ 群多通道 |

## 下载安装

国内玩家优先使用 **CNB 镜像**，访问慢时可任选其他通道：

| 渠道 | 地址 | 说明 |
|---|---|---|
| CNB 国内镜像 | <https://cnb.cool/TrustNTE/TrustStar> | 国内直连，Release 提供完整包，客户端内更新优先增量下载 |
| GitHub Releases | <https://github.com/TrustNTE/TrustStar/releases> | 开源主仓库，完整包下载页 |
| Mirror酱 | <https://mirrorchyan.com/zh/projects?rid=TrustStar> | 输入 CDK 高速更新 |
| QQ 群 | 群号 **554037350** · <https://qm.qq.com/q/hCqYILN8fS> | 群文件下载最新版 |
| 网盘 | 蓝奏云 / 夸克 / 百度 | 更新弹窗内一键打开 |

最新版本以 `vX.Y.Z` 为例：

| 文件 | 说明 |
|---|---|
| `TrustStar-setup-vX.Y.Z.exe` | 安装包（Inno Setup），默认安装到 `%LocalAppData%\TrustStar` |
| `TrustStar_vX.Y.Z.zip` | 绿色版 / 自动更新包（解压即用；内含固定引导器更新器 `TrustStar.update.exe` 与待替换副本 `TrustStar.update.exe.new`） |

> Release 下载页只放上面两个文件；更新器 `TrustStar.update.exe` 不单独发布，`notice.json` 放在仓库 `main` 分支根目录，不打进 Release。

运行前置：

- Windows 10 / 11 x64
- [Npcap](https://npcap.com/)：SharpPcap 抓包依赖，安装时勾选 **WinPcap API 兼容模式**
- 主程序 `app.manifest` 为 `requireAdministrator`，启动会弹 UAC（抓包与输入模拟需要管理员权限）

首次运行会在程序目录生成 `config.json` 与 `Logs\`。查看/读取项目内的图片或文件后请及时释放句柄，方便替换素材。

## 从源码运行

前置：.NET 8 SDK（或 VS 2022 17.8+ 打开 `TrustStar.sln`）

```powershell
dotnet build TrustStar.sln -c Debug
dotnet run --project src\TrustStar\TrustStar.csproj
```

本地出发布包（主程序 + 固定版本更新器一起出）：

```powershell
dotnet publish src\TrustStar\TrustStar.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:Version=0.0.14 -p:FileVersion=0.0.14.0
```

产物在 `src\TrustStar\bin\Release\net8.0-windows10.0.22621.0\win-x64\publish\`：主程序 `TrustStar-Trust与你同在！.exe`、更新器 `TrustStar.update.exe` 与 `Assets\`（本地构建未注入 `UpdaterSha256`；发布版由 CI 两阶段构建注入哈希，见下文）。

## 发布与自动打包（GitHub Actions）

- 发布工作流：[`.github/workflows/publish.yml`](.github/workflows/publish.yml)
- Mirror酱上传：[`.github/workflows/mirrorchyan_release.yml`](.github/workflows/mirrorchyan_release.yml)、[`.github/workflows/mirrorchyan_release_note.yml`](.github/workflows/mirrorchyan_release_note.yml)
- 安装包脚本：[`setup.iss`](setup.iss)（Inno Setup）

版本号由 tag 决定（`v` 前缀），例如 v0.0.14：

```powershell
git tag v0.0.14
git push origin v0.0.14
```

推送 `v*` tag 后，GitHub Actions（`windows-latest`）自动完成：

1. **第一阶段**：`dotnet publish` 单文件发布更新器 `TrustStar.update.exe`（固定版本，不随主程序 tag 变化），算出它的 SHA256
2. **第二阶段**：`dotnet publish` 单文件发布主程序，并通过 `-p:UpdaterSha256=<更新器SHA256>` 把哈希注入主程序程序集元数据（`AssemblyMetadata("UpdaterSha256")`）
3. 把第一阶段产出的更新器拷进 `publish\`，整理更新包目录，并附带一份 `TrustStar.update.exe.new`（主程序启动时按内容决定是否替换旧更新器）
4. 自检：主程序 exe 名 / 版本号正确；更新器 `FileVersion` 固定；注入哈希与实际 `TrustStar.update.exe` 的 SHA256 一致
5. 把 `publish\` 打成更新包 `TrustStar_v{tag}.zip` 并计算 zip 的 SHA256（只写入 `notice.json`，不生成额外校验文件）
6. 用 Inno Setup 编译 `setup.iss` 生成安装包 `TrustStar-setup-{tag}.exe`
7. 生成 `notice.json`（主程序版本、说明、下载模板、`download_urls`、`sha256`）
8. 创建 GitHub Release 并只上传两个资产：更新包 zip、安装包 exe
9. 把 `notice.json` 提交回 `main` 分支
10. 触发 `mirrorchyan_release.yml` 上传 zip / exe 到 Mirror酱，并触发 `mirrorchyan_release_note.yml` 同步更新日志（仅仓库所有者 `TrustNTE` 可运行，需要 `MirrorChyanUploadToken` Secret）

也可以在 Actions 页面手动触发 `workflow_dispatch`：只编译打包并上传为 workflow artifact，不创建 Release、不提交 `notice.json`，用于发版前干跑验收。

### Release 产物

| 产物 | 命名（以 `vX.Y.Z` 为例） | MirrorChyan 匹配 |
|---|---|---|
| 更新包 zip（在线更新下载用，内含主程序与固定更新器） | `TrustStar_vX.Y.Z.zip` | RID `TrustStar` · os `win` · arch 空 |
| 安装包 exe | `TrustStar-setup-vX.Y.Z.exe` | RID `TrustStar` · os `win` · arch `x64` |

> Release 只有上面两个资产，不放 `.sha256`、不放 `files.json`、也不放 `notice.json`；`notice.json` 只放在仓库 `main` 分支根目录，更新器 `TrustStar.update.exe` 随 zip / 安装包分发。

`.gitignore` 已屏蔽本地生成的 `publish/`、`installer/`、`*.zip`、`*.exe` 等打包上传产物，仓库里只保留源码与配置，构建产物一律由 Actions 生成并发布到 Release。

## 自动更新

### notice.json

客户端主源为 CNB（`https://cnb.cool/TrustNTE/TrustStar/-/git/raw/main/notice.json`），失败时回退 GitHub raw（`https://raw.githubusercontent.com/TrustNTE/TrustStar/main/notice.json`）：

```json
{
  "version": "0.0.14",
  "release_note": "版本 v0.0.14 更新",
  "download_url_template": "https://cnb.cool/TrustNTE/TrustStar/-/releases/download/v{version}/TrustStar_v{version}.zip",
  "cnb_download_url_template": "https://cnb.cool/TrustNTE/TrustStar/-/releases/download/v{version}/TrustStar_v{version}.zip",
  "download_urls": {
    "github": "https://github.com/TrustNTE/TrustStar/releases/download/v{version}/TrustStar_v{version}.zip",
    "cnb": "https://cnb.cool/TrustNTE/TrustStar/-/releases/download/v{version}/TrustStar_v{version}.zip"
  },
  "sha256": {
    "0.0.10": "<历史版本 zip 的 SHA256>",
    "0.0.14": "<zip 的 SHA256，小写十六进制>"
  },
  "manifest": {
    "url": "https://cnb.cool/TrustNTE/TrustStar/-/git/raw/<updates分支commit>/files.json",
    "sha256": "<files.json 的 SHA256，小写十六进制>"
  }
}
```

### 更新入口与降级

- 更新弹窗提供：**从国内镜像更新（CNB）**、**GitHub Releases（浏览器打开）**、**Mirror酱**、**网盘加速下载**、**QQ 群更新**，底部「跳过此版本 / 不再提示 / 取消」
- 主程序启动 3 秒后 / 设置页「检查更新」检查更新 → 版本号比远端旧 → 弹窗 → 点 CNB「立即更新」拉起同目录 `TrustStar.update.exe` 并退出主程序
- 主程序生成两个 HMAC-SHA256 签名令牌（主程序版本 / 地址 / SHA256 / 30 分钟过期）：
  - 有 `manifest` 时：`-I --source cnb --manifest="<files.json 清单令牌>" --fallback="<完整 zip 令牌>"`
  - 无 `manifest` 时（GitHub 兜底通知）：`-I --source cnb --manifest="<完整 zip 令牌>"`
- 更新器先校验令牌（HMAC / 过期 / 域名白名单，CNB 与 GitHub 域名均放行），有清单时按清单逐文件比对本地 SHA256，**只下载变化文件**；清单下载、校验、增量任一步失败都自动回退完整包（优先清单内 `full`，其次 `--fallback` 令牌）
- 发布版主程序启动更新器前会校验 `TrustStar.update.exe` 的 SHA256（`UpdaterSha256`，fail-closed）；本地开发构建未注入该值则跳过
- 更新器：单实例互斥锁 → 等主程序退出（最长 45 秒）→ 下载 / 校验 SHA256 → 校验 zip 结构 → 解压 → 逐文件备份到 `%ProgramData%\TrustStar\<安装目录哈希>\UpdateBackup\` 并原子替换（跳过 `config.json`、`TrustStar.update.exe`、`TrustStar.update.pdb` 与 `Logs` / `UserData` / `Data` 等目录，但不跳过 `TrustStar.update.exe.new`）→ 失败按 journal 回滚
- 更新包附带 `TrustStar.update.exe.new`，新主程序启动时比对内容，不同则替换旧更新器、相同则保留

### CNB 旁路清单式增量发布

- 流水线配置：[`.cnb.yml`](.cnb.yml)（每天 04:17 定时 + 手动运行 + API 触发）
- 发布脚本：[`tools/cnb/publish_incremental.py`](tools/cnb/publish_incremental.py)
- 仓库采用单仓库双分支双通道：
  - `main`：源码 + `notice.json`
  - `updates`（orphan 分支）：根目录 `files.json` 清单 + `v{version}/files/...` 只存放每个版本相对上一版**变化**的文件
  - `Releases`：只放完整包 zip 与安装包 exe
- 流水线流程：读取 GitHub 最新 Release → 在 CNB 创建对应 tag / Release 并同步 zip + exe → 解压完整包计算逐文件 SHA256 → 与 `updates` 上一版 `files.json` 比对 → 只推送变化文件到 `updates` 分支并提交新版 `files.json` → 用固定 commit raw 地址与清单哈希回写 CNB `main` 的 `notice.json`
- 首次建立基线：`python tools/cnb/publish_incremental.py --cnb-token "$CNB_TOKEN" --seed-only --version 0.0.12`
- 注意：v0.0.12 及更早版本的旧更新器未放行 `cnb.cool` 域名且不支持 `--fallback`，需要手动升级一次到 v0.0.13 或更新版本后，后续新版本才会走 CNB 增量更新

## 目录结构

```
TrustStar.sln
setup.iss                             Inno Setup 安装包脚本
.cnb.yml                              CNB 流水线：CNB Release 同步 + updates 增量清单
.github/workflows/publish.yml         GitHub Actions：编译 → 打包 → Release → 触发 Mirror酱
.github/workflows/mirrorchyan_*.yml   Mirror酱上传与更新日志同步
tools/cnb/publish_incremental.py      CNB 旁路清单式增量发布脚本
notice.json                           自动更新清单（main 分支根目录）
src/
  TrustStar.Shared/                  主程序与更新器共用：更新令牌签名/校验、notice.json 模型
  TrustStar/                         主程序（WPF，采用 MVVM 架构设计）
    Assets/                           字体 MiSans、LOGO、Data（技能/职业/Buff/玩家名/题库）、Icons、Profession、RealtimeTriggers
    Models/                           AppConfig、DPS / Buff / 问答 / 更新模型
    Services/                         抓包、协议解析、统计、截图引擎、OCR、自救、前台保护、实时触发、副本监控、活动自动化、更新、日志/配置
    ViewModels/                       Start / CaptureEngine / Ranking / PlayerStats / BuffMonitor / SoftballQuiz / DungeonMonitor / Yiciyuan / VersionActivity / RealtimeTrigger / Toolbox / Settings
    Views/                            MainWindow + Pages + Windows + Controls（含 UpdateWindow）
  TrustStar.Update/                  更新器（独立 WPF 程序，AssemblyName=TrustStar.update）
```

## 素材与数据

- 玩家头像：按 `{玩家UID}.png|jpg|jpeg|webp|bmp` 放进 `Assets\Avatars\`，未命中时 UI 显示名字首字圆形占位
- 名称映射：`Assets\Data\玩家ID名字.csv`
- 软弹弹问答语音：`Assets\Data\softball\voice\` 下放 `correct.*` / `wrong.*`（说明见该目录 `说明.txt`）
- 模板图片统一放在 `Assets\RealtimeTriggers\` 对应子目录，按「用途_图片名.bmp」命名，并确保复制到输出目录

## 免责声明

本项目仅供学习与技术交流使用，请勿用于商业用途或破坏游戏公平性。《星痕共鸣》游戏内素材（图标、字体等）版权归原权利方所有，如有侵权请联系删除。使用本工具产生的一切后果由使用者自行承担。