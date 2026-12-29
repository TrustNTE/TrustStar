# AGENTS.md — TrustStar AI 开发协作规范

> 本文件面向在本仓库中工作的 AI 编码助手，也适用于人类开发者。
> 修改代码前必须先读完本文件；需要完整的环境搭建、模块细节和发布流程时，阅读根目录 `PROJECT_REUSE_GUIDE.md`。
> 文档与代码冲突时，以**当前可编译源码**为准，其次是 `.github/workflows/publish.yml`，再次是模块内置文档，最后才是 README 和历史注释。

---

## 1. 项目速览

- **项目**：TrustStar（《星痕共鸣》伤害统计与队伍辅助工具），Windows 桌面端。
- **技术栈**：.NET 8（`net8.0-windows10.0.22621.0`）、WPF + WPF-UI、MVVM（CommunityToolkit.Mvvm）、原生 C++ 混合方案。
- **主程序 exe 名**：`TrustStar-Trust与你同在！.exe`（`AssemblyName` 含中文和感叹号，脚本和路径处理不要假设纯 ASCII 文件名）。
- **主要能力**：网卡抓包与协议解析、DPS/HPS 统计、截图与模板匹配、OCR、JS 自动化与调度器、键鼠录制回放、副本监控、模组组合计算（原生 DLL）、桌面分身、自动更新。
- **运行权限**：主程序请求 UAC 管理员权限（`app.manifest`）。网卡枚举、抓包、桌面分身失败时优先排查权限。

## 2. 环境与常用命令

环境要求：Windows x64、.NET 8 SDK、Visual Studio 2022（含“使用 C++ 的桌面开发”工作负载，用于原生模块）。所有命令默认在**仓库根目录**执行。

```powershell
# 还原并构建整个解决方案（日常验证就用这条）
dotnet build .\TrustStar.sln -c Debug

# 运行主程序（Debug）
dotnet run --project .\src\TrustStar\TrustStar.csproj

# 发布前构建检查
dotnet build .\TrustStar.sln -c Release

# 本地 Release 发布（单文件、自包含）
dotnet publish .\src\TrustStar\TrustStar.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true

# 手工重建原生模组计算核心（一般不需要：主程序 Build/Publish 会自动调用，带时间戳增量判断）
powershell -NoProfile -ExecutionPolicy Bypass -File .\native\ModuleOptimizer\build.ps1 -Configuration Release -Force
```

注意事项：

- 原生 DLL 输出到 `native/ModuleOptimizer/bin/x64/Release/TrustStar.ModuleOptimizer.Native.dll`，由 csproj 复制到主程序输出目录。**模组计算没有纯 C# 降级实现**，原生构建失败会直接导致该功能不可用。
- 本地发布时 csproj 会自动编译更新器并复制到发布目录；不要手工重复编译更新器塞进发布包（会破坏哈希一致性，见第 8 节）。
- 当前**没有独立测试项目**，`dotnet test` 不是已有测试套件；验证方式见第 9 节。

## 3. 仓库结构

```text
TrustStar.sln                  解决方案（3 个项目）
notice.json                    版本与更新公告；本地构建的版本号来源
setup.iss                      Inno Setup 安装包脚本
PROJECT_REUSE_GUIDE.md         完整复用/二次开发指南（细节以它为准）
src/
  TrustStar/                   主程序（WPF）
    App.xaml.cs                启动顺序、DI 容器构建、常驻服务解析
    Models/                    配置、协议、DPS、副本等业务模型
    ViewModels/                MVVM ViewModel
    Views/                     页面与窗口（XAML）
    Services/
      ServiceCollectionExtensions.cs   所有 DI 注册集中在这里
      Interfaces/              服务接口
      Implementations/         服务实现（日志、配置、更新、统计等）
      Capture/                 截图引擎与业务生命周期
      Protocol/                抓包解析（PacketProcessor、GameProto）
      Ocr/                     OCR 与模型定位
      Automation/              JS 宿主、调度器、宏、任务互斥
      ModuleOptimizer/         原生模组计算 P/Invoke 封装
    Assets/
      Data/                    副本方案等业务数据（JSON，随输出复制）
      Docs/                    软件内置文档（JS API、调度器、录制、快捷键等）
      Models/Ocr_Models/       OCR 模型（rec.onnx + rec.yml）
      RealtimeTriggers/        实时触发模板图片
    UserData/                  随包分发的用户数据模板（如版本活动）
  TrustStar.Shared/            主程序与更新器共享代码（含更新令牌/签名）
  TrustStar.Update/            更新器（独立 exe，稳定引导器）
native/ModuleOptimizer/        原生 C++ 模组计算核心（build.ps1 + src）
.github/workflows/publish.yml  两阶段发布流水线（先更新器哈希，后主程序）
```

新增资源文件时，必须确认它在 `TrustStar.csproj` 中有对应的 `Resource` / `None` / `Content` 复制规则，否则开发机正常、发布包缺文件。

## 4. 架构与编码约定

### 4.1 MVVM 与 DI

- 使用 CommunityToolkit.Mvvm 源生成器（`ObservableObject`、`RelayCommand` 等），遵循现有 ViewModel 写法。
- 服务、ViewModel、View 统一在 `ServiceCollectionExtensions.AddStarTrustServices()` 注册；典型组合：服务 Singleton + ViewModel Singleton + Page Transient。
- 生命周期要有理由：持有热键、事件订阅、录制或运行状态的服务用 Singleton 并实现可靠清理（`Dispose` / 退订）；每次进入需重置的页面可用 Transient。
- **需要启动即运行的后台服务，必须在 `App.xaml.cs` 显式解析**；不要依赖“用户打开过页面”作为初始化条件。不打开页面不代表后台服务没有订阅事件。

### 4.2 线程模型

- **抓包、截图等引擎回调不在 UI 线程**。事件订阅方负责用 `Dispatcher` 调度 UI 更新；后台事件处理器里不得直接操作 UI 元素或绑定属性。
- 高频事件注意节流与有界缓存：实体/增量字典要做过期清理，避免无限增长。

### 4.3 截图与视觉

- 截图帧（`FrameMatCaptured` 等）有明确生命周期：按现有模块的方式使用与释放，不要长期持有帧对象或跨帧复用 Mat。
- 视觉与点击统一使用 **1920×1080 逻辑坐标**，通过现有坐标归一化服务转换到实际客户区物理坐标；不要自己另写一套换算。明显偏离 16:9 的视口会导致模板和 ROI 失准。
- 新自动化业务必须处理：截图引擎未启动的引导（参考 `EngineGuard`）、`TriggerDemand` 申请/释放、`ICaptureBusinessModule.StopForCaptureEngineStopped()`、任务互斥与取消、停止时释放按键、游戏不在前台时走 `IForegroundInputGuard`。
- **功能入口/启动/预览/开关的前置判断只能由截图引擎判定**（`EngineGuard.IsReady` / `EngineGuard.EnsureReady()` → `ICaptureEngineService.IsRunning`），不得用抓包 `IDpsEngine.IsCapturing`、玩家状态、界面检测或 ViewModel 乐观状态作门槛，详见 4.6。
- 点击效果确认用 `IClickEffectVerifier` / `ClickEffectWatch`（基于点击后的新帧），不要靠固定 `Thread.Sleep` 或单次旧帧判断。
- OCR 成本高：轮询优先用模板、单点比色或小 ROI，不要每帧整屏 OCR。

### 4.4 抓包协议

- 新增事件的路径：`Models/` 定义模型 → `GameProto.cs` 解码必要字段 → `PacketProcessor.cs` 识别服务/方法/增量字段 → `IDpsEngine` 定义事件 → `DpsCaptureService` 转发。
- 只解实际需要的字段；换场景、停止抓包和 `Clear()` 时清理旧状态。
- 解析器必须考虑粘包、拆包、乱序、连接切换和 Zstd 压缩，不要只用“理想完整包”验证。

### 4.5 原生接口

- 修改 `native/ModuleOptimizer/src/module_optimizer_api.h` 的 ABI（结构体、函数签名）时，必须同步修改 C# 侧 `ModuleOptimizerNativeMethods.cs` / `NativeModuleOptimizer.cs` 的封送定义，并重建原生 DLL。
- 保持 x64 / Release 配置与现有调用约定一致。

### 4.6 功能入口与启停判断（最高优先级，唯一由截图引擎判定）

> 与 `PROJECT_REUSE_GUIDE.md` 顶部「功能入口与启停判断硬性规范」一致。

**一句话原则：所有“功能能不能进入 / 启动 / 开启 / 预览”的前置判断，只由截图引擎是否运行决定；其它状态一律不准作为门槛。**

- **唯一判定入口与事实来源**：统一先过 `EngineGuard.IsReady` / `EngineGuard.EnsureReady()`，底层只认 `ICaptureEngineService.IsRunning`（截图引擎服务单例的真实运行态）。
- **必须由截图引擎判定**的入口包括但不限于：DPS 统计（伤害排行窗口）、模组计算器窗口、副本监控页导航与启动/遮罩开关/预览/智能播报、实时触发开关、版本活动（异次元惩戒、软弹弹问答）、自动化（JS 脚本、调度器、录制回放）、驱动测试、开发者工具、图像编辑器热键。
- **禁止作为门槛**：`IDpsEngine.IsCapturing`（抓包状态）、`CaptureEngineViewModel.IsRunning` 等 ViewModel 显示态/乐观状态（必须镜像 `ICaptureEngineService.IsRunning`，不能反过来作为判定来源）、玩家状态/场景识别、OCR/主界面检测结果、窗口绑定/前台/进程状态。这些只允许用于界面信息展示或具体数据源说明；不得决定功能入口是否可用、按钮是否可点、流程是否启动。
  - 例外：具体数据模式确实以对应数据源为输入时（如「录制定位」需要抓包提供世界坐标），可在进入该模式时检查数据源是否就绪，但不得把该检查提前变成整个功能入口/启动按钮的门槛。
- **只要求截图引擎启动即可点击**：不得要求先进入游戏主界面、不得等待自动启动流程的界面检测结果；`CaptureEngineService.Start()` 只要求存在游戏窗口，自动启动流程检测到游戏窗口就应立即启动截图引擎。
- **界面运行态必须与服务事实一致**：底栏「截图引擎：运行中/未运行」、截图卡片按钮、托盘菜单等运行态一律读取 `ICaptureEngineService.IsRunning`（或其直接镜像），禁止“点击即运行中”；自动启动等待阶段只能显示「启动中/等待游戏窗口」，不能显示「运行中」。
- **副本监控**：遮罩显示/隐藏、定时刷新、预览、启动判断只看截图引擎运行状态（`ICaptureEngineService.IsRunning` / `EngineGuard.IsReady`），**不得再叠加 `IDpsEngine.IsCapturing` 条件**；抓包状态只用于副标题文案展示。

## 5. 日志硬性规范（最高优先级，必须遵守）

> 本节是日志的最高优先级约定，优先于其他文档、历史注释和上游项目写法。与 `PROJECT_REUSE_GUIDE.md` 顶部“日志功能硬性规范”一致。

**一句话原则：INFO 只告诉用户“实际执行了什么”；模板识别过程、点击目标详情和任何坐标一律放入 DEBUG；WARN 与 ERROR 必须完整收入日志并保留原级别。**

### 5.1 模板日志必须进 DEBUG

- 模板名称、路径、加载结果、找到/没找到、命中状态、相似度、阈值、ROI、匹配耗时等识别过程信息，**只写 DEBUG，不得写 INFO**。
- 每帧未命中属于正常识别过程，不要刷 WARN / ERROR；但模板缺失、ROI 越界、持续超时导致业务无法继续时，应按事实另写 WARN 或 ERROR。

### 5.2 坐标与点击目标必须进 DEBUG

- 逻辑/物理/屏幕/世界坐标、起终点、中心点、偏移量、命中框、坐标换算过程，只写 DEBUG。
- **INFO 严禁携带点击目标坐标**；WARN / ERROR 也不要用坐标刷屏，需要定位故障时在相邻 DEBUG 中记录完整目标与坐标。

```text
正确：INFO  ：点击“前往异次元活动”
      DEBUG ：点击目标=前往异次元活动，逻辑坐标=(1289,412)，物理坐标=(...)
错误：INFO  ：点击前往异次元活动，坐标=(1289,412)
```

### 5.3 INFO 只输出实际执行了什么

- 动作**先实际执行，再记录 INFO**；不得把“准备执行 / 计划执行 / 可能执行”写成已执行。
- 可写业务对象名（如 `按 M 键打开地图`），但不附坐标、ROI、模板名、相似度。
- 执行失败时不得再写表示成功的 INFO，应按事实写 WARN 或 ERROR。
- 遍历、轮询、逐帧识别、内部状态变化和调试数据不进 INFO。

### 5.4 作者未定义的 INFO，AI 不得凭空捏造

- 保留作者已有的 INFO 及触发时机；其中若夹带坐标或模板细节，把细节移到 DEBUG。
- **作者没写、没要求、没确认的 INFO，一律不得自行新增或编造文案**，也不得根据函数名猜测作者想输出什么。
- 任务确实需要新 INFO 时，必须先问作者：**在哪一步输出、输出什么文案、动作成功后还是调用后输出**。未确认前宁可不加。
- 不得以“补充可读性”“方便用户”“参考上游项目”为由绕过；文档、示例、测试里同样不得虚构作者已存在的 INFO。
- DEBUG / WARN / ERROR 也不得伪造执行结果，只记录真实发生的动作、状态和异常。

### 5.5 INFO、WARN、ERROR 都必须收入日志

- 日志收集、保存、检索不能只收集 DEBUG 或只收集 INFO；三类都必须纳入。
- WARN / ERROR 保留原级别，不得降级或改写成 INFO，也不能只写进 DEBUG。
- 审查日志功能时，至少验证一条 INFO、一条 WARN、一条 ERROR 都能被实际收集和查看。

### 5.6 使用现有日志通道，不要另造轮子

`ILogService`（`Services/Implementations/LogService.cs`）提供：

| 方法 | 通道 | 用途 |
|---|---|---|
| `LogInfo` / `Log` | INFO | 已实际执行的用户向动作 |
| `LogDebug` | DEBUG | 模板、坐标、堆栈等详细诊断 |
| `LogWarning` / `LogError` | WARN / ERROR | 警告与错误，保留级别 |
| `LogPacket` | PKT | 抓包报文摘要与解析诊断，独立开关 `PacketEnabled` |
| `LogCapture` | CAPTURE | 截图诊断，不受 Verbose/Packet 门控 |
| `LogDungeon` | DUNGEON | 副本高频事件，只写独立文件，不进主日志/日志窗口/遮罩 |

- DEBUG 受 `VerboseEnabled`（开发者模式）总闸控制：未开启时 `LogDebug` 直接返回，**看不到 DEBUG 是正常现象，不得因此把细节改写到 INFO**；排查时让用户开启开发者模式。
- 业务前缀保持统一（如 `[DPS]`、`[UPDATE]`、`[模组计算]`）；异常日志至少保留模块、操作和错误信息，需要堆栈时用 DEBUG。
- **不记录** Windows 密码、Mirror CDK、完整令牌、抓包原文等敏感信息。

## 6. 配置与用户数据

- 新配置写入 `Models/AppConfig.cs`，非法值兜底逻辑写入 `ConfigService`；保持对旧配置文件的兼容。
- 运行期用户数据（配置、日志、JS 脚本、宏、头像、更新备份等）有既定目录约定，详见 `PROJECT_REUSE_GUIDE.md` 第 5 章；**不要把运行期输出提交进 Git**。
- 副本方案数据在 `Assets/Data/DungeonMonitor/`，新增副本按现有 `profile.json` 结构并参考指南 7.2。

## 7. 内置说明文档（「文档」按钮）：写作与接线规范

为功能写软件内说明文档时，**样式和款式必须与现有文档一致**。动笔前先读 `src/TrustStar/Assets/Docs/mouse-drive.md` 和 `hotkey-guide.md` 作为样板。

### 7.1 文档样式（款式）

- 一级标题用 `# 功能名说明（星痕共鸣）`；开头先用一两句给出结论或默认推荐。
- 正文用 `##` 按选项 / 场景分节，节间用 `---` 分隔；列表短句，关键限制加粗（如 **游戏必须在前台**、**立即生效**）。
- 选项编号用 ①②③，与软件内文案一致（阅读器会把 1️⃣ 等 emoji 数字替换成圈号，直接写圈号即可）。
- 面向普通用户写“怎么用、什么时候不生效、怎么验证”，不写代码实现细节；需要时指到界面路径（「设置 → 实时触发 → …」）和可观察的日志关键字。
- 末尾保留 `## 注意` 节：生效时机、权限要求、常见不生效原因、建议先小范围测试。
- 文件为 UTF-8 Markdown；阅读器用 Markdig（AdvancedExtensions）+ WebView2 深色渲染，支持表格等扩展语法。`app://...` 链接会触发软件内部页面跳转，新增此类链接前确认跳转目标真实存在。

### 7.2 文件放置与复制

- 文档放 `src/TrustStar/Assets/Docs/*.md`；csproj 已有 `Assets\Docs\**\*` 通配复制规则，**新增 md 不需要改 csproj**。
- 运行时从 `程序输出目录/Assets/Docs/<文件名>` 读取；文件缺失时只显示调用方给的兜底提示，因此发布包必须包含文档。

### 7.3 调用（接线）方法

按现有两种形态选择，不要发明第三种：

1. **完整 Markdown 文档**（功能指南类）：
   - ViewModel 加 `[RelayCommand]`，调用静态方法 `DocViewerWindow.ShowDoc("标题", "xxx-guide.md", "文档缺失提示")`（`Views/Windows/DocViewerWindow.xaml.cs`：内部按 `AppDomain.BaseDirectory + Assets/Docs/文件名` 读 UTF-8 文件，Owner=主窗口，ShowDialog）。
   - 或自行读文件后经 `IWindowService.ShowDocViewerDialog(title, content)` 打开（可指定宿主窗口，避免置顶的分身窗口遮挡阅读器；参考 `ChildSessionWindowViewModel`、`HotKeySettingsPageViewModel`、`CaptureEngineViewModel.ShowMouseDriveHelp`）。
   - XAML 按钮参照 `Views/Components/CaptureEngineCard.xaml`：`<ui:HyperlinkButton Content="文档" Command="{Binding XxxHelpCommand}" />`。
2. **简短说明**（一两段文字即可讲清的设置项）：直接 `_dialog.ShowInfo("标题", "多行文本")`，不挂 md 文件；参考 `CaptureEngineViewModel.ShowCaptureHelp / ShowTriggerIntervalHelp / ShowPipHelp`。

JS API 文档是特例（`Helpers/Presentation/AiMod.cs`：嵌入资源优先、磁盘兜底、支持复制给 AI），新文档不要照搬这条链。

**写文档同样不得虚构**：文档中引用的功能、按钮、菜单路径和日志关键字必须在源码中真实存在；不确定行为时先读代码或问作者，不要凭想象写使用说明。

## 8. 版本、发布与自动更新

- **版本号不要手改进 csproj**：CI 通过 tag 传 `-p:Version`，本地构建自动读取根目录 `notice.json` 的 `version`。
- 更新器哈希采用**两阶段注入**：CI 先以固定版本 `0.0.10` 编译更新器、计算 SHA256，再通过 `-p:UpdaterSha256=...` 注入主程序（写入程序集元数据）。本地构建不注入 = 明确跳过校验。
- csproj 有 **CI fail-closed 守卫**：CI 环境漏传 `UpdaterSha256` 会直接构建失败。不要删除或绕过这个守卫。
- 主程序与更新器共用 `TrustStar.Shared` 中的对称签名密钥；改动 `UpdateToken` / 更新链路时主程序与更新器必须一起重新构建发布。
- 正式发布走 `.github/workflows/publish.yml`；安装包用 `setup.iss`（Inno Setup）。发布前确认 `notice.json` 当前版本存在对应 SHA256。
- 更新必须保留用户配置、日志、脚本、宏和头像；改动更新逻辑后按指南 10.4 / 10.5 做保留数据与本地联调验证。

## 9. 验证要求

- 每次修改后至少执行 `dotnet build .\TrustStar.sln -c Debug` 并保证通过；涉及发布链路时再验证 Release / publish。
- 没有现成测试套件：修改关键逻辑后，补充可重复的手工样本或新增测试工程；协议解析要用包含分片、乱序、Zstd 的实机样本。
- **编译通过 ≠ 游戏内功能有效**。服务 UUID、方法 ID、属性 ID、Buff/技能 ID、模板和 ROI 都随游戏版本变化；涉及这些内容的修改必须实机回归（含分辨率与场景切换）。
- 提交前自查：后台事件未直接操作 UI；截图/抓包/脚本/原生资源可停止并释放；配置兼容旧文件；新数据文件有复制规则；日志符合第 5 节；未把运行期输出、抓包样本或密钥加入 Git。

## 10. 安全红线

- 不把密钥、CDK、令牌、Windows 凭据写入代码、日志、文档或公开仓库。
- 抓包样本、玩家 UID、角色名和日志可能含隐私，不要直接上传到公开仓库或 issue。
- JS/文件 API 有目录限制与路径穿越防护（脚本目录、模板目录），修改相关代码时不得削弱这些防护。
- 不绕过更新签名校验与 CI 哈希守卫；不关闭现有安全校验来“让构建通过”。

## 11. 已知限制

- 无独立测试项目；GPU（OpenCL/CUDA）路径状态以指南 9.4 为准，不要假设可用。
- 异次元活动等自动化仍有未完事项（报名交互模板/ROI、部分移动接入、参数实机校准），见 `src/TrustStar/Assets/Docs/yiciyuan-guide.md` 末尾限制。
- 本工具与游戏版本强耦合，复用或修改前先确认目标游戏版本。

## 12. 文档地图

| 需求 | 文档 |
|---|---|
| 项目介绍 | `README.md` |
| 环境搭建、模块复用、发布更新、排错（最完整） | `PROJECT_REUSE_GUIDE.md` |
| JS 自动化 API | `src/TrustStar/Assets/Docs/JsApiReference.md` |
| 调度器 / 录制回放 / 快捷键 / 键鼠驱动 | `src/TrustStar/Assets/Docs/` 对应指南 |
| 写新的软件内说明文档 | 本文件第 7 章（样式 + 接线方法） |
| 桌面分身 | `src/TrustStar/Assets/Docs/child-session-guide.md` |
| 异次元活动与待办 | `src/TrustStar/Assets/Docs/yiciyuan-guide.md` |

**协作原则**：优先小步修改并即时构建验证；不确定作者意图时先问，不要猜测补全（尤其是 INFO 日志）；改动涉及本文或指南所述规则时，同步更新对应文档。
