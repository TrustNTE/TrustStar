# AGENTS.md — TrustStar AI 开发协作规范

> 本文件面向在本仓库中工作的 AI 编码助手，也适用于人类开发者。
> 修改代码前必须先读完本文件；需要完整的环境搭建、模块细节和发布流程时，阅读根目录 `PROJECT_REUSE_GUIDE.md`。
> 文档与代码冲突时，以**当前可编译源码**为准，其次是 `.github/workflows/publish.yml`，再次是模块内置文档，最后才是 README 和历史注释。
> **交付红线速览**：生成/修改代码必须覆盖空值、参数越界、IO 异常三类边界，用 `try-catch` 明确处理异常且严禁吞错；.NET 8 下编译零警告；核心逻辑必须补单元测试验证异常分支；**严禁 UI 阻塞**；遇到无法解决的问题、规范冲突或意图不明时必须主动问作者（详见 4.7～4.11 与第 9 节）。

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

# 单元测试（新增/修改核心逻辑后必跑；首次需按 4.10 建立测试工程）
dotnet test .\TrustStar.sln -c Debug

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
- 仓库基线当前**未内置独立测试项目**；但新增或修改核心逻辑必须按 4.10 补齐自动化单元测试（首次需要时新建测试工程），不得以“原仓库没有测试”为由省略。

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
- 后台事件处理器本身也不得做长耗时阻塞；投递 UI 更新优先用 `Dispatcher.BeginInvoke` 并合并高频快照，严禁后台 `Dispatcher.Invoke` 与 UI 等待后台任务形成死锁。
- **严禁 UI 线程阻塞**：耗时 IO、网络、OCR/计算和同步等待一律移出 UI 线程（详见 4.7）。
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
- 新增/修改解码、流重组与增量处理核心逻辑时，按 4.10 补空缓冲区、截断/非法长度、乱序边界、解压/解码异常等单元测试；实机样本回归不能替代异常分支单测。

### 4.5 原生接口

- 修改 `native/ModuleOptimizer/src/module_optimizer_api.h` 的 ABI（结构体、函数签名）时，必须同步修改 C# 侧 `ModuleOptimizerNativeMethods.cs` / `NativeModuleOptimizer.cs` 的封送定义，并重建原生 DLL。
- 保持 x64 / Release 配置与现有调用约定一致。
- C# 封送入口必须先校验空指针/空数组、缓冲区长度、组合数和线程数等边界，避免越界参数进入原生层；这些校验与异常映射按 4.10 补单元测试。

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

### 4.7 UI 线程严禁阻塞与窗口拖动（硬性规范）

> 详细条款与 `PROJECT_REUSE_GUIDE.md` 顶部「UI 线程与窗口拖动硬性规范」一致。核心红线：**严禁 UI 阻塞，任何耗时或依赖外部资源的操作都不准在 UI 线程同步执行。**

- **UI 线程只做界面工作**：只处理布局、数据绑定与轻量属性更新；任何可能超过单帧预算（约 16 ms）或受外部资源速度影响的调用，一律移出 UI 线程。
- **UI 线程禁止的写法**（包括 ViewModel 命令、属性 setter、窗口事件、`DispatcherTimer.Tick`）：
  - `.Result`、`.Wait()`、`GetAwaiter().GetResult()`、`Task.WaitAll` 等同步等待 `Task` / `ValueTask`；
  - `Thread.Sleep`、同步大文件/配置/日志读写、同步网络请求与下载、`Process.WaitForExit()`、循环 OCR/模板匹配、原生模组批量计算、大对象压缩解压与哈希；
  - 持锁做 IO 或等待外部回调；后台线程 `Dispatcher.Invoke` 同步等待 UI 同时 UI 又在等该后台任务的死锁组合。
- **正确异步模式**：
  - `async`/`await` 全链路传递 `CancellationToken`（关联窗口关闭、页面离开、任务停止与取消），网络/外部等待设超时；
  - 文件、流、HTTP 使用真正异步 API（传 `CancellationToken`），禁止“同步方法套 `Task.Run` 假装异步 IO”；
  - 纯 CPU 密集任务放 `Task.Run(..., ct)` 并内部响应取消；服务层不需要 UI 上下文时用 `ConfigureAwait(false)`；UI 更新通过自然 `await` 上下文或 `Dispatcher.BeginInvoke` 回到 UI 线程；
  - `DispatcherTimer.Tick` 与 UI 事件必须短且有重入保护；高频进度/快照先节流合并，只向 Dispatcher 投递最新状态；
  - `async void` 仅限 XAML/控件事件处理器，方法体必须自带 `try-catch` 明确捕获并记录异常；禁止在 `Task.Run` 中直接创建或操作依赖 UI 线程的 WPF `DispatcherObject`，跨线程共享仅限已冻结或文档明确允许跨线程访问的对象。
- **模态对话框不等于可以夹杂阻塞调用**：WPF `ShowDialog()` 会运行嵌套消息循环，本身不同于 `DragMove()` 造成的 UI 冻结；但只能展示已加载内容并等待用户交互，调用前后不得同步执行文件/网络 IO 或重计算，后台自动化状态机不得靠模态对话框等待推进。
- **禁止用阻塞式模态拖动**：WPF 窗口标题栏/顶栏拖动不得调用 `Window.DragMove()`，也不要用 `SendMessage(WM_NCLBUTTONDOWN, HTCAPTION)` 等会一直占住 UI 线程直到松手的同步拖动循环。拖动期间 Dispatcher 里的排行刷新、绑定更新、`DispatcherTimer` 都会排队到松手后才处理，表现就是拖动发木、松手才刷新。
- **拖动统一走非阻塞实现**：鼠标按下时捕获鼠标并记录窗口/光标位置，`MouseMove` 中直接调用 `SetWindowPos` 移动（`SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE`），`MouseLeftButtonUp` 和 `LostMouseCapture` 结束拖动；双击最大化/还原保持可用。参考 `Views/Windows/RankingWindow.xaml.cs`。
- **拖动期间暂停高频 UI 工作**：拖动开始先暂停数据刷新定时器和点击穿透/命中测试轮询，并在数据源派发前拦截（例如排行用 `volatile` 暂停标志，不能只在 UI 回调里判断，否则 `Dispatcher.BeginInvoke` 仍会积压）；松手后恢复并只补一次最新快照。窗口关闭或拖动异常中断时（用 `finally` 兜底）也必须恢复暂停状态。
- **透明窗口更要注意性能**：`AllowsTransparency="True"` + `WindowStyle="None"` 的透明分层窗口合成成本高；拖动/调整大小期间不要执行逐帧重排或全量刷新（如每帧重算字体缩放、列宽、重建列表）。新增可拖动窗口按上述方式实现，避免再次阻塞 UI 线程。
- **验收标准**：慢 IO、文件占用、网络超时、大图 OCR/计算、连续切页、窗口拖动、取消任务与关闭窗口时，UI 必须持续响应鼠标键盘、重绘与退出；异常或取消后资源、租约、暂停标志与按键状态均正确恢复。

### 4.8 边界条件与异常处理（严禁吞错）

> 详细规范与 `PROJECT_REUSE_GUIDE.md` 顶部「代码健壮性、异常处理与零警告硬性规范」一致。

**生成的代码必须显式覆盖三类边界：**

1. **空值**：覆盖可空入参/返回值、反序列化为 `null` 或缺字段、集合为 `null` 或含 `null` 元素、字典键缺失、空 `Span`/缓冲区、`IntPtr.Zero`。开启并如实使用可空注解，公共入口用 `ArgumentNullException.ThrowIfNull` / `ArgumentException.ThrowIfNullOrWhiteSpace` 或明确契约校验；**严禁滥用 `!` 或 `default!` 掩盖空引用**。空集合与 `null` 的返回/抛出策略按接口契约统一。
2. **参数越界**：覆盖索引/切片/偏移/长度、数量上限、阈值/超时/间隔范围、非法枚举值、ROI 负坐标或超出帧宽高、P/Invoke 与原生参数限制（如模组组合数、4095 模组上限、1000 结果上限等既有契约）。代码调用方传错参数默认 fail-fast 抛 `ArgumentOutOfRangeException` 等参数异常，不得让越界值进入原生层、非托管内存或输入点击；配置文件等外部非法值由 `ConfigService` 夹取/迁移/回退默认，不导致进程崩溃。
3. **IO 异常**：考虑文件/目录不存在（`FileNotFoundException` / `DirectoryNotFoundException`）、无权限（`UnauthorizedAccessException`）、文件占用/磁盘满/读写失败（`IOException`）、路径过长或非法（`PathTooLongException` 等）以及配置损坏（`JsonException`）。流和句柄用 `using`/`await using` 释放，异步读写传 `CancellationToken`；保存沿用“临时文件 + 替换”避免半文件；读取失败不得把损坏文件静默当默认值再覆盖写回。

**`try-catch` 与日志/清理规则：**

- 在**有能力处理的边界**捕获**具体异常类型**，按具体到宽泛排列；优先入口校验，不拿宽泛 `try-catch` 代替参数检查。
- **严禁吞错**：禁止空 `catch {}`、无事实记录地 `return null/false/default`、捕获后写成功 INFO 或继续推进状态机、只写 DEBUG 就丢弃致命故障。
- 捕获后必须明确落在以下语义之一：**降级恢复**（记 WARN/ERROR 并返回契约内的安全结果）、**语义包装抛出**（`throw new XxxException("上下文", ex)` 保留 `InnerException`）或**原样重抛**（`throw;`，禁止 `throw ex;` 丢堆栈）。
- `catch (Exception ex)` 只允许在进程、独立后台任务宿主、UI 命令/事件的最外层兜底，且必须记 ERROR、不伪造成功、清理/隔离状态；普通业务方法不得用它掩盖具体分支。
- `OperationCanceledException`（令牌已取消）单独处理：清理后按取消流程结束或原样抛出，**不记 ERROR、不做故障重试**。
- 释放按键、撤销临时置顶、释放帧/`Mat`/租约、恢复 UI 暂停标志等清理放 `finally` 或 `using`/`await using`；fire-and-forget 后台任务必须用托管包装在内部观察并记录异常，禁止裸 `_ = Task.Run(...)` 让异常无人接收。
- 日志遵守第 5 节：异常记录模块与操作事实，需要堆栈放 DEBUG，不输出密钥、令牌、抓包原文等敏感信息；新增 INFO 仍需作者确认。

### 4.9 .NET 8 编译零警告（硬性验收线）

- 保持 `<Nullable>enable</Nullable>`，在 .NET 8 SDK 下 `dotnet build .\TrustStar.sln -c Debug` 与 `dotnet build .\TrustStar.sln -c Release` 均必须 **0 Warning(s)、0 Error(s)**。
- 不得遗留或引入 CS86xx 可空警告、CS4014 未等待异步调用、CS1998（`async` 方法没有 `await`）、未使用字段/变量、`Obsolete` 过时 API 等警告；缺少返回路径等编译错误同样必须清零。新增测试项目执行相同标准。
- **禁止靠压制手段凑零警告**：不得擅自扩大 `<NoWarn>`（现有 `CA1416;WFAC010` 基线不扩大）、添加 `#pragma warning disable`、滥用 `!` / `default!` 或无理由 `_ =` 丢弃任务。
- 若第三方依赖或范围外存量代码导致无法清零，或修复需要改动公共接口契约，**主动询问作者**后再决定，不得私自降低标准。

### 4.10 核心逻辑单元测试（异常分支必测）

> 详细规范与 `PROJECT_REUSE_GUIDE.md` 顶部「单元测试与异常分支验证硬性规范」一致。

- **适用范围**：凡新增或修改核心逻辑（协议解码/流重组、统计与配置计算、配置校验迁移、文件与路径安全、模组筛选/评分参数、更新清单/哈希/版本比较、自动化状态机与重试取消兜底等），**必须补对应自动化单元测试**。纯逻辑优先抽成不依赖 WPF `Dispatcher`、静态单例、真实游戏窗口或原生 DLL 的纯函数/可注入服务。
- **覆盖矩阵**：正常主路径 + 空值、参数越界、IO 异常三类边界 + 本次涉及的其余异常分支与 `OperationCanceledException` 取消路径。异常用例必须断言**具体异常类型**与**异常副作用**（无半写文件、无部分状态提交、资源/锁/租约释放、按契约降级或重抛）；禁止恒真断言或只测“不抛异常”。只测 Happy Path 视为未完成。修复 Bug 优先先写复现测试再修复。
- **测试工程**：仓库基线当前无独立测试项目；首次需要时新建 `tests/TrustStar.Tests/TrustStar.Tests.csproj`（推荐 xUnit + `Microsoft.NET.Test.Sdk`）并用 `dotnet sln` 加入 `TrustStar.sln`，开启 `<Nullable>enable</Nullable>` 并保持零警告。纯托管逻辑目标框架优先 `net8.0`；确需引用 WPF 类型才用 `net8.0-windows10.0.22621.0`，避免依赖 UI 消息泵。
- **测试隔离**：外部依赖用接口 fake/stub；文件 IO 使用独立临时目录（`Path.GetTempPath()` + GUID 子目录）并在 `finally`/`Dispose` 清理，严禁触碰真实 `config.json`、`Logs/`、`UserData/`、`UDP/`；不得依赖管理员权限、在线游戏或固定 `Thread.Sleep` 竞态。
- **执行与汇报**：运行 `dotnet test .\TrustStar.sln -c Debug`（或指定测试 csproj），如实汇报通过/失败/跳过数量。未实际运行不得声称通过；环境或原生依赖阻塞时报告命令、报错并主动问作者，禁止删测试、无理由 `Skip` 或弱化断言蒙混过关。

### 4.11 遇到问题主动问作者（禁止猜测与硬绕）

- **先自查再提问**：方法签名、调用链、DI 生命周期、现有字段等可直接从源码和文档核实的事实，先自行查证，不把本可自查的问题丢给作者。
- **一旦遇到以下情况，必须主动问作者，不得自行拍板或隐瞒**：
  - 需求、验收标准或异常兜底策略不明确（重试/降级/默认值/中止怎么选，超时/重试参数多少合理）；
  - 本文、`PROJECT_REUSE_GUIDE.md`、内置文档与代码行为冲突，或必须突破现有硬性规范才能完成任务；
  - 需要改动公共接口/事件契约、配置结构兼容性、C ABI、更新令牌/签名/哈希规则、全局生命周期，或需要大范围重构才能补单测；
  - 需要压制警告、放宽安全校验、删除/跳过测试，或执行删除/覆盖用户数据等高风险操作；
  - 新增 INFO 的**输出位置、文案、触发时机**（与 5.4 一致）；
  - 编译/单测/原生构建/UI 卡死问题经针对性排查仍无法定位，或**同一问题连续尝试 2 次仍无实质进展**；
  - 缺少 MSVC/Npcap/管理员权限/实机游戏/特定样本等验证条件，导致规定验收无法完成。
- **提问方式**：给出 ① 阻塞点与位置（`文件:行号`、期望 vs 实际）② 报错原文/最小复现（脱敏）③ 已查证和已尝试的方案及结论 ④ 2～3 个可选方案、影响与推荐项，最后明确请作者拍板的问题。禁止伪造“作者已同意”，禁止反复盲改碰运气。
- **等待与落地**：等待期间可继续与未决决策无依赖的安全工作；依赖该决策的代码不得擅自落地。作者确认后，将关键契约同步进代码注释、单元测试和相关文档。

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
   - **新增/修改代码的标准接法**：ViewModel 使用 `[RelayCommand]` 标注的 `async Task` 方法，先 `await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken)` 异步读取并按 4.8 处理 IO 异常，回到 UI 上下文后再调用 `IWindowService.ShowDocViewerDialog(title, content, owner)` 展示（可指定宿主窗口，避免置顶的分身窗口遮挡阅读器；参考 `ChildSessionWindowViewModel`、`HotKeySettingsPageViewModel`）。
   - `DocViewerWindow.ShowDoc("标题", "xxx-guide.md", "文档缺失提示")` 是**存量同步便捷入口**（内部 `File.ReadAllText` + `Dispatcher.Invoke` + `ShowDialog`），保留用于既有调用，但不得把它当作非阻塞范例照搬到新的 UI 命令中。若需将它改造成异步公共 API，属于接口/调用链调整，先按 4.11 询问作者。
   - XAML 按钮参照 `Views/Components/CaptureEngineCard.xaml`：`<ui:HyperlinkButton Content="文档" Command="{Binding XxxHelpCommand}" />`。
2. **简短说明**（一两段文字即可讲清的设置项）：直接 `_dialog.ShowInfo("标题", "多行文本")`，不挂 md 文件；参考 `CaptureEngineViewModel.ShowCaptureHelp / ShowTriggerIntervalHelp / ShowPipHelp`。

JS API 文档是特例（`Helpers/Presentation/AiMod.cs`：嵌入资源优先、磁盘兜底、支持复制给 AI），新文档不要照搬这条链；其中若涉及磁盘兜底读取，同样必须遵守 4.7 的 UI 非阻塞与 4.8 的 IO 异常处理要求。

**写文档同样不得虚构**：文档中引用的功能、按钮、菜单路径和日志关键字必须在源码中真实存在；不确定行为时先读代码或问作者，不要凭想象写使用说明。

## 8. 版本、发布与自动更新

- **版本号不要手改进 csproj**：CI 通过 tag 传 `-p:Version`，本地构建自动读取根目录 `notice.json` 的 `version`。
- 更新器哈希采用**两阶段注入**：CI 先以固定版本 `0.0.10` 编译更新器、计算 SHA256，再通过 `-p:UpdaterSha256=...` 注入主程序（写入程序集元数据）。本地构建不注入 = 明确跳过校验。
- csproj 有 **CI fail-closed 守卫**：CI 环境漏传 `UpdaterSha256` 会直接构建失败。不要删除或绕过这个守卫。
- 主程序与更新器共用 `TrustStar.Shared` 中的对称签名密钥；改动 `UpdateToken` / 更新链路时主程序与更新器必须一起重新构建发布。
- 正式发布走 `.github/workflows/publish.yml`；安装包用 `setup.iss`（Inno Setup）。发布前确认 `notice.json` 当前版本存在对应 SHA256。
- 更新必须保留用户配置、日志、脚本、宏和头像；改动更新逻辑后按指南 10.4 / 10.5 做保留数据与本地联调验证。

## 9. 验证要求

- **零警告编译**：每次修改后至少执行 `dotnet build .\TrustStar.sln -c Debug` 并确保 **0 警告、0 错误**；交付前还需验证 `dotnet build .\TrustStar.sln -c Release` 为 0 警告、0 错误，涉及发布链路时再验证 publish。不得通过扩大 `<NoWarn>` 或 `#pragma` 压警告（见 4.9）。
- **单元测试必跑**：新增或修改核心逻辑必须按 4.10 补齐单元测试并实际运行 `dotnet test .\TrustStar.sln -c Debug`（或指定测试 csproj），覆盖正常路径、空值/参数越界/IO 异常及异常分支；汇报真实测试数量与结果，失败或未运行必须如实说明并主动问作者。
- 协议解析除单元测试外，仍需用包含分片、乱序、Zstd 的实机样本做回归。
- **编译通过 ≠ 游戏内功能有效**。服务 UUID、方法 ID、属性 ID、Buff/技能 ID、模板和 ROI 都随游戏版本变化；涉及这些内容的修改必须实机回归（含分辨率与场景切换）。
- 提交前自查：
  - [ ] 后台事件未直接操作 UI；耗时 IO/网络/计算已异步化或移出 UI 线程，无 `.Result`/`.Wait()`/`Thread.Sleep` 等 UI 阻塞；
  - [ ] 窗口拖动未阻塞 UI 线程（见 4.7，禁止 `DragMove()` 等同步模态拖动）；
  - [ ] 已覆盖空值、参数越界、IO 异常三类边界；`try-catch` 捕获具体异常且未吞错，`finally`/`using` 清理资源，取消不记故障；
  - [ ] .NET 8 Debug / Release 编译零警告，未靠压制警告达标；
  - [ ] 核心逻辑单元测试覆盖异常分支并已实际运行通过；
  - [ ] 截图/抓包/脚本/原生资源可停止并释放；配置兼容旧文件；新数据文件有复制规则；日志符合第 5 节；
  - [ ] 未把运行期输出、抓包样本或密钥加入 Git；遇到的问题与意图不明点均已主动向作者确认。

## 10. 安全红线

- 不把密钥、CDK、令牌、Windows 凭据写入代码、日志、文档或公开仓库。
- 抓包样本、玩家 UID、角色名和日志可能含隐私，不要直接上传到公开仓库或 issue。
- JS/文件 API 有目录限制与路径穿越防护（脚本目录、模板目录），修改相关代码时不得削弱这些防护。
- 不绕过更新签名校验与 CI 哈希守卫；不关闭现有安全校验来“让构建通过”。

## 11. 已知限制

- 仓库基线无独立测试项目（新增/修改核心逻辑仍须按 4.10 新建测试工程并补测）；GPU（OpenCL/CUDA）路径状态以指南 9.4 为准，不要假设可用。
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

**协作原则**：优先小步修改并即时做零警告构建验证；先自行查证代码事实，一旦遇到问题、规范冲突或作者意图不明，立即主动问作者并附方案选项，绝不猜测补全、隐瞒报错或硬绕（INFO 日志、异常策略、警告压制、契约变更尤其如此）；改动涉及本文或指南所述规则时，同步更新对应文档。
