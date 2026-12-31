# TrustStar 项目复用指南

> 适用项目：`TrustStar`（《星痕共鸣》伤害统计与队伍辅助工具）  
> 文档日期：2026-12-31  
> 项目类型：Windows x64 / .NET 8 / WPF / MVVM / 原生 C++ 混合方案  
> 适用对象：首次接手项目、二次开发、抽取模块到其他项目、负责打包发布的开发者

本文以当前源码为准，不只复述 README。README 负责项目介绍，本文负责回答以下问题：

1. 如何在新机器上把项目跑起来。
2. 各模块分别在哪里、依赖什么、如何复用。
3. 如何增加页面、服务、配置、协议事件、副本方案和自动化脚本。
4. 如何正确构建原生 DLL、发布主程序、制作安装包和维护自动更新。
5. 哪些行为不能随意改变，哪些功能仍需实机验证或补全。

---

## 日志功能硬性规范（开发者和 AI 必须遵守）

> 本节是本项目日志的最高优先级约定，优先于其他章节中的示例、历史注释和上游项目写法。新增、修改、审查或让 AI 生成代码时都必须先遵守本节。

### 一句话原则

**INFO 只告诉用户“实际执行了什么”；模板识别过程、点击目标详情和任何坐标一律放入 DEBUG；WARN 与 ERROR 必须完整收入日志并保留原级别。**

### 1. 模板日志必须进入 DEBUG

凡与模板识别有关的过程信息，都使用 DEBUG，不得写入 INFO，包括但不限于：

- 模板名称、模板路径和模板是否加载成功。
- 找到了 / 没找到、命中状态变化和匹配次数。
- 相似度、最高相似度、阈值、ROI、命中区域和匹配耗时。
- 模板对应的点击目标、目标中心点、逻辑坐标和物理坐标。

模板未命中属于识别过程时只写 DEBUG；但如果缺失模板、ROI 越界或持续超时已经导致业务无法继续，应另外按事实写 WARN 或 ERROR。不要把每帧未命中都升级为 WARN / ERROR，也不要为了提示失败而把模板细节搬进 INFO。

DEBUG 受 `ILogService.VerboseEnabled` 总闸控制：未开启开发者模式时 `LogDebug` 会直接返回，日志中看不到模板和坐标细节属于正常现象。**不得因为“用户看不到”就把这些细节改写到 INFO**；需要排查时让用户在设置中开启开发者模式。`LogInfo`、`LogWarning`、`LogError` 不受该开关影响。

### 2. 坐标和点击目标详情必须进入 DEBUG

任何点击、移动、导航、定位或 ROI 相关的坐标详情，只能写 DEBUG，包括：

- 逻辑坐标、物理坐标、屏幕坐标、世界坐标。
- 起点、终点、目标点、中心点、偏移量和拖动位置。
- 点击目标的区域、宽高、命中框和坐标换算过程。
- “点击目标 = 某对象，坐标 = (x, y)”这类组合诊断信息。

**INFO 严禁携带点击目标坐标。**WARN / ERROR 也不应用坐标刷屏；需要定位故障时，在相邻 DEBUG 中记录完整目标和坐标。

正确分工示例：

```text
INFO  ：点击“前往异次元活动”
DEBUG ：点击目标=前往异次元活动，逻辑坐标=(1289,412)，物理坐标=(... , ...)
```

### 3. INFO 只输出实际执行了什么

INFO 面向普通用户，回答“程序实际做了什么”，不承担识别和调试过程：

- 可以写已经执行的按键、点击、启动、停止、保存、切换、进入和退出等动作。
- 动作必须先实际执行，再记录 INFO；不得把“准备执行”“计划执行”“可能会执行”写成已经执行。
- 可以写业务对象名称，例如 `按 M 键打开地图`、`点击“前往异次元活动”`，但不附目标坐标、ROI、模板名或相似度。
- 实际执行失败时，不得再写一条表示成功的 INFO；应按事实写 WARN 或 ERROR。
- 不把遍历、轮询、逐帧识别、坐标换算、内部状态变化和调试数据写入 INFO。

错误示例：

```text
INFO：准备点击前往异次元活动
INFO：点击前往异次元活动，坐标=(1289,412)
INFO：模板 Btu_Map_ActivityTrack_Two.png 相似度 0.91
INFO：玩家当前坐标=(365.97,60.15,108.79)
```

### 4. 作者未定义的 INFO，AI 不得凭空捏造

这是 AI 辅助开发的强制约束：

1. 保留作者已经写好的 INFO 及其触发时机，但发现其中包含坐标或模板调试细节时，应把这些细节移到 DEBUG。
2. 作者没有写、没有明确要求或没有确认的 INFO，AI 不得自行新增，不得自行编造文案，也不得根据函数名猜测作者想输出什么。
3. 如果任务确实需要新的 INFO，必须先询问作者：**在哪一步输出、输出什么文案、动作成功后还是调用后输出**。
4. 未得到作者确认时，宁可不新增 INFO；不得用“补充可读性”“方便用户”“参考上游项目”等理由绕过。
5. AI 生成文档、示例和测试时同样不得虚构作者已存在的 INFO；不确定时应标注待作者确认并提问。
6. DEBUG、WARN、ERROR 的必要诊断也不能伪造执行结果；只能记录代码中真实发生的动作、状态和异常。

### 5. INFO、WARN、ERROR 都必须收入日志

- 日志收集、保存、检索和问题反馈不能只收集 DEBUG 或只收集 INFO；**INFO、WARN、ERROR 都必须纳入**。
- WARN 和 ERROR 必须保留原有级别，不得降级或改写成 INFO。
- 不得因为 INFO 只记录执行动作，就漏掉警告和错误；动作失败、资源缺失、识别超时、执行异常等仍必须有对应 WARN / ERROR。
- DEBUG 用于详细诊断，不能成为 WARN / ERROR 的唯一去向；影响业务继续执行的故障必须同时有明确的 WARN 或 ERROR。
- 审查日志功能时，至少验证一条正常执行 INFO、一条警告 WARN、一条错误 ERROR 都能被实际收集和查看。

### 6. 格式示例只表示写法，不代表授权新增 INFO

```csharp
// 仅当作者已经定义或明确批准这条 INFO，并且动作已经实际执行时使用。
_log.LogInfo("按 M 键打开地图");

// 模板、目标和坐标详情统一放 DEBUG。
_log.LogDebug($"[视觉] 模板={templateName}，命中={matched}，相似度={score:F3}，ROI={roi}，目标={targetName}，坐标=({x},{y})");

// 警告与错误必须保留级别并被日志系统收集。
_log.LogWarning("模板识别超时，当前步骤将重试。");
_log.LogError("模板文件缺失，当前自动化流程已停止。");
```

以上 C# 仅演示级别和分工，**不是允许 AI 在任意模块复制新增 INFO 的模板**。

---

## 功能入口与启停判断硬性规范（开发者和 AI 必须遵守）

> 本节是功能可用性判断的最高优先级约定，优先于其他章节、历史注释和上游项目写法。

### 一句话原则

**所有“功能能不能进入 / 启动 / 开启 / 预览”的前置判断，只由截图引擎是否运行决定；其它状态一律不准作为门槛。**

### 1. 唯一判定入口与事实来源

- 统一判定入口：`EngineGuard.IsReady` / `EngineGuard.EnsureReady()`；底层只认 `ICaptureEngineService.IsRunning`（截图引擎服务单例的真实运行态）。
- 所有依赖截图能力的入口统一先过 `EngineGuard`，包括但不限于：DPS 统计（伤害排行窗口）、模组计算器窗口、副本监控页导航与启动/遮罩开关/预览/智能播报、实时触发开关、版本活动（异次元惩戒、软弹弹问答）、自动化（JS 脚本、调度器、录制回放）、驱动测试、开发者工具、图像编辑器热键。
- 只要求截图引擎已启动即可点击/进入；**不得要求先进入游戏主界面、不得等待自动启动流程的界面检测结果、不得看玩家状态/场景识别/窗口绑定状态**。

### 2. 禁止作为门槛的状态

以下状态只能用于界面信息展示或具体数据源说明，**不能决定功能入口是否可用、按钮是否可点、流程是否启动**：

- `IDpsEngine.IsCapturing`（抓包状态）、抓包网卡/设备状态；
- `CaptureEngineViewModel.IsRunning` 等 ViewModel 显示态/乐观状态（点击后先置 `true`）；状态栏、按钮等显示必须直接镜像 `ICaptureEngineService.IsRunning`，不能反过来把 ViewModel 状态作为功能判定来源；
- 玩家状态快照、场景识别、OCR/主界面检测结果；
- 游戏窗口绑定状态、前台状态、进程状态（窗口与前台校验只在真正执行截图/输入动作时由对应服务处理）。

例外：某个具体数据模式确实以对应数据源为输入时（例如「录制定位」需要抓包提供世界坐标），可以在进入该模式时检查该数据源是否就绪；但不得把该检查提前变成整个功能入口/启动按钮的门槛。

### 3. 界面运行态必须与服务事实一致

- 底栏「截图引擎：运行中 / 未运行」、截图卡片按钮、托盘菜单、子实例退出监听等运行态，一律读取 `ICaptureEngineService.IsRunning`（或其直接镜像），不得使用“点击即运行中”的乐观状态。
- 自动启动等待阶段只能显示「启动中 / 等待游戏窗口」，不能显示「运行中」；截图引擎未真正 `Start()` 前，`EngineGuard` 必须判定未就绪。
- 自动启动流程一旦检测到《星痕共鸣》游戏窗口就应立即启动截图引擎，不等待进入主界面或 OCR 界面检测完成；`CaptureEngineService.Start()` 只要求存在游戏窗口。

### 4. 副本监控等业务的落地要求

- 副本监控遮罩的显示/隐藏、定时刷新、预览、启动判断只看截图引擎运行状态（`ICaptureEngineService.IsRunning` / `EngineGuard.IsReady`），**不得再叠加 `IDpsEngine.IsCapturing`（抓包中）条件**；抓包状态只作为副标题文案展示。
- 截图引擎停止时，业务按 `ICaptureBusinessModule.StopForCaptureEngineStopped()` 统一终止；不得因为抓包停止/开始去改变功能入口的可用性。

---

## UI 线程与窗口拖动硬性规范（开发者和 AI 必须遵守）

> 本节是 UI 响应性与窗口交互的最高优先级约定，优先于历史代码写法。所有代码生成、修改和审查均必须遵守；窗口、页面、ViewModel、服务、定时器和后台任务无一例外。

### 一句话原则

**严禁任何形式的 UI 线程阻塞：耗时 IO、网络、计算和外部等待一律异步化或移出 UI 线程；窗口拖动不得进入同步模态阻塞，拖动期间暂停高频刷新和定时器，松手后恢复并只补一次最新数据。**

### 1. UI 线程通用非阻塞红线

- **UI 线程只负责界面工作**：布局、数据绑定、轻量属性更新与短时 UI 状态切换。任何执行时间可能超过一帧预算（约 16 ms）或取决于外部资源速度的操作，都不得在 UI 线程同步执行。
- **禁止在 UI 线程（含 ViewModel 命令、属性 setter、窗口事件、`DispatcherTimer.Tick`）使用以下写法**：
  - 对 `Task` / `ValueTask` 调用 `.Result`、`.Wait()`、`.GetAwaiter().GetResult()`，或用 `Task.WaitAll` / `Task.WhenAll(...).Result` 同步等待异步流程；
  - `Thread.Sleep` 做延迟、轮询或节流；
  - 同步大文件/配置/日志读写、同步网络请求或下载、大包解压与全量哈希计算、循环 OCR/模板匹配、原生模组组合计算、`Process.WaitForExit()`；
  - 持锁等待慢速外部资源（如持锁做 IO 或跨线程调用外部回调），形成锁竞争或锁序倒置。
- **必须采用的做法**：
  - `async` / `await` 全链路贯通，命令、服务和生命周期传递 `CancellationToken`（关联窗口关闭、页面离开、任务停止与用户取消），为外部请求设置合理超时；
  - 文件、流、网络、HTTP 使用真正的异步 API（如 `FileStream` 异步读写、`HttpClient` 异步接口并传 `CancellationToken`），不要“同步方法套 `Task.Run` 假装异步 IO”；
  - 纯 CPU 密集计算通过 `Task.Run(..., cancellationToken)` 放到线程池，计算内部响应取消；服务层不需要回到 UI 上下文时使用 `ConfigureAwait(false)`，只有更新 UI/绑定属性时才回到 UI 线程（自然 `await` 上下文或 `Dispatcher.BeginInvoke`）；
  - `DispatcherTimer.Tick` 与 UI 事件处理器必须短平快，并加重入保护（如布尔运行标志或 `SemaphoreSlim.WaitAsync(0)` 非阻塞抢占）；重活先退出 UI 回调，处理完只派发合并后的最新快照；
  - 后台线程需要刷新 UI 优先用 `Dispatcher.BeginInvoke`；严禁“后台线程 `Dispatcher.Invoke` 同步等 UI、同时 UI 线程又在同步等该后台任务”的死锁组合；
  - `async void` 只允许用于 XAML/控件事件处理器，且方法体必须自行用 `try-catch` 兜底具体异常并记录，不得把异常直接抛到 Dispatcher 导致进程崩溃。禁止在 `Task.Run` 中直接创建或操作依赖 UI 线程的 WPF `DispatcherObject`；跨线程共享仅限已冻结（如冻结的 `Freezable`）或文档明确允许跨线程访问的对象。
- **模态对话框不等于可以夹杂阻塞调用**：WPF `ShowDialog()` 会运行嵌套消息循环，本身不同于 `DragMove()` 造成的 UI 冻结；但它只能展示已经加载完成的内容并等待用户交互，调用前后不得同步执行文件/网络 IO 或重计算，后台自动化状态机也不得依赖模态对话框等待来推进。
- **验收视角**：慢磁盘/文件占用、网络超时、大图 OCR、模组批量计算、连续切页、拖动窗口、取消任务和关闭窗口时，界面都必须能继续响应鼠标键盘、重绘和关闭。

### 2. 窗口拖动禁止的写法

- 禁止在窗口标题栏/顶栏 `MouseLeftButtonDown` 里调用 WPF `Window.DragMove()`。
- 禁止使用 `SendMessage(WM_NCLBUTTONDOWN, HTCAPTION)` 等会阻塞调用线程直到鼠标松开的同步拖动循环。
- 禁止拖动期间持续向 Dispatcher 派发排行/列表刷新任务，再在 UI 回调里才判断是否暂停；这样任务仍会在队列中积压，松手后集中爆发。

### 3. 窗口拖动标准做法（参考 `Views/Windows/RankingWindow.xaml.cs`）

1. `MouseLeftButtonDown`：过滤掉按钮点击和双击最大化后，`CaptureMouse()` 捕获鼠标，记录 `GetCursorPos` 与 `GetWindowRect` 的起始位置。
2. `MouseMove`：直接把光标位移加到起始窗口坐标，用 `SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE)` 移动窗口；全程不进入阻塞式拖动循环。
3. `MouseLeftButtonUp` / `LostMouseCapture`：统一调用结束拖动逻辑，释放鼠标捕获。
4. 拖动开始前暂停高频任务：暂停数据刷新（例如 `RankingViewModel.SetRefreshPaused(true)`）和点击穿透/命中测试定时器；暂停标志要在数据源派发前拦截（`volatile` 字段），不能让 `Dispatcher.BeginInvoke` 继续堆任务。
5. 拖动结束后恢复：解除暂停、按当前光标位置恢复点击穿透检测、重新启动定时器，并只补一次最新快照；拖动中即使窗口关闭或异常中断（用 `finally` 保证）也要恢复暂停状态，避免刷新永久停住。

### 4. 透明窗口注意事项

- `AllowsTransparency="True"` + `WindowStyle="None"` 的 WPF 透明分层窗口合成成本明显高于普通窗口；拖动/调整大小期间不要做逐帧全量重排（例如逐帧重算字体缩放、列宽、重建 DataGrid 行）。
- 可拖动透明窗口禁止把拖动处理写成同步模态循环；否则数据更新和穿透检测全部被堵到松手后，表现为拖动卡顿、延迟和“松手才刷新”。

---

## 代码健壮性、异常处理与零警告硬性规范（开发者和 AI 必须遵守）

> 本节是新增与修改代码的交付底线，优先于历史代码写法和上游示例。历史代码中的吞异常、忽略空值或未处理越界写法，不构成新代码照搬的理由。

### 一句话原则

**所有生成或修改的代码必须覆盖空值、参数越界、IO 异常三类边界；用 `try-catch` 做明确、可追踪的异常处理而非吞错；.NET 8 环境下编译必须零警告。**

### 1. 三类边界必须显式覆盖

1. **空值（Null）**：
   - 覆盖可空引用、可空入参、反序列化返回空对象/缺字段、集合本身为 `null`、集合内部元素为 `null`、字典键缺失、`Span`/`Memory` 为空，以及 Win32 句柄/指针为 `IntPtr.Zero` 等情况。
   - 保持 `<Nullable>enable</Nullable>` 语义真实：该可空的类型标 `?`，调用方负责收窄；公共入口用 `ArgumentNullException.ThrowIfNull`、`ArgumentException.ThrowIfNullOrWhiteSpace` 或明确的参数校验失败结果做 fail-fast。
   - **禁止**为消除 CS86xx 警告而滥用 `!`（null-forgiving）或 `default!` 掩盖潜在空引用。对空集合与 `null` 入参是“返回空快照/跳过”还是“抛参数异常”，必须按接口契约统一，不能时而崩溃时而静默返回。
2. **参数越界（Out of range / out of bounds）**：
   - 覆盖数组与列表索引、切片起点/长度/偏移、数量与容量上限、百分比/阈值/超时/间隔上下限、枚举未定义值、ROI 负坐标或超出帧宽高、P/Invoke 缓冲区长度与原生接口约束。
   - 入口显式做范围检查（如 `ArgumentOutOfRangeException.ThrowIfNegative` / `ThrowIfNegativeOrZero` / `ThrowIfGreaterThan` 或等价 `if` 检查并抛 `ArgumentOutOfRangeException`），不得让越界参数流入原生 C++ 层、非托管缓冲区、数组拷贝或真实鼠标键盘坐标。
   - 区分两类来源：**调用方代码传错参数**默认抛参数异常 fail-fast；**用户配置文件/外部数据的非法值**按 `ConfigService` 既有规则夹取（Clamp）、迁移或回退默认值，不能让整个进程启动即崩。读取/迁移异常按事实记录 WARN/ERROR；单字段常规夹取沿用现有日志策略，避免逐字段刷告警。
   - 参考既有契约：`native/ModuleOptimizer` 限制组合数 1～6、模组最多 4095、结果最多 1000、工作线程 1～64，业务层当前只接受 4、5、6 模组组合；改动相关逻辑必须同步校验两侧边界。
3. **IO 异常（I/O）**：
   - 必须考虑文件/目录不存在（`FileNotFoundException`、`DirectoryNotFoundException`）、权限不足或被拒绝（`UnauthorizedAccessException`）、文件被占用/磁盘满/读写失败/流提前结束（`IOException` 及其子类）、路径过长或非法（`PathTooLongException` 等），以及配置文件损坏（如 `JsonException`）。
   - 流、句柄、Reader/Writer 必须用 `using` / `await using` 释放；异步读写传递 `CancellationToken`；覆盖保存沿用项目现有“写临时文件成功后原子替换”的模式，避免留下半写文件。
   - 读取失败时按业务契约明确降级或中止：保留旧有效配置、返回明确失败结果或向上抛出，不得把损坏/空文件悄悄当成合法默认配置覆盖回磁盘。

### 2. 用 try-catch 明确处理，严禁吞错

- **在有能力处理异常的边界捕获具体异常类型**，按“最具体在前、最宽泛在后”排列；能用参数校验在入口消除的错误，不要靠大范围 `try-catch` 事后补救。
- **严禁吞错**，包括但不限于：
  - 空块 `catch { }` 或仅 `catch { return null; }` / `return false;` / `return default;` 而不留下任何 WARN/ERROR 事实记录或明确契约说明；
  - 捕获异常后照常写“操作成功”的 INFO、照常推进状态机或把失败结果标记为成功；
  - 捕获后只写 DEBUG 就丢弃会影响业务继续执行的故障，或者把 `OperationCanceledException` 当作普通错误无限重试。
- 捕获后的处理必须清晰落在以下一种或多种语义上，且**调用方契约可预期**：
  1. **恢复并降级**：记录 WARN/ERROR（含模块与操作上下文），返回文档化的安全结果，保证状态一致；
  2. **语义转换**：抛出携带业务上下文的异常（`throw new XxxException("上下文说明", ex);`），保留 `InnerException`；
  3. **向上传递**：`throw;` 原样抛出以保留原始堆栈（禁止 `throw ex;` 重置堆栈）。
- `catch (Exception ex)` 宽泛捕获只允许出现在**最外层进程、独立后台任务宿主、UI 命令/事件兜底边界**，且必须满足：不吞错（记录 ERROR）、不伪造成功、清理或隔离受影响状态、不让进程/任务无声挂死。普通业务方法不得用宽泛捕获替代具体异常处理。
- **取消与清理**：
  - 先单独处理 `catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)`（清理后原样 `throw;` 或由任务入口按正常取消流程收尾），不记 ERROR、不触发失败重试；
  - 释放按住的键、撤销临时置顶、释放帧/`Mat`/原生内存/租约、恢复 UI 暂停标志等清理动作必须放进 `finally` 或 `using` / `await using`，不能只写在 `try` 末尾；
  - 后台任务（含 fire-and-forget 包装）必须内部自捕获并观察异常，禁止裸 `_ = SomeAsync()` 让异常逃逸后无人知晓；若确需 fire-and-forget，封装专门的托管方法并在内部记录异常。

示例（仅示范异常边界与写法，日志文案与级别仍需符合本文日志硬性规范）：

```csharp
public async Task<string> ReadTextFileAsync(
    string path,
    ILogService log,
    CancellationToken cancellationToken = default)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(path);
    ArgumentNullException.ThrowIfNull(log);

    try
    {
        // 路径规范化也放入 try：PathTooLongException 等 IO 相关异常同样明确记录。
        string fullPath = Path.GetFullPath(path);
        await using var stream = new FileStream(
            fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 8192, useAsync: true);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        throw; // 取消不是故障：保留取消语义，不记 ERROR，由上层按取消流程处理
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        // 明确记录失败事实与级别，保留异常信息，不吞错、不伪造成功；堆栈放 DEBUG。
        log.LogError($"[文件] 读取失败：{ex.GetType().Name}: {ex.Message}");
        log.LogDebug($"[文件] 读取异常详情：{ex}");
        throw;
    }
}
```

> 示例不授权新增任何 INFO：作者未定义的 INFO 仍须先确认输出位置、具体文案和触发时机。WARN / ERROR 只记录真实发生的异常与状态，不虚构动作结果。

### 3. .NET 8 环境编译零警告

- 主程序、共享库、更新器与新增测试项目均保持 `<Nullable>enable</Nullable>`，在 .NET 8 SDK 下执行：
  - `dotnet build .\TrustStar.sln -c Debug`：**0 Warning(s)，0 Error(s)**；
  - `dotnet build .\TrustStar.sln -c Release`：**0 Warning(s)，0 Error(s)**。
- 必须清理本次改动引入（或交付范围内）的全部编译器与代码分析警告：可空警告（CS86xx）、未等待异步调用（CS4014）、没有 `await` 的 `async` 方法（CS1998）、未使用字段/变量、过时 API（`Obsolete`）及 P/Invoke 平台兼容警告；缺少返回路径（CS0161）等编译错误同样必须清零。
- **不得靠压制手段伪造零警告**：不得擅自扩大 `<NoWarn>`（项目现有 `CA1416;WFAC010` 基线保持不动，不得以此豁免新代码）、新增 `#pragma warning disable`、滥用 `!` / `default!` 或随意丢弃返回值 `_ =` 来掩盖问题。
- 测试代码同样适用零警告标准；禁止出现编译警告后声称“能跑就行”。
- 若遇到第三方包或存量范围外代码导致的告警、或清零警告需要变更公共接口契约，**必须主动询问作者**，不得自行降低标准或大范围关闭规则。

---

## 单元测试与异常分支验证硬性规范（开发者和 AI 必须遵守）

> 本节定义核心逻辑的自动化测试交付要求。“仓库当前没有测试工程”只是现状描述，不是免写测试的理由。

### 一句话原则

**每段新增或修改的核心逻辑，都必须有对应的自动化单元测试，覆盖正常路径以及空值、参数越界、IO 异常和其余异常分支；未运行测试不得声称测试通过。**

### 1. 必须补测试的范围

核心逻辑包括但不限于：协议解码与流重组边界、DPS/HPS 与统计计算、配置校验/迁移/损坏恢复、路径安全与文件读写、模组筛选/评分参数与原生封送映射、更新清单/哈希/令牌/版本比较、自动化状态机的状态转移/超时/重试/取消与兜底逻辑。

纯逻辑应优先抽成不依赖 WPF `Dispatcher`、静态服务定位器、真实游戏窗口或原生 DLL 的纯函数或可注入接口服务，再编写单元测试；不要为了方便测试把 UI 控件逻辑复制一遍测试“假逻辑”。

### 2. 覆盖矩阵与断言要求

每段核心逻辑至少具备以下测试用例（不适用的项须能说明理由，不能无理由省略）：

| 分支类别 | 必须验证的内容示例 |
|---|---|
| 正常主路径 | 合法典型输入、边界内的最小/最大值，输出和状态变更符合契约 |
| 空值边界 | `null` 入参、`null`/空集合、集合含 `null` 元素、反序列化缺失字段、空缓冲区/空帧 |
| 参数越界 | 负索引、`Index == Length`、超大长度、非法枚举值、超上限/低于下限参数、ROI 超出图像宽高、原生参数越界（不崩溃且不进入原生层） |
| IO 异常 | 文件不存在、目录不存在、文件被占用/无权限、损坏的 JSON/数据流、磁盘写入失败（可用受控模拟或受限临时路径构造） |
| 其余异常与取消 | 业务自定义异常转换、`InnerException` 与 `throw;` 堆栈保留、`OperationCanceledException` 取消不记故障且执行清理 |
| 异常副作用 | 失败后无半写文件/半提交状态、锁与信号量已释放、按键抬起或租约释放、UI 暂停标志恢复、日志级别符合事实 |

- 断言要检查**具体异常类型与关键副作用**（如 `Assert.Throws<T>` / `await Assert.ThrowsAsync<T>`、返回结果、文件内容未损坏、fake 调用次数），禁止只写空断言、恒真断言（`Assert.True(true)`）或仅判断“没抛异常”。
- 修复缺陷时，优先先补一条能复现原缺陷的失败测试，再实施修复并确认测试转绿。

### 3. 测试工程与目录约定

仓库当前未内置测试项目。首次为核心逻辑补测试时，按以下方式建立测试基座：

1. 新建 `tests/TrustStar.Tests/TrustStar.Tests.csproj`，推荐 **xUnit**（`xunit` + `xunit.runner.visualstudio` + `Microsoft.NET.Test.Sdk`），并执行 `dotnet sln .\TrustStar.sln add .\tests\TrustStar.Tests\TrustStar.Tests.csproj` 纳入解决方案。
2. 目标框架：纯托管逻辑（如 `TrustStar.Shared` 或抽离出的纯业务类）优先 `net8.0`；确需引用 WPF 类型时使用 `net8.0-windows10.0.22621.0`（必要时 `<UseWPF>true</UseWPF>`），且测试本身避免依赖 UI 消息泵。`<Nullable>enable</Nullable>` 必须开启并保持零警告。
3. 被测项目若引用主程序 `TrustStar.csproj` 会触发原生 DLL 构建目标，应优先通过抽取可测试纯逻辑降低对重型项目依赖；确需直接引用主项目或触发原生构建，先确认环境具备 MSVC 工具链，不可用时报给作者。
4. 外部依赖通过构造函数接口注入 fake/stub；IO 测试使用每次运行独立的临时目录（例如 `Path.Combine(Path.GetTempPath(), "TrustStar.Tests", Guid.NewGuid().ToString("N"))`），并在 `finally` / `Dispose` 中清理，严禁读写真实用户 `config.json`、`Logs/`、`UserData/` 或本机抓包。
5. 测试必须可重复、无外部副作用：不依赖管理员权限、在线游戏、真实抓包网卡或固定时长的 `Thread.Sleep` 竞态；用可取消令牌、受控时钟或可控信号同步异步流程。

### 4. 执行与如实汇报

```powershell
# 零警告编译检查
dotnet build .\TrustStar.sln -c Debug
dotnet build .\TrustStar.sln -c Release

# 执行自动化单元测试
dotnet test .\TrustStar.sln -c Debug
# 也可单独指定测试项目
dotnet test .\tests\TrustStar.Tests\TrustStar.Tests.csproj -c Debug
```

- 未实际执行测试，或执行失败、被跳过，**不得汇报“测试已通过”**。汇报时给出实际运行的命令、通过/失败/跳过数量和关键失败摘要。
- 因本机缺少工具链、原生依赖、SDK 版本或权限导致测试无法运行时：如实说明阻塞命令、错误原文和已排查内容，并**主动询问作者**如何处理；不得通过删除测试、`[Fact(Skip = ...)]` 无理由跳过或弱化断言来伪造绿灯。

---

## 主动沟通与作者确认硬性规范（开发者和 AI 必须遵守）

### 一句话原则

**能从仓库核实的事实先自己查证；一旦遇到问题、信息不足、规则冲突或意图不明，必须主动问作者，禁止靠猜测实现、隐瞒故障或反复盲改。**

### 1. 必须先自查再提问

提问前先阅读相关源码、接口定义、项目文档和已有测试，能直接从代码或配置确认的事实（如方法签名、注册生命周期、现有字段名）自行查清，不要把查证成本转嫁给作者。

### 2. 必须主动问作者的场景（不得自行拍板）

- **需求或行为边界不清**：异常的兜底策略（重试 / 降级 / 回退默认值 / 中止流程）、合法参数范围、超时与重试次数、并发互斥粒度、用户提示方式没有明确依据。
- **规范或实现冲突**：本文、`AGENTS.md`、内置文档与当前代码互相矛盾，或修复一个问题必须突破另一条硬性规范（含截图引擎门槛、日志级别等）。
- **扩大改动范围或破坏兼容**：需要修改公共接口/事件契约、配置 JSON 结构且不兼容旧文件、C ABI（结构体/函数签名）、更新器令牌或哈希校验规则、DI 全局生命周期。
- **降低质量底线**：需要压制编译警告（改 `<NoWarn>` / `#pragma`）、因历史耦合无法为核心逻辑写单元测试而需要大范围重构、需要删除/跳过既有校验或测试。
- **INFO 日志新增**：继续严格执行日志规范——新增作者未定义的 INFO，必须先确认**输出位置、具体文案、动作成功后还是调用后输出**。
- **问题无法解决或环境受阻**：编译错误、单测失败、原生 DLL 构建失败、UI 死锁/卡顿根因不明，经过针对性排查后仍不能定位；**同一个问题连续尝试 2 次仍无实质进展**时必须停下来问作者，禁止无限换写法试错。
- **高风险或外部副作用操作**：删除/覆盖用户配置与数据、上传抓包或日志、执行不可信 Shell 脚本、绕过签名或安全校验、修改签名密钥等。
- **验证条件缺失**：需要游戏实机、特定分辨率/场景、管理员环境、Npcap/MSVC 工具链或隐私样本才能完成的验收，而当前环境不具备时。

### 3. 提问的质量标准

一次合格的提问应包含以下四要素，让作者能直接做决策：

1. **问题定位**：涉及的功能与文件位置（`路径:行号`）、期望行为 vs 实际行为；
2. **事实与证据**：关键报错原文（去除密钥和隐私）、最小复现条件或测试结果摘要；
3. **已尝试与结论**：自己查过什么、试过哪 1～2 种方案、为什么未解决（避免作者给出已排除的方案）；
4. **可选方案与明确问题**：给出 2～3 个可行选项、各自代价/影响并标明推荐项，最后列出需要作者确认的具体问题。

禁止行为：只丢一句“跑不起来怎么办”；伪造“作者之前同意过”；未经确认把未决决策按自己的猜测写进主分支代码；擅自降低验收标准后宣称完成。

### 4. 等待回复与确认后的落地

- 等待作者回复期间，与未决决策无依赖、不会产生返工或破坏现有行为的安全工作可以继续；**依赖该决策的实现不得擅自落地**。
- 作者明确答复后，严格按答复执行，并将关键契约、范围限制和异常策略同步落实到代码注释、单元测试和相关文档中，避免下次重复歧义。

---

## 目录

- [日志功能硬性规范（开发者和 AI 必须遵守）](#日志功能硬性规范开发者和-ai-必须遵守)
- [功能入口与启停判断硬性规范（开发者和 AI 必须遵守）](#功能入口与启停判断硬性规范开发者和-ai-必须遵守)
- [UI 线程与窗口拖动硬性规范（开发者和 AI 必须遵守）](#ui-线程与窗口拖动硬性规范开发者和-ai-必须遵守)
- [代码健壮性、异常处理与零警告硬性规范（开发者和 AI 必须遵守）](#代码健壮性异常处理与零警告硬性规范开发者和-ai-必须遵守)
- [单元测试与异常分支验证硬性规范（开发者和 AI 必须遵守）](#单元测试与异常分支验证硬性规范开发者和-ai-必须遵守)
- [主动沟通与作者确认硬性规范（开发者和 AI 必须遵守）](#主动沟通与作者确认硬性规范开发者和-ai-必须遵守)
- [1. 项目能力与复用边界](#1-项目能力与复用边界)
- [2. 技术栈与工程结构](#2-技术栈与工程结构)
- [3. 新机器快速启动](#3-新机器快速启动)
- [4. 启动流程与整体架构](#4-启动流程与整体架构)
- [5. 配置、日志和用户数据](#5-配置日志和用户数据)
- [6. 核心模块复用说明](#6-核心模块复用说明)
- [7. 数据与素材定制](#7-数据与素材定制)
- [8. 新增功能的标准接法](#8-新增功能的标准接法)
- [9. 原生模组计算核心](#9-原生模组计算核心)
- [10. 构建、发布、安装与自动更新](#10-构建发布安装与自动更新)
- [11. 测试与验收清单](#11-测试与验收清单)
- [12. 常见问题排查](#12-常见问题排查)
- [13. Fork 或改名时必须同步的位置](#13-fork-或改名时必须同步的位置)
- [14. 已知限制与开发注意事项](#14-已知限制与开发注意事项)
- [15. 推荐阅读顺序与交付检查表](#15-推荐阅读顺序与交付检查表)

---

## 1. 项目能力与复用边界

### 1.1 当前主要能力

| 能力 | 主要入口或代码位置 | 复用说明 |
|---|---|---|
| 游戏 TCP 抓包、流重组、协议解析 | `Services/Implementations/DpsCaptureService.cs`、`Services/Protocol/` | 可复用，但协议字段与游戏版本强绑定 |
| DPS / HPS / 伤害明细 / 打桩计时 | `DpsStatistics.cs`、`Models/DpsModels.cs` | 统计层可独立复用，输入为已解码的战斗事件 |
| 伤害排行与玩家详情 | `RankingViewModel.cs`、`PlayerDetailViewModel.cs`、`Views/Windows/` | 依赖 `DpsSnapshot` 和 MVVM 基础设施 |
| Buff 监控 | `BuffMonitorViewModel.cs`、`Models/BuffModels.cs` | 依赖抓包事件、Buff 表和统计层状态 |
| 五档窗口截图 | `Services/Capture/` | 可复用；提供 WPF 帧和 OpenCV BGR 帧两类输出 |
| OCR | `Services/Ocr/`、`Models/Ocr/` | PP-OCR 单行识别；不是整屏文字检测方案 |
| 游戏内局部遮罩 | `OverlayRegionHostService.cs`、`DraggableOverlayWindow` | 可复用为其他窗口内悬浮区域 |
| 副本技能与队友告警 | `Services/Implementations/DungeonMonitorService.cs`、`Models/DungeonMonitor/` | 数据驱动；副本差异放在各自 `profile.json` |
| 软弹弹问答 | `SoftballQuizService.cs`、`SoftballQuizViewModel.cs` | 复用抓包消息、世界坐标、遮罩与语音能力 |
| 实时触发 | `RealtimeTriggerService.cs`、`Services/RealtimeTriggers/` | 包含自动剧情、不稳定空间等状态机 |
| 自动化脚本、调度器、录制回放、地图追踪 | `Services/Automation/`、`Views/Pages/Automation/` | JS 由 ClearScript V8 执行，不是 Node.js |
| 模组库存与组合计算 | `Services/ModuleOptimizer/`、`native/ModuleOptimizer/` | C# 负责业务，C++ DLL 负责组合搜索与评分 |
| 全局快捷键 | `Services/Implementations/HotKeyService.cs`、`HotkeyCoordinatorService*` | 支持监听模式与系统全局热键模式 |
| 开发者工具与图像编辑器 | `Services/DevTools/`、`ViewModels/DevTools/`、`Views/Windows/ImageEditor*` | 取色、截图、编辑、放大镜等，体量较大 |
| 桌面分身 | `Services/ChildSession/`、`Views/ChildSession/` | 依赖 Windows 会话、RDP、管理员权限和系统环境 |
| 自动更新 | `TrustStar.Shared`、`TrustStar.Update`、`UpdateService.cs` | 固定引导器、签名校验、哈希校验、备份和回滚 |

### 1.2 适合复用的三层

1. **基础设施层**：日志、配置、窗口服务、截图、OCR、坐标归一化、遮罩、快捷键、输入路由。
2. **游戏能力层**：抓包、协议、玩家状态、队伍事件、Buff、战斗统计、模组库存。
3. **具体业务层**：副本监控、问答、实时触发、异次元活动、具体页面与素材。

二次开发时优先复用第 1 层，再按需要接入第 2 层。不要从某个大型 ViewModel 中复制一段逻辑到新项目；优先沿接口找到对应 Service。

### 1.3 不应假设的边界

- 这不是跨平台项目，不能直接用 Linux 或 macOS 构建运行。
- 这不是通用的明文 Protobuf 工程；`GameProto.cs` 是针对当前协议字段的手工解码实现。
- JS 脚本不是 Node.js 脚本，不能直接使用 npm、`require`、任意文件系统或网络 API。
- 截图、OCR、模板、协议常量都可能随游戏版本变化，不能把“编译成功”当成“游戏内功能有效”。
- 仓库基线当前未内置独立自动化测试项目；但按本文「单元测试与异常分支验证硬性规范」，新增或修改核心逻辑必须补自动化单元测试（必要时新建测试工程），核心协议和业务在单测之外仍需实机回归。

---

## 2. 技术栈与工程结构

### 2.1 技术栈

| 分类 | 当前实现 |
|---|---|
| 主框架 | `.NET 8`，目标框架 `net8.0-windows10.0.22621.0` |
| UI | WPF、WPF-UI 4.3、FluentWindow、Mica、系统托盘 |
| 架构 | MVVM、CommunityToolkit.Mvvm、Microsoft.Extensions.DependencyInjection |
| 抓包 | SharpPcap 6.3.1、Npcap、IPv4 分片重组、TCP 乱序与流重组 |
| 协议 | Google.Protobuf 基础类型、手工 wire 解码、ZstdSharp 解压 |
| 图像 | OpenCvSharp、SharpDX.Direct3D11、WGC / PrintWindow / 屏幕直读 / BitBlt / DWM |
| OCR | ONNX Runtime DirectML 包；当前 `OcrOptions` 实际仅支持 CPU 执行提供器 |
| 脚本 | Microsoft.ClearScript.V8，支持现代 JavaScript、顶层 `await` 和顶层 `return` |
| 文档阅读 | Markdig、WebView2 |
| 全局输入 | MouseKeyHook、Win32 输入与窗口 API |
| 原生计算 | C++17、MSVC、x64 DLL、P/Invoke、CPU 多线程枚举和 Beam Search |
| 安装发布 | 单文件自包含发布、GitHub Actions、Inno Setup 6 |

主程序启用了 `UseWindowsForms`，主要为了 MouseKeyHook 的键值类型；项目已移除 WinForms 和 System.Drawing 的全局隐式 using，避免与 WPF 类型冲突。

### 2.2 解决方案项目

| 项目 | 路径 | 职责 |
|---|---|---|
| `TrustStar` | `src/TrustStar/TrustStar.csproj` | 主程序，WPF UI、全部业务、资源和原生核心加载 |
| `TrustStar.Shared` | `src/TrustStar.Shared/TrustStar.Shared.csproj` | 主程序与更新器共享的更新模型、令牌签名与校验 |
| `TrustStar.Update` | `src/TrustStar.Update/TrustStar.Update.csproj` | 独立 WPF 更新器，程序集名固定为 `TrustStar.update` |

### 2.3 目录地图

```text
TrustStar/
├─ TrustStar.sln                       Visual Studio / dotnet 解决方案
├─ README.md                           项目简介、基础运行和发布说明
├─ PROJECT_REUSE_GUIDE.md              本文：接手与复用指南
├─ LICENSE                             MIT 许可证
├─ notice.json                         在线自动更新清单
├─ setup.iss                           Inno Setup 安装包脚本
├─ .github/workflows/publish.yml        两阶段发布、安装包、Release、清单回写
├─ Assets/                             设计稿、原始图片和本地研究素材，不是主程序资源根目录
├─ UDP/                                本地抓包样本；已被 .gitignore 排除，可能含隐私
├─ native/ModuleOptimizer/
│  ├─ build.ps1                        原生 DLL 增量构建脚本
│  ├─ src/module_optimizer_api.*       C ABI / P/Invoke 对应接口
│  ├─ src/module_optimizer.*           CPU 搜索实现
│  ├─ src/module_optimizer_opencl.cpp  OpenCL 条件编译实现
│  ├─ src/module_optimizer_cuda.cu     CUDA 源文件；默认脚本不编译它
│  └─ bin/x64/Release/                 构建出的 TrustStar.ModuleOptimizer.Native.dll
└─ src/
   ├─ TrustStar.Shared/Updating/       更新令牌和共享模型
   ├─ TrustStar.Update/               更新器 UI、下载、校验、替换和回滚
   └─ TrustStar/
      ├─ App.xaml.cs                  启动顺序、单实例、DI、全局异常和退出清理
      ├─ TrustStar.csproj             NuGet、资源复制、原生构建、更新器发布目标
      ├─ Models/                      配置、协议事件、DPS、Buff、副本等模型
      ├─ Services/
      │  ├─ Interfaces/               服务契约
      │  ├─ Implementations/          主要业务实现
      │  ├─ Capture/                  截图引擎与窗口生命周期
      │  ├─ Protocol/                 游戏协议解码
      │  ├─ Ocr/                      OCR 引擎和模型定位
      │  ├─ Automation/               JS、调度器、宏、输入、任务互斥
      │  ├─ ModuleOptimizer/          模组目录、原生互操作
      │  ├─ ChildSession/             桌面分身
      │  └─ ServiceCollectionExtensions.cs  全部 DI 注册
      ├─ ViewModels/                  页面和窗口状态
      ├─ Views/                       主窗口、页面、弹窗、控件和遮罩
      ├─ Helpers/                     图像、输入、注册表、主题等工具
      ├─ Assets/
      │  ├─ Data/                     技能、职业、Buff、副本、场景等运行数据
      │  ├─ Models/Ocr_Models/         rec.onnx 与 rec.yml
      │  ├─ Docs/                     软件内 Markdown 文档
      │  ├─ RealtimeTriggers/         实时触发、主界面、自救、活动模板
      │  ├─ Avatars/                  玩家头像
      │  └─ Fonts/Icons/Profession/   字体和图标
      └─ UserData/VersionActivities/  随包发布的版本活动初始目录
```

**资源路径要点：**运行时使用的主程序资源位于 `src/TrustStar/Assets/`。仓库根目录的 `Assets/` 主要是设计与研究材料，不会因为放在那里就自动进入程序输出。

---

## 3. 新机器快速启动

### 3.1 环境要求

| 项目 | 要求 | 用途 |
|---|---|---|
| 操作系统 | Windows 10 / 11 x64 | WPF、Windows API、WGC、RDP、单文件发布 |
| .NET | .NET 8 SDK | 还原、编译、运行三个 C# 项目 |
| Visual Studio | 推荐 VS 2022 17.8+ | 打开 `TrustStar.sln`、调试 WPF |
| VS 工作负载 | “使用 C++ 的桌面开发” | 主程序构建前会自动编译原生模组核心 |
| C++ 工具 | MSVC x64 编译器、Windows 10/11 SDK | `build.ps1` 调用 `vcvars64.bat` 和 `cl.exe` |
| Npcap | 安装时启用 WinPcap API 兼容模式 | SharpPcap 枚举网卡与抓包 |
| 权限 | 管理员权限 | 主程序 manifest 为 `requireAdministrator` |
| WebView2 | Microsoft Edge WebView2 Runtime | 内置文档等 WebView2 功能 |
| CPU | 支持 AVX2 的 x64 处理器 | 当前原生构建使用 `/arch:AVX2` |
| Inno Setup 6 | 仅本地制作安装包时需要 | 编译 `setup.iss` |
| Git | 获取源码、打 tag、使用 CI 时需要 | 版本管理 |

建议同时安装 Visual C++ 可再发行组件。原生 DLL 使用 MSVC `/MD` 运行时；如果其他机器出现 DLL 加载失败，除了检查文件是否存在，也要检查 VC++ 运行时和 CPU 指令集。

只修改 `TrustStar.Shared` 或 `TrustStar.Update` 时不涉及主程序原生目标；只要构建主程序，就不能跳过 C++ 构建环境。

### 3.2 获取源码时不要携带本机垃圾数据

正常克隆只包含 Git 已跟踪文件。手工复制项目时，以下目录不是源码必需品：

```text
.vs/
**/bin/
**/obj/
publish/
publish_updater/
installer/
Logs/
UDP/
config.json
config.childsession.json
```

`UDP/` 和抓包文件可能含账号、角色或网络信息，不应提交或公开分发。

### 3.3 命令行启动

在 PowerShell 中执行：

```powershell
Set-Location 'D:\星痕共鸣\TrustStar'
dotnet --list-sdks
dotnet restore .\TrustStar.sln
dotnet build .\TrustStar.sln -c Debug   # 必须 0 Warning(s)、0 Error(s)
dotnet run --project .\src\TrustStar\TrustStar.csproj
```

新增或修改核心逻辑后，还须按「单元测试与异常分支验证硬性规范」运行 `dotnet test` 验证单元测试与异常分支。

若从其他目录执行，将路径替换为实际仓库路径。主程序会请求 UAC；如果网卡枚举或桌面分身失败，优先确认终端和程序是否具备管理员权限。

主程序构建时会自动执行：

```text
native/ModuleOptimizer/build.ps1 -Configuration Release
```

脚本按源文件和 DLL 时间戳做增量判断。原生 DLL 输出后，`TrustStar.csproj` 会把它复制到主程序输出和发布目录。

### 3.4 Visual Studio 启动

1. 以管理员身份启动 Visual Studio 2022。
2. 打开根目录 `TrustStar.sln`。
3. 将 `TrustStar` 设为启动项目。
4. 使用 Debug 或 Release 构建解决方案。
5. 启动后先在“启动”页确认游戏窗口、截图引擎和抓包网卡。

### 3.5 首次运行验收

至少确认：

- 主窗口正常显示，主题和字体没有异常。
- 程序目录能生成 `config.json` 和 `Logs/`。
- 能枚举到 Npcap 网卡；不抓包时也应能正常进入界面。
- `TrustStar.ModuleOptimizer.Native.dll` 已复制到主程序输出目录。
- OCR 模型 `Assets/Models/Ocr_Models/rec.onnx` 和 `rec.yml` 已复制。
- 打开“日志”能看到启动信息，必要时开启开发者模式查看 DEBUG。
- 需要截图的功能先启动截图引擎，再绑定游戏窗口。

---

## 4. 启动流程与整体架构

### 4.1 启动顺序

`App.xaml.cs` 是理解全局行为的第一入口：

```text
处理 --child-session / startChildSession 等参数
  → 尝试落地 TrustStar.update.exe.new
  → 主实例单实例互斥；必要时把分身 CLI 请求转发给现有实例
  → 构建 DI 容器
  → 加载配置并应用字体、主题
  → 初始化日志缓冲和截图守卫
  → 提前解析需要常驻的 ViewModel / Service
  → 创建 MainWindow
  → 按配置自动启动截图引擎
  → 处理分身无人值守、--auto 托盘静默等模式
```

常驻服务包括问答、副本监控、实时触发、异次元状态机、快捷键、日志遮罩、玩家状态、模组库存等。也就是说，**不打开页面不代表对应后台服务没有订阅事件**。

主题必须在任何窗口创建前应用。不要让透明遮罩抢在 `MainWindow` 前成为 WPF 自动识别的首个主窗口，否则 WPF-UI 的背景处理可能把透明窗口刷成不透明。

### 4.2 分层关系

```text
Views / XAML
    ↓ 数据绑定、命令
ViewModels
    ↓ 构造注入接口
Services.Interfaces
    ↓ DI 实现
Services.Implementations / Capture / Protocol / Automation / ...
    ↓
Windows API、Npcap、OpenCV、ONNX、V8、原生 C++、文件系统、网络
```

注册集中在：

```text
src/TrustStar/Services/ServiceCollectionExtensions.cs
```

常用生命周期约定：

- 全局状态、抓包、截图、配置、日志：Singleton。
- 玩家详情等可并存窗口 ViewModel：Transient。
- 页面 View 通常为 Transient；需要跨导航保持状态的 ViewModel 使用 Singleton。
- 常驻遮罩视图可注册 Singleton，避免宿主重复创建内容。

### 4.3 两条核心数据链

**抓包链：**

```text
SharpPcap
  → 链路层 / IPv4 分片处理
  → 场景服与辅助连接的 TCP 流重组
  → 4 字节大端长度切帧
  → Notify / FrameDown 分发、Zstd 解压
  → GameProto / PacketProcessor
  → DpsStatistics 与协议事件
  → 排行、Buff、问答、副本、玩家状态、模组库存等业务
```

**视觉与自动化链：**

```text
游戏窗口
  → ICaptureEngineService 抓帧
  → OpenCV Mat / BitmapSource
  → 1920×1080 标准帧、模板匹配、OCR
  → 状态机或 JS 脚本
  → IInputRouter / 输入模拟
  → 游戏窗口
```

### 4.4 停止与互斥不是可选项

- `CaptureBusinessLifecycleService` 在截图引擎开始停止时终止登记的 `ICaptureBusinessModule`。
- 新业务如果依赖持续抓帧，应实现该接口并注册，避免引擎停止后状态机继续按键或重新拉起引擎。
- `TaskLaneCoordinator` 和 `TaskRuntimeRegistry` 负责自动化任务互斥，避免调度器、宏和用户任务同时注入输入。
- 停止脚本或宏时必须释放按住的键；不要绕过现有停止令牌和输入路由另写一套全局输入循环。

---

## 5. 配置、日志和用户数据

### 5.1 配置文件

| 文件 | 作用 |
|---|---|
| 程序目录 `config.json` | 主实例全部应用配置，对应 `Models/AppConfig.cs` |
| 程序目录 `config.childsession.json` | 桌面分身子实例独立配置；首次以主配置为种子 |
| 根目录 `notice.json` | 发布更新清单，不是本地应用设置 |

`ConfigService` 使用“临时文件写完后替换”的方式保存，并进行默认值、非法值和旧配置迁移处理。新增配置时应同时考虑：

1. 在 `AppConfig` 中提供合理默认值。
2. 旧配置缺少字段时是否仍安全。
3. 在 `ConfigService.Load()` 中做范围限制或迁移。
4. 修改后调用 `IConfigService.Save()`。
5. 需要实时生效的模块订阅 `Changed`，或显式调用对应更新方法。

不要在程序运行时手工编辑 `config.json` 后期待程序自动读取；后续保存可能覆盖手工修改。

### 5.2 日志

**先阅读并遵守本文顶部的“日志功能硬性规范”。**这里的目录和通道说明只解释日志如何保存，不改变“模板与坐标进 DEBUG、INFO 只写实际动作、作者未定义的 INFO 必须询问、INFO / WARN / ERROR 全部收集”的要求。

主日志目录：

```text
程序目录/Logs/Log_yyyyMMdd_HHmmss.txt
```

副本监控独立日志：

```text
程序目录/Logs/Dungeon/Dungeon_yyyyMMdd_HHmmss.txt
```

日志特点：

- INFO、DEBUG、WARN、ERROR、PKT、CAPTURE、DUNGEON 分通道。
- INFO、WARN、ERROR 都必须被实际收集、保存并可检索；WARN / ERROR 不得改写成 INFO，也不得只留在 DEBUG。
- 普通重复日志会在短时间窗口内折叠。
- PKT 和 CAPTURE 绕过普通折叠，适合逐包和截图诊断。
- 单文件 20 MB、保留 14 份的轮转策略。
- 后台有界队列写盘，退出时 `App` 调用 `Flush()`。
- 对 `C:\Users\<用户名>` 形式的路径做脱敏。

副本高频事件使用 `LogDungeon()`，只写副本独立文件，不进入主日志、日志窗口和游戏内遮罩。不要把逐帧日志无节制写入 INFO。

### 5.3 常见用户数据目录

以下路径默认相对于**正在运行的程序目录**，不是始终相对于源码根目录：

| 路径 | 内容 |
|---|---|
| `UserData/Scripts/*.js` | JS 脚本 |
| `UserData/Templates/` | JS 视觉模板和调试截图 |
| `UserData/Scheduler/*.json` | 调度器配置组 |
| `Data/Macros/*.json` | 录制宏 |
| `UserData/Fonts/` | 自定义 `.ttf` / `.otf` 字体 |
| `UserData/HotKeys/` | 快捷键导出备份 |
| `UserData/DeveloperTools/` | 开发者工具截图、图集等 |
| `UserData/DungeonMonitor/` | 副本收藏、喜欢等用户状态 |
| `UserData/VersionActivities/` | 版本活动目录及用户状态 |
| `Assets/Avatars/` | 用户补充的玩家头像 |

开发调试时，它们通常落在 `src/TrustStar/bin/.../`；安装后则落在安装目录。不要误把输出目录中的运行时修改当作源码变更提交。

更新器工作目录位于：

```text
%ProgramData%/TrustStar/<安装目录哈希>/
├─ UpdateBackup/
├─ UpdateTemp/
└─ Logs/
```

其中保存更新备份、临时文件和更新器日志。卸载或排查更新问题时不要忽略这个位置。

---

## 6. 核心模块复用说明

### 6.1 截图引擎

主要接口：`Services/Interfaces/ICaptureEngineService.cs`  
主要实现：`Services/Capture/CaptureEngineService.cs`、`ScreenCapturer.cs`

| 配置显示名 | 内部模式 | 注意事项 |
|---|---|---|
| `① WGC` | WGC | 默认；复用帧池会话，失败时有 PrintWindow 兜底 |
| `② PrintWindow` | PrintWindow | 通用兜底路径 |
| `③ DXGI` | Screen | 当前实际是屏幕区域直读；游戏被遮挡时可能截到遮挡窗口 |
| `④ BitBlt` | BitBlt | 使用可复用的 DIB 会话 |
| `⑤ DWM` | DWM | DWM 共享表面；失败时回退 |

复用时必须理解以下契约：

- `Start()` / `Stop()` 控制引擎，`UpdateCaptureMode()` 和 `UpdateInterval()` 可更新配置。
- `PreviewDemand` 与 `TriggerDemand` 决定不同消费需求，不要只靠打开预览窗口判断是否有业务在抓帧。
- `FrameCaptured` 提供 WPF `BitmapSource`。
- `FrameMatCaptured` 提供三通道 BGR `Mat`，只在 `TriggerDemand` 开启时触发。
- `FrameMatCaptured` 中的 `Mat` 只在回调期间有效；异步消费必须在回调内 `Clone()` 或复制到自有缓冲，不能保存原引用。
- `CaptureOneFrame()` 返回的 `Mat` 所有权归调用方，使用后必须 `Dispose()`。
- 截图调用需要串行化；不要从多个线程直接共享底层会话并并发抓取。
- 游戏最小化、遮挡、全屏独占和不同引擎的表现不同，必须实机验证。

### 6.2 抓包、协议与统计

主要接口：`IDpsEngine`  
主要实现：`DpsCaptureService`、`PacketProcessor`、`GameProto`、`DpsStatistics`

基本使用顺序：

```text
GetDevices()
  → Start(deviceName)
  → 订阅 StatsUpdated 和所需协议事件
  → GetSnapshot() 获取当前快照
  → ResetStats() 只重置战斗统计
  → Stop() 停止抓包
```

关键区别：

- `ResetStats()`：清空伤害、治疗、技能和时间轴，保留抓包连接、TCP 重组状态、玩家资料和当前 UID。
- `Clear()`：清理范围更大，包括协议和统计状态；不要把它当成普通“刷新排行”。
- `Stop()`：停止设备与定时器并清理 TCP 状态。
- `StatsUpdated` 默认约每 250 ms 发布快照。

所有协议事件都应按**抓包后台线程事件**处理。更新 WPF 属性前切回 UI 线程；不要在工作线程直接创建或修改依赖 UI 线程的对象。

`IDpsEngine` 还暴露：

- `SyncContainerDataReceived`：模组库存等容器数据。
- `TeleportNoticeReceived`、`ShowMessageReceived`：活动和问答。
- `BossDeadlySkillCdReceived`、`EnemyEntityAttrsReceived`：副本技能状态。
- `PlayerBuffEffectReceived`、`EnemyDebuffApplied`：Buff 与告警。
- `TeamRosterUpdated`、`TeamInfoUpdated` 等：队伍状态。
- `SelfPoseUpdated`、`SelfSceneUpdated`、`SceneContextReset`：坐标、场景和换场景重置。

修改协议时，优先在 `PacketProcessor` 中保持“累积增量状态后发布完整事件”的模式，不要把半包、字段不完整的原始状态直接交给 UI。

### 6.3 OCR

主要接口：`IOcrService`  
模型：`Assets/Models/Ocr_Models/rec.onnx`、`rec.yml`

当前能力是 PP-OCR rec 单行文本识别：

- 支持帧内 ROI 或已裁剪单行图。
- 不包含整帧文字检测与多行布局分析。
- 默认首次识别时惰性加载；可调用 `WarmupAsync()` 预热。
- 默认自动探测 `Assets/Models/Ocr_Models`，也保留两个旧目录兼容候选。
- `OcrOptions.ExecutionProvider` 当前仅支持 CPU，其他值应视为回退 CPU。
- `RecognizeRegion` 的 ROI 是输入帧坐标；如果接入 1080P JS 视觉 API，应使用已经归一化的标准帧。

OCR 调用成本高于单点比色和模板匹配。状态轮询中优先使用模板、像素或较小的 ROI，不要每帧做整屏 OCR。

### 6.4 坐标归一化与局部遮罩

`IRenderContextManager` 负责：

- 把任意窗口尺寸截图归一化为 1920×1080 标准帧。
- 把 1080P 逻辑点击坐标转换回当前客户区物理坐标。
- 标记明显偏离 16:9 的视口；此时模板和 ROI 可能失准。

`IOverlayRegionHost` 可复用为新的游戏内局部遮罩：

```text
Show(regionKey, content, defaultTopDip)
Refresh(regionKey)
SetCustomOffset(regionKey, xDip, yDip)
Hide(regionKey) / HideAll()
```

区域支持点击穿透和 ALT 拖动。位置是相对游戏客户区左上角的 DIP；需要持久化时订阅 `OffsetCommitted` 并写入配置。每个业务使用稳定且唯一的 `regionKey`。

### 6.5 自动化、JS、调度器与宏

权威文档：

- `Assets/Docs/JsApiReference.md`
- `Assets/Docs/SchedulerUsageGuide.md`
- `Assets/Docs/RecordUsageGuide.md`

基本目录：

```text
UserData/Scripts/*.js          JS 脚本
UserData/Templates/            模板图片
UserData/Scheduler/*.json      调度组
Data/Macros/*.json             键鼠与定位宏
```

JS 脚本要点：

- ClearScript V8 宿主，支持顶层 `await` 和顶层 `return`。
- 使用文档已列出的 `log`、`sleep`、`automation`、`file`、`vision` 等 API。
- 文件 API 仅限脚本目录，模板 API 仅限模板目录，存在路径穿越防护。
- 循环中应包含可取消的 `sleep()`，不要写无等待的空转死循环。
- 调度器注入 `env.iteration` 和 `env.groupName`；单独运行时没有正常调度上下文。
- 视觉与点击统一使用 1080P 逻辑坐标。
- 当前主程序 `ConfigService` 会把键鼠驱动统一归一为“物理键鼠”；旧文档中关于其他游戏的驱动档位描述不能直接套用到当前游戏。

调度器支持 `JsScript`、`Shell`、`KeyMouse` 任务。复用 Shell 任务时必须限制来源，不要执行不可信配置组中的命令。

### 6.6 副本监控

副本数据位于：

```text
Assets/Data/DungeonMonitor/Dungeons/<副本名>/
├─ profile.json
└─ voice/
```

核心模型为 `DungeonProfile`：

- `Skills`：技能 ID、显示名、危险级别、目标类型、提示、语音和是否播报。
- `AlertBuffs`：需要高亮和提醒的队友 Buff。
- `BossPhases`：按技能 ID 列表或前缀区分多阶段 Boss。
- `GenericWarnClip` / `TeamAlertClip`：通用语音。
- `Severity`：`Normal`、`Warning`、`Deadly`。
- `TargetKind`：`target`、`all`、`named` 或空。

副本服务消费 Boss 预告、实体读条、Buff 和队伍事件；界面与语音不应各自重复解析协议。

### 6.7 桌面分身

主要代码：`Services/ChildSession/`  
详细使用说明：`Assets/Docs/child-session-guide.md`

复用该模块前需要保留：

- 主实例与子实例参数区分。
- 子实例跳过主单实例限制的行为。
- 独立配置 `config.childsession.json`。
- 独立 WebView2 缓存。
- 主实例命名管道转发。
- RDP 会话归属、诊断、注销和异常退出清理。
- Windows 凭据管理器保存自动登录凭据；凭据不写入 `config.json`。

不要把桌面分身简化成普通的第二个进程启动按钮，其核心价值在独立 Windows 会话与输入窗口隔离。

### 6.8 窗口前台保护（所有按键/点击统一入口）

所有向游戏窗口发送的按键/点击都必须经过 `IForegroundInputGuard`，不要直接裸发 `Win32Input` / `InputSimulationService` 动作，避免游戏窗口不在前台时把按键/点击误发到其他窗口。

主要代码：`Services/InputGuard/`

| 文件 | 作用 |
| --- | --- |
| `IForegroundInputGuard.cs` | 统一入口接口 + `ForegroundInputStrategy` 枚举；`TryClickWindowButton`、`IsInputFaulted`、`TryReleaseMouseButton` |
| `ForegroundInputGuard.cs` | 实现：前台判断、策略执行、防误点校验、光标回读、注入结果校验、up 兜底与输入故障锁、租约释放 |
| `ForegroundInputLease.cs` | 一次动作的前台租约（`IDisposable`） |
| `Helpers/Input/Win32Input.cs` | 底层注入：`MouseClick` 返回 `Success / Failed / Unknown` 三态，`SendInput` / `SetCursorPos` 开启 `SetLastError` |

设置项：设置页「窗口前台保护 → 游戏未在前台时」，配置字段 `AppConfig.RealtimeNotForegroundAction`（DI 单例：`IForegroundInputGuard → ForegroundInputGuard`）：

| 值 | 含义 |
| --- | --- |
| `临时置顶`（`AppConfig.RealtimeNotForegroundActivate`，默认） | 临时 `SetWindowPos(HWND_TOPMOST)` 并激活游戏窗口后执行；执行完 `Dispose` 立即取消置顶（原本就置顶的窗口不取消），**不归还/切换焦点**——避免每次动作在游戏与原窗口间来回切前台导致闪烁和点击失效 |
| `暂停等待`（`AppConfig.RealtimeNotForegroundPause`） | 轮询等待游戏窗口回到前台再执行；默认最多等 30 秒，超时或 `CancellationToken` 取消则本次不执行 |

旧配置值「暂停并等待 / 自动切回游戏并继续」以及其它非法值由 `ConfigService.Load` 统一升级为默认「临时置顶」；策略实时读取配置，运行中切换立即生效。

接口用法（cv2 模板识别后点击/按键的典型业务）。`Acquire`、`TryPressKey`、`TryClickWindow` 等调用可能等待前台或输入租约，**只能在自动化后台流程中执行**；UI 命令必须通过异步流程卸载并传递取消令牌，不得在 UI 线程直接调用：

```csharp
public class MyAutomation
{
    private readonly IForegroundInputGuard _guard; // 构造函数注入

    // 识别到模板后点击客户区坐标；返回 false 表示本次没点出去（取消/等待超时/置顶失败/坐标越界），跳过本轮即可
    public bool ClickTemplate(IntPtr hwnd, int clientX, int clientY, CancellationToken ct)
        => _guard.TryClickWindow(hwnd, clientX, clientY, ct);

    // 按键：virtualKey 为虚拟键码；返回 false 表示本次没按出去
    public bool PressKey(IntPtr hwnd, ushort virtualKey, CancellationToken ct)
        => _guard.TryPressKey(hwnd, virtualKey, ct);
}
```

需要连续动作（按住→延迟→抬起、拖拽）时用租约把整段包住，结束自动释放：

```csharp
// 调用方已确保这里是 async 后台方法；holdMs 的合法范围沿用配置契约。
if (holdMs is < 5 or > 500)
    throw new ArgumentOutOfRangeException(nameof(holdMs));

using ForegroundInputLease? lease = _guard.Acquire(hwnd, ct);
if (lease == null) return; // 本次不执行

try
{
    Win32Input.KeyDown(vk);
    // 可取消异步等待，禁止用 Thread.Sleep 阻塞当前线程。
    await Task.Delay(holdMs, ct).ConfigureAwait(false);
}
finally
{
    // 取消、延迟异常或按下结果未知时也必须抬起；抬起失败继续走输入故障锁。
    Win32Input.KeyUp(vk);
}
// using 结束：自动释放临时置顶（不归还焦点）
```

行为约定（AI 修改时必须保持）：

- `IsForeground(hwnd)` = `GetForegroundWindow() == hwnd`；已在前台直接放行，不置顶不等待。
- 失败即跳过（fail-closed）：`Acquire` 返回 `null`、`TryPressKey` / `TryClickWindow` / `TryClickWindowButton` 返回 `false` 时本次动作没有发出，调用方不得推进状态；下一帧/下一轮重新识别到模板再调用即可。`Acquire` 可传 `waitTimeout`（`TimeSpan.InfiniteTimeSpan` 表示只靠取消结束）。
- 防误点校验：目标必须是《星痕共鸣》游戏窗口（进程 `Star`，或窗口类 `UnityWndClass` 且标题含「星痕共鸣」，见 `GameWindowFinder.IsGameWindow`）；窗口存活、未最小化、客户区尺寸有效；点击坐标必须在客户区内；等待/置顶结束后执行前再校验一次窗口与前台状态。
- **输入注入校验（P0）**：`TryClickWindowButton` 在光标移动后 `GetCursorPos` 回读（2px 容差、最多 2 次），不到点跳过并记 WARN；按下前再次确认前台；`Win32Input.MouseClick` 区分 `Success / Failed / Unknown`，`SendInput` 成功只代表事件已注入输入流，**不代表游戏已处理**；按下到抬起保持时长读取 `AppConfig.ClickHoldMs`（默认 20ms，范围 5–500ms）。
- **up 兜底与输入故障锁**：调用按下前先按“可能已注入”置位，`finally` 必执行抬起（含结果未知时补发）；`down` 明确失败记 WARN 且不判成功；抬起最多再补发一次，仍失败/未知记独立 ERROR、置 `IsInputFaulted` 故障锁并禁止后续自动点击，需重启程序恢复。`InputRouter` 的点击、拖拽抬起与 `InputSimulationService.ClickScreen` 也接入了同一原则。
- 临时置顶失败（前台锁/句柄失效）会撤销本次加的置顶并返回 `null` / `false`，不盲发输入。
- 释放只取消置顶、不归还焦点：租约 `Dispose` 只对临时置顶做 `SetWindowPos(HWND_NOTOPMOST, SWP_NOACTIVATE)`，不把焦点还给原窗口；后续动作游戏仍在前台直接放行，避免频繁切换前台造成窗口闪烁与点击失效（用户实测：归还窗口会导致点击过快时点击失败）。
- 日志：不新增 INFO；过程详情（策略、坐标、置顶结果、注入结果）写 DEBUG；等待超时、置顶失败、安全校验未通过、目标不是游戏窗口、注入失败、输入故障写 WARN / ERROR（置顶失败 5 秒内节流一条 WARN）。

### 6.9 点击效果校验（`Services/ClickVerification/`，与注入校验分层）

`SendInput` 成功不等于按钮生效；点击后是否生效必须由业务层按画面新帧确认。通用校验内核位于 `Services/ClickVerification/`：

| 文件 | 作用 |
| --- | --- |
| `ClickEffectSpec.cs` | 声明点击后期望效果（`Func<Mat,bool>`）、整体超时 `TimeoutMs`、帧停滞超时 `FrameTimeoutMs`、连续确认帧数 `ConfirmFrames` |
| `ClickEffectWatch.cs` | 非阻塞轮询器：只接受**帧序号大于基准序号且截帧时间不早于点击完成时刻**的新帧；连续 N 张新帧满足才 `Confirmed`；持续有新帧但到截止未满足返回 `TimedOut`，帧流停滞超时独立返回 `NoNewFrame` |
| `IClickEffectVerifier.cs` / `ClickEffectVerifier.cs` | 点击前预检 `IsAlreadySatisfied` + 点击后 `Begin`；DI 注册为 Singleton |
| `ClickEffectStatus.cs` | `ClickEffectStatus`（`NotRequested / Confirmed / AlreadySatisfied / TimedOut / NoNewFrame / Cancelled / Skipped`）、`ClickEffectPollResult`、`ClickResult(DispatchOk, Effect)` |

业务接入约定：

- 点击注入成功（`DispatchOk`）后不直接推进状态，必须创建 `ClickEffectWatch` 并每 tick 轮询；确认后才推进，`NotRequested` 用于未要求效果校验，`Skipped` 用于注入失败未执行校验。
- 点击前先做效果预检；若预期效果已成立，跳过点击并直接恢复/推进状态，不照常点击后靠新帧确认。
- 识别点击是否生效要结合控件自身语义：例如异次元「导航」点击后按钮应立即消失，当前方案为模板连续稳定命中约 0.45s 后再点击（避开面板刚出现/地图过渡期吞点击），点击注入后用点击后的新帧确认 `Btu_Carnival_Nav` 在 ROI 内连续 2 帧消失即判定生效；自动寻路的坐标/位移是异步结果（可能延迟或抓包缺失），不作为点击生效的必要条件。仅靠模板消失容易与加载、遮挡、识别失败混淆的按钮仍需使用复合条件。
- 超时重试前必须四项复核：仍在当前步骤/界面、有新鲜帧、预期效果仍未出现、被点击控件仍在且允许重试；复核发现界面已切换则转状态恢复，不重击旧坐标。
- 帧停滞 `NoNewFrame` 时暂停重试并记 WARN，不得因拿不到校验帧而反复盲点。
- 取帧通过业务自己的双缓冲/截图回调获取 `Mat`，只在校验调用期间使用，不跨线程持有或释放。
- 目前仅异次元「导航」一个点击点接入完整闭环（`YiciyuanAutomationService.TickClickNavWithVerification` 等）；其余三个导航点击点及 P2（实时触发、自救、JS 脚本）待扩展，扩展时应优先把重试/复核/恢复控制流从业务抽到 `ClickVerification` 复用。

---

## 7. 数据与素材定制

### 7.1 常用数据文件

| 文件或目录 | 用途 |
|---|---|
| `Assets/Data/professions.json` | 职业目录 |
| `Assets/Data/schools.json` | 流派与阶段信息 |
| `Assets/Data/skills.json`、`skill_names.json`、`skills.csv` | 技能名称与说明 |
| `Assets/Data/buffs.csv`、`buff_table.csv`、`buff_watchlist.csv` | Buff 目录与重点监控 |
| `Assets/Data/玩家ID名字.csv` | UID 到玩家名的补充映射 |
| `Assets/Data/module_recommendations.json` | 模组流派推荐 |
| `Assets/Data/SceneCatalog/scene_catalog.json` | 场景目录 |
| `Assets/Data/RealtimeTriggers/unstable_dungeons.json` | 不稳定空间副本池 |
| `Assets/Data/DungeonMonitor/dungeon_seasons.json` | 副本赛季目录 |
| `UserData/VersionActivities/activities.json` | 版本活动初始目录 |
| `Assets/Data/softball/软弹弹问答时间_题库.json` | 问答题库 |

修改后先验证 JSON / CSV 编码、字段名和 ID 类型，再构建。`TrustStar.csproj` 对 `Assets/Data/**/*` 使用 `PreserveNewest` 复制；调试时若旧输出未更新，可重新构建或检查输出文件时间。

### 7.2 新增副本方案

最小结构示例：

```json
{
  "Id": "my_dungeon",
  "DungeonName": "示例副本",
  "Name": "示例副本 · 示例Boss",
  "BossName": "示例Boss",
  "Description": "方案说明",
  "GenericWarnClip": "skill_generic",
  "TeamAlertClip": "team_alert",
  "BossPhases": [],
  "Skills": [
    {
      "SkillId": 1234567,
      "Name": "示例技能",
      "Severity": "Warning",
      "TargetKind": "all",
      "TargetHint": "全团",
      "Advice": "注意躲避",
      "VoiceClip": "skill_1234567",
      "Announce": true
    }
  ],
  "AlertBuffs": []
}
```

步骤：

1. 在 `Dungeons/` 下新建副本目录。
2. 添加 `profile.json`，保证 `Id` 稳定且唯一。
3. 用实机抓包校准技能 ID、Buff ID、目标类型和阶段归属。
4. 语音文件放入该副本 `voice/`，`VoiceClip` 不写扩展名。
5. 缺少语音时可使用系统 TTS 兜底，但不能用 TTS 代替技能 ID 正确性验证。
6. 在副本页检查加载、切换、遮罩、日志和语音。
7. 需要进入赛季目录时同步维护 `dungeon_seasons.json`。

### 7.3 头像、语音和文档

- 玩家头像：放入运行目录 `Assets/Avatars/`，命名为 `{UID}.png`、`jpg`、`jpeg`、`webp` 或 `bmp`。
- 问答语音：`Assets/Data/softball/voice/` 下放 `correct.*` 和 `wrong.*`；缺失时可回退系统 TTS。
- 副本语音：优先放各副本自己的 `voice/` 目录。
- 软件内文档：放 `Assets/Docs/*.md`（csproj 通配复制，新增 md 不用改 csproj），由内置文档阅读器打开。**写作样式与「文档」按钮的调用接线方法见根目录 `AGENTS.md` 第 7 章**：新增/修改代码采用异步读取文件后经 `IWindowService.ShowDocViewerDialog` 展示；`DocViewerWindow.ShowDoc` 是含同步磁盘读取的存量便捷入口，不得作为非阻塞范例直接照搬；简短说明用 `_dialog.ShowInfo`；样式以 `mouse-drive.md`、`hotkey-guide.md` 为样板。
- 活动、主界面、自救模板：放 `Assets/RealtimeTriggers/` 对应子目录，并同步代码中的模板目录和 ROI 约定。

第三方游戏图标、字体、语音和素材的版权不因仓库代码采用 MIT 就自动转为 MIT。公开复用或再分发前应单独确认授权。

---

## 8. 新增功能的标准接法

### 8.1 新增一个普通页面

推荐顺序：

1. 在 `Models/` 定义独立数据模型。
2. 在 `Services/Interfaces/` 定义服务接口。
3. 在 `Services/Implementations/` 或对应功能目录实现服务。
4. 在 `ViewModels/` 创建 ViewModel，通过构造函数注入接口。
5. 在 `Views/Pages/` 创建 XAML 页面和代码后置。
6. 在 `ServiceCollectionExtensions.AddStarTrustServices()` 注册服务、ViewModel 和 View。
7. 在 `Views/MainWindow.xaml` 添加导航项；独立弹窗则参考伤害排行，不必设置 `TargetPageType`。
8. 如需启动即运行，在 `App.xaml.cs` 显式解析服务；不要依赖“用户打开过页面”作为初始化条件。
9. 添加日志、配置默认值和异常处理：显式覆盖空值、参数越界、IO 异常，`try-catch` 不得吞错（见顶部「代码健壮性、异常处理与零警告硬性规范」）。
10. 页面命令与 ViewModel 耗时操作全异步并支持取消，严禁 UI 阻塞；为核心逻辑补覆盖异常分支的单元测试，做零警告构建并执行 `dotnet test`，再做页面切换、重复打开、退出和配置恢复验证。

DI 示例：

```csharp
services.AddSingleton<IMyFeatureService, MyFeatureService>();
services.AddSingleton<MyFeatureViewModel>();
services.AddTransient<MyFeaturePage>();
```

如果页面每次进入都应重置，可让 ViewModel 也使用 Transient；如果持有热键、订阅、录制或运行状态，通常使用 Singleton，并实现可靠清理。

### 8.2 新增抓包事件

1. 在 `Models/` 定义事件模型。
2. 在 `GameProto.cs` 添加必要字段解码，只解实际需要的字段。
3. 在 `PacketProcessor.cs` 识别服务、方法和增量字段。
4. 在 `IDpsEngine` 定义事件，在 `DpsCaptureService` 转发。
5. 明确事件所在线程，并由订阅方负责 UI 调度。
6. 在换场景、停止抓包和 `Clear()` 时清理旧状态。
7. 对实体增量维护有界缓存和过期清理，避免字典无限增长。
8. 按顶部单测规范为解码、流重组和增量处理补单元测试，覆盖空缓冲区、截断/非法长度、乱序边界、解压/解码异常及失败后状态清理。
9. 使用实机样本验证粘包、拆包、乱序、Zstd 和场景切换；实机回归不能替代异常分支单测。

不要只用一个“理想完整包”验证解析器。现有实现大量处理的是分片、乱序、连接切换和字段增量，这些才是稳定性的关键。

### 8.3 新增依赖截图的自动化业务

必须同时处理：

- 截图引擎未启动时的引导，参考 `EngineGuard`；功能入口/启动/预览/开关的前置判断只能由截图引擎判定（见顶部「功能入口与启停判断硬性规范」），不得用抓包、玩家状态、界面检测或 ViewModel 乐观状态作门槛。
- `TriggerDemand` 的申请与释放。
- `FrameMatCaptured` 的帧生命周期。
- 1080P 标准帧与实际点击坐标转换。
- `ICaptureBusinessModule.StopForCaptureEngineStopped()`。
- 自动化任务互斥、取消令牌、停止时释放按键。
- 核心状态机、重试/取消和兜底逻辑必须按顶部单测规范补单元测试，覆盖空帧/空模板、ROI 越界、IO/识别异常、取消与资源释放；实机回归不替代异常分支单测。
- 游戏不在前台时的策略：统一走 `IForegroundInputGuard`（见 6.8）。
- 点击后若需确认按钮生效：按 6.9 用 `IClickEffectVerifier` / `ClickEffectWatch` 以点击后的新帧做效果校验，不要靠固定 `Thread.Sleep` 或单次旧帧判断。
- 模板缺失、ROI 越界、OCR 失败和识别超时。
- 页面未打开时是否仍需后台运行。
- 模板命中状态、相似度、ROI、点击目标和全部坐标只写 DEBUG；INFO 只在动作实际执行后说明执行了什么。
- 新增 INFO 前必须找到作者现有定义或取得作者明确确认，AI 不得自行补写。

### 8.4 新增配置和日志

- 配置写入 `AppConfig`，非法值处理写入 `ConfigService`。
- 配置校验、迁移和保存恢复等核心逻辑必须补单元测试：覆盖 `null`/缺字段、非法范围、文件缺失/占用/损坏 JSON、写入失败不破坏旧文件及取消清理；IO 测试使用独立临时目录，不触碰真实用户配置。
- 业务前缀保持统一，例如 `[DPS]`、`[UPDATE]`、`[模组计算]`，便于检索。
- 高频抓包用 PKT，高频副本用 DUNGEON，逐帧诊断不要默认写 INFO。
- 模板名称、命中情况、相似度、阈值、ROI、目标详情和所有坐标统一进入 DEBUG。
- INFO 不附点击目标坐标，不写识别过程，只记录已经实际执行的动作；失败动作不得用 INFO 报成功。
- 作者未写或未确认的 INFO 不得由 AI 凭空新增；需要先问作者输出位置、文案和触发时机。
- INFO、WARN、ERROR 均必须收入日志并可检索，WARN / ERROR 保留原级别，不能只放进 DEBUG。
- 异常日志至少保留模块、操作和错误信息；需要堆栈时使用 DEBUG，避免普通界面被堆栈刷屏。
- 不记录 Windows 密码、Mirror CDK、完整令牌、抓包原文或其他敏感信息。

---

## 9. 原生模组计算核心

### 9.1 调用关系

```text
SyncContainerData 抓包事件
  → ModuleInventoryService 维护模组库存
  → ModuleCalculatorViewModel 组装筛选条件
  → ModuleOptimizerService 过滤、选择算法、合并与排序
  → NativeModuleOptimizer 封送结构体
  → TrustStar.ModuleOptimizer.Native.dll
  → 返回组合索引和评分
```

主要文件：

- `Services/Implementations/ModuleInventoryService.cs`
- `Services/Implementations/ModuleOptimizerService.cs`
- `Services/ModuleOptimizer/NativeModuleOptimizer.cs`
- `Services/ModuleOptimizer/ModuleOptimizerNativeMethods.cs`
- `native/ModuleOptimizer/src/module_optimizer_api.h`

### 9.2 手工构建

在仓库根目录执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\native\ModuleOptimizer\build.ps1 -Configuration Release -Force
```

输出：

```text
native/ModuleOptimizer/bin/x64/Release/TrustStar.ModuleOptimizer.Native.dll
```

不加 `-Force` 时按时间戳增量构建。主程序正常 Build / Publish 会自动调用该脚本，通常不需要手工执行。

### 9.3 修改接口时的硬约束

- C++ 头文件和 C# `StructLayout` 必须同步修改，包括字段顺序、类型、位数和调用约定。
- 导出名为 Cdecl；C# 使用 `ExactSpelling = true`。
- C++ 返回的结果内存必须由 `mo_free_solutions` 释放，不能跨边界使用另一种分配器释放。
- 字符串和数组指针只在原生调用期间有效，必须遵守现有封送代码的生命周期。
- 修改后同时测试空库存、库存不足、无结果、最大结果数和取消路径。
- 当前低层适配器限制组合数为 1～6、模组数最多 4095、结果最多 1000、工作线程 1～64；业务层 `ModuleOptimizerService` 当前只接受 4、5、6 模组组合。

### 9.4 当前 GPU 状态

不要仅凭存在 `.cu` 和 OpenCL 源码就宣称 GPU 已启用：

- 默认 `build.ps1` 没有定义 `USE_OPENCL`。
- 默认脚本没有编译 `module_optimizer_cuda.cu`。
- 因而当前默认可交付路径应视为 CPU 实现，CUDA / OpenCL 能力检测和源码属于扩展基础。
- 若要启用 GPU，需要补充编译定义、依赖、链接、内核构建、错误处理、结果一致性和多硬件验证，不能只改一个开关。

原生库加载失败时，模组计算无法退化成纯 C# 等价实现；日志会提示检查 `TrustStar.ModuleOptimizer.Native.dll`。

---

## 10. 构建、发布、安装与自动更新

### 10.1 本地 Release 发布

示例版本号仅为演示：

```powershell
Set-Location 'D:\星痕共鸣\TrustStar'
dotnet publish .\src\TrustStar\TrustStar.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:Version=0.1.0 `
  -p:FileVersion=0.1.0.0 `
  -p:AssemblyVersion=0.1.0.0
```

输出目录：

```text
src/TrustStar/bin/Release/net8.0-windows10.0.22621.0/win-x64/publish/
```

应包含：

- `TrustStar-Trust与你同在！.exe`
- `TrustStar.update.exe`
- `TrustStar.ModuleOptimizer.Native.dll`
- `Assets/`、`UserData/` 等运行资源

本地未注入 `UpdaterSha256` 时，`BuildAndCopyUpdater` 会以固定版本 `0.0.10` 发布并复制更新器，运行时跳过更新器哈希 pin 校验。**这只是开发便利，不应作为正式发布的替代流程。**

### 10.2 本地制作安装包

`setup.iss` 读取的是仓库根目录 `publish/`，不是直接读取上述深层输出目录。因此：

1. 先完成 Release 发布。
2. 将发布输出完整整理到根目录 `publish/`，避免残留旧文件混入。
3. 确认其中包含主程序、更新器、原生 DLL 和资源。
4. 执行：

```powershell
& 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe' /DAppVersion=0.1.0 .\setup.iss
```

默认输出：

```text
installer/TrustStar-setup.exe
```

安装器默认安装到 `%LocalAppData%\TrustStar`，要求管理员和 x64 兼容系统。安装包会排除 `TrustStar.update.exe.new`；绿色更新包则需要它。

### 10.3 GitHub Actions 正式发布

工作流：`.github/workflows/publish.yml`

推送 tag 示例：

```powershell
git tag v0.1.0
git push origin v0.1.0
```

发布流程：

1. 第一阶段发布固定版本更新器并计算 SHA256。
2. 第二阶段发布主程序，把 `UpdaterSha256` 注入程序集元数据。
3. 整理 `publish/`，附加 `TrustStar.update.exe.new`。
4. 检查 exe 名、版本、更新器固定版本、实际哈希和程序集内注入值。
5. 生成 `TrustStar_vX.Y.Z.zip` 并计算 SHA256（哈希只写入 `notice.json`，不生成 `.sha256` 资产）。
6. 编译 `TrustStar-setup-vX.Y.Z.exe`。
7. 生成并保留历史版本哈希的 `notice.json`（`version` / `release_note` / `download_url_template` / `cnb_download_url_template` / `download_urls` / `sha256`），主程序版本、下载模板和资产命名统一由 tag 控制。
8. tag 触发时创建 Release（正文写入更新说明），只上传两个资产：`TrustStar_vX.Y.Z.zip` 与 `TrustStar-setup-vX.Y.Z.exe`，并把 `notice.json` 提交回 `main`。
9. 再触发 `mirrorchyan_release.yml` 上传 zip / exe 到 Mirror酱（RID `TrustStar`，`TrustStar-setup-*.exe` 对应 win/x64，`TrustStar_*.zip` 对应 win/空 arch），并触发 `mirrorchyan_release_note.yml` 同步更新日志。
10. 手动 `workflow_dispatch` 只上传 workflow artifact，不创建 Release，也不回写更新清单。

注意：

- tag 应打在 `main` 最新提交上，否则自动回写 `main` 可能失败。
- 工作流需要 `contents: write` 与 `actions: write` 权限（后者用于触发 Mirror酱工作流）。
- 两个 Mirror酱工作流通过 `github.repository_owner == 'TrustNTE'` 限制仅仓库所有者可运行，需要配置 Actions Secret `MirrorChyanUploadToken`。
- 其他 CI 环境若设置 `CI=true`，主项目会强制要求 `UpdaterSha256`，这是 fail-closed 守卫，不要绕过。
- **Release 下载页固定只保留两个资产**：完整更新包 zip 和安装包 exe；不发布 `.sha256`、`notice.json`、增量清单、`f_*` 分片或单独更新器。
- CNB 侧增量清单与变化文件放在 `updates` 分支，不增加 GitHub / CNB Release 下载页的资产数量。

### 10.4 更新链路与保留数据

正常更新链路：

```text
主程序读取 main 分支 notice.json（CNB raw 优先，失败自动切 GitHub raw）
  → 比较程序集版本与可选灰度 gray
  → 更新窗口：CNB 国内镜像（主渠道，优先清单增量）/ GitHub Releases（浏览器打开完整包页面）/ Mirror酱 / 网盘 / QQ群
  → 创建带 30 分钟过期时间的 HMAC 更新令牌（清单地址 + 清单 SHA256；同时附完整 zip 回退令牌）
  → 校验本地更新器 SHA256（正式构建）
  → 启动 TrustStar.update.exe 并退出主程序
  → 更新器验证令牌、下载域名白名单（含 cnb.cool）、过期时间
  → 有 manifest 字段：校验 files.json SHA256 → 逐文件比对本地哈希，只下载变化文件
  → 清单下载 / 校验 / 增量任一步失败：回退完整 zip（优先清单 full，其次 --fallback 令牌）
  → 无 manifest 字段（例如 GitHub 兜底通知）：直接下载完整 zip → 校验整包 SHA256 → 校验 zip 结构 → 解压
  → 备份并替换文件；失败按 journal 回滚
  → 启动新主程序
  → 主程序把 TrustStar.update.exe.new 按内容落地为正式更新器
```

当前实际行为：

- 更新提示主源顺序为 CNB raw（`https://cnb.cool/TrustNTE/TrustStar/-/git/raw/main/notice.json`）→ GitHub raw，每个源单独 4 秒超时，任一源失败或内容异常时自动尝试下一个源；全部失败才提示网络错误。
- `notice.json` 解析字段：`version`、`release_note`、`download_url_template`、`cnb_download_url_template`、`download_urls { github, cnb }`、`sha256[version]`、`manifest { url, sha256 }`；同时兼容旧的 `manifest_url_template` / `manifest_sha256` 字段。主下载地址取 CNB，GitHub 仅作浏览器外链入口。
- 更新弹窗与 TrustNTE 对齐：CNB 国内镜像（`cn.png`，文案「国内直连，优先增量更新，只下载变化文件」）、GitHub Releases（`icon_github.png`，仅 `Process.Start` 打开 releases 页面）、Mirror酱、网盘加速下载（蓝奏云 / 夸克 / 百度）、QQ 群 554037350（<https://qm.qq.com/q/hCqYILN8fS>），底部「跳过此版本 / 不再提示 / 取消」。
- `UpdateWindowViewModel.BuildUpdaterArgs`：始终构造完整包令牌 `--fallback`；有 manifest 时传 `-I --source cnb --manifest="<清单令牌>" --fallback="<完整包令牌>"`，无 manifest 时传 `-I --source cnb --manifest="<完整包令牌>"`。
- 更新器把 `.json` 结尾的 `--manifest` 识别为清单：清单下载、校验（≤20MB、≤5000 条）和增量准备整体包在 try 中，任一步异常都回退完整 zip；优先使用清单的 `full`，其次使用 `--fallback` 令牌；完整 zip 仍校验 SHA256、zip 结构与回滚日志。
- 旧版客户端（v0.0.12 及更早）的更新器白名单不含 `cnb.cool` 且不支持 `--fallback`，无法直接验证 CNB 清单，需手动升级一次到 v0.0.13；从 v0.0.13 起才具备 CNB 增量与失败回退能力。
- 每次发版仍会重新生成完整 zip 并上传 Release（GitHub 与 CNB 各一份，供安装包用户和增量失败兜底）；清单模式下玩家只下载变化文件。
- 以 `v0.0.12` 为例：zip 约 307.8MB，安装包约 234.8MB；zip 解压后约 332MB，主要由主程序单文件 exe（约 148MB）、更新器 exe（约 75MB）、更新器副本 `.new`（约 75MB）和 `Assets`（约 34MB）组成。当前主程序是自包含单文件 exe，只改代码也会重建整个 exe 作为「变化文件」，所以单次增量通常仍需下载约 148MB 主程序；要真正只下几 MB，需要额外采用二进制差分补丁或拆分业务 DLL、改为非单文件发布。
- 更新时保留或跳过：`config.json`、`Logs/`、`UserData/`、`Data/`、`TrustStar.update.exe`、`TrustStar.update.pdb`；**不要跳过 `TrustStar.update.exe.new`**（它是随包附带的新更新器副本）。
- `TrustStar.update.exe.new` 由主程序启动时比对内容：与现有更新器不同则替换，相同则保留，避免重复写盘。

### 10.5 CNB 旁路清单式增量发布（方案 A，已接入）

单仓库双分支双通道：`main` 存源码 + `notice.json`；orphan 分支 `updates` 存根目录 `files.json` 清单与 `v{version}/files/...` 变化文件；Releases 只放完整包 zip 与安装包 exe。

涉及文件：

- `.cnb.yml`：CNB 流水线（每天 04:17 定时 + `web_trigger_publish` + `api_trigger_publish`），运行 `python tools/cnb/publish_incremental.py --cnb-token "$CNB_TOKEN"`。
- `tools/cnb/publish_incremental.py`：移植自 TrustNTE 的旁路清单式增量发布脚本，已适配 TrustStar 资产名（`TrustStar_v{version}.zip` / `TrustStar-setup-v{version}.exe`）与跳过规则（`config.json`、`TrustStar.update.exe`、`TrustStar.update.pdb`；目录 `Logs` / `log` / `UserData` / `Data`；不跳过 `TrustStar.update.exe.new`）。
- `updates` 分支：`files.json` 位于分支根目录，变化文件按 `v{version}/files/<相对路径>` 存放；manifest 的下载地址使用固定 commit 的 CNB raw URL：
  `https://cnb.cool/TrustNTE/TrustStar/-/git/raw/<updates分支commit>/files.json`
- 注意 CNB raw 正确格式是 `/-/git/raw/...`，`/-/raw/...` 返回 HTML 页面不可用。

发布脚本流程：

1. 读取 GitHub Release（默认 `TrustNTE/TrustStar` 最新 Release 或 `--version` 指定版本）。
2. 在 CNB 确保 tag / Release 存在，把 zip 与 exe 同步到 CNB Release（资产名、大小一致时跳过上传）。
3. 解压完整包逐文件计算 SHA256，跳过更新器不会替换的文件/目录。
4. 与 `updates` 分支上一版 `files.json` 比对，只把新增或变化的文件推到 `updates` 分支的 `v{version}/files/...`，并重写根目录 `files.json`（包含 `version`、`full { url, sha256, size }`、`files [{ path, size, sha256, url }]`）。
5. 用 `updates` 分支最新 commit 的固定 raw URL 和 `files.json` SHA256 回写 CNB `main` 的 `notice.json`：`download_url_template` 与 `cnb_download_url_template` 指向 CNB Release，`download_urls` 同时写 CNB / GitHub，写 `sha256[version]` 与 `manifest { url, sha256 }`；保留已有 `release_note`，仅在没有时用 Release 正文兜底。
6. 首次建立基线（不写 notice）：`python tools/cnb/publish_incremental.py --cnb-token "$CNB_TOKEN" --seed-only --version 0.0.12`。

热更新清单 `files.json` 结构：

```json
{
  "version": "0.0.13",
  "full": {
    "url": "https://cnb.cool/TrustNTE/TrustStar/-/releases/download/v0.0.13/TrustStar_v0.0.13.zip",
    "sha256": "<完整 zip 的 SHA256>",
    "size": 0
  },
  "files": [
    {
      "path": "变化文件的相对安装路径",
      "size": 0,
      "sha256": "<文件 SHA256>",
      "url": "https://cnb.cool/TrustNTE/TrustStar/-/git/raw/<updates分支commit>/v0.0.13/files/<相对路径>"
    }
  ]
}
```

注意：`updates` 分支只放清单与变化文件，不放完整 zip、安装包或更新器本体；CNB Release 仍只有 zip 与 exe 两个资产。

### 10.6 本地联调更新器

Debug 更新器支持直接参数：

```powershell
.\TrustStar.update.exe --url=http://localhost:8000/TrustStar_v0.1.0.zip --sha256=<64位SHA256> --version=0.1.0
```

Release 更新器必须走签名令牌。线上只允许白名单中的 HTTPS 地址；回环地址允许 HTTP 便于本地调试。

---

## 11. 测试与验收清单

### 11.1 构建与单元测试检查

```powershell
dotnet restore .\TrustStar.sln
dotnet build .\TrustStar.sln -c Debug    # 必须 0 Warning(s)、0 Error(s)
dotnet build .\TrustStar.sln -c Release  # 必须 0 Warning(s)、0 Error(s)
dotnet test .\TrustStar.sln -c Debug     # 新增/修改核心逻辑后必须执行并通过
```

历史记录中曾实测 Debug 构建 0 警告、0 错误、三个项目正常产出；每次交付仍须以本次修改后实际运行的构建结果为准，不得引用历史结果代替本次验证，也不得用历史结果替代游戏内功能回归。

仓库基线当前没有内置测试项目；首次为核心逻辑补测试时须按顶部「单元测试与异常分支验证硬性规范」创建 `tests/TrustStar.Tests` 并纳入 `TrustStar.sln`，使 `dotnet test` 成为真实有效的测试入口。构建与单测通过之外，协议与游戏耦合逻辑仍需实机回归。

### 11.2 基础回归

- [ ] 新目录首次启动可生成配置和日志。
- [ ] 重复启动主实例不会打开第二份；`--auto` 可静默到托盘。
- [ ] 主实例与桌面分身实例使用不同配置。
- [ ] 修改主题、字体、排行列、热键后重启能恢复。
- [ ] 退出时日志能落盘，后台服务能 Dispose。
- [ ] 主程序输出包含 OCR 模型和原生 DLL。

### 11.3 抓包与统计回归

- [ ] 网卡枚举、启动、停止和重新启动无异常。
- [ ] 伤害、治疗、技能明细、排行、玩家详情数据一致。
- [ ] `ResetStats()` 后旧快照不会覆盖新统计。
- [ ] 空闲自动刷新和换场景清空符合配置。
- [ ] 换场景后旧坐标、Boss 状态和队伍状态不会错误沿用。
- [ ] 大帧拆分、TCP 乱序、Zstd 和辅助连接场景经过验证。
- [ ] 模组库存在未打开计算器页面时也能缓存更新。

### 11.4 视觉与自动化回归

- [ ] 分别验证需要的截图引擎，特别是遮挡、最小化和全屏场景。
- [ ] 1080P 与非 1080P 下模板、OCR ROI 和点击落点一致。
- [ ] 非 16:9 视口有明确限制或提示。
- [ ] 截图停止后相关业务停止，不会自动重新拉起引擎。
- [ ] JS 停止、宏停止、调度器停止都能释放按住的键。
- [ ] 模板路径穿越和文件路径穿越被拦截。
- [ ] 缺少模板、模型或语音时有可诊断日志。
- [ ] 点击注入前经安全校验与光标回读；按下后无论异常都执行抬起兜底；抬起失败进入输入故障锁并禁止后续自动点击。
- [ ] 要求效果校验的点击在注入成功后等待新帧确认，超时能复核重试、`NoNewFrame` 不盲点、旧帧/点击前已满足条件不误判成功。

### 11.5 发布与更新回归

- [ ] Release 主程序名称与 `Program.cs`、`setup.iss` 一致。
- [ ] 更新器版本固定为 `0.0.10.0`。
- [ ] 注入哈希与实际更新器文件一致。
- [ ] zip 不包含 `config.json`、Logs 或本机抓包。
- [ ] zip 中主程序位于更新器能够识别的位置。
- [ ] 正常更新、下载失败、哈希错误、主程序未退出、替换失败回滚均经过验证。
- [ ] 更新后用户配置、日志、脚本、宏和头像仍在。
- [ ] `notice.json` 的当前版本存在对应 SHA256。
- [ ] Release 下载页只存在完整更新包 zip 与安装包 exe 两个资产。
- [ ] 若 `notice.json` 配置了 `manifest_*` 字段：清单 SHA256 与 `updates` 分支实际 `files.json` 一致，增量失败能回退完整 zip。

### 11.6 日志专项验收

- [ ] 模板找到 / 没找到、模板名、相似度、阈值和 ROI 均只出现在 DEBUG。
- [ ] 点击目标详情、逻辑坐标、物理坐标、世界坐标和偏移量均只出现在 DEBUG。
- [ ] INFO 中没有点击目标坐标，没有模板匹配过程，也没有逐帧状态刷屏。
- [ ] 每条 INFO 都对应已经实际执行的动作，动作失败时没有虚假的“成功”INFO。
- [ ] 新增 INFO 均有作者现有定义或明确确认；AI 未自行编造输出文案。
- [ ] 至少各构造一条 INFO、WARN、ERROR，确认三者都被收集、保存并可查看。
- [ ] WARN 和 ERROR 保留原级别，没有被降级为 INFO，也没有只写进 DEBUG。
- [ ] 模板缺失、识别超时和执行失败有适当 WARN / ERROR，但每帧未命中不会刷爆告警日志。

### 11.7 异常边界、零警告与单元测试专项验收

- [ ] 新增/修改代码已覆盖空值（含集合元素与反序列化空值）、参数越界（索引/范围/ROI/原生限制）、IO 异常三类边界。
- [ ] `try-catch` 捕获具体异常类型，无空 `catch`、无静默返回默认值吞错、无 `throw ex;` 重置堆栈、无失败后伪造成功 INFO。
- [ ] 取消（`OperationCanceledException`）单独处理且不记 ERROR；流/句柄/租约/按键在 `finally` 或 `using` 中释放。
- [ ] 未滥用 `!` / `default!` 掩盖可空问题；未擅自扩大 `<NoWarn>` 或添加 `#pragma warning disable`。
- [ ] Debug 与 Release 在 .NET 8 下均为 0 警告、0 错误，测试工程本身同样零警告。
- [ ] 每段新增/修改的核心逻辑都有对应单元测试，覆盖正常路径、三类边界和异常分支，断言具体异常类型与关键副作用。
- [ ] IO 单测使用独立临时目录并清理，未触碰真实用户配置、日志或抓包数据。
- [ ] 已实际运行 `dotnet test`，结果（通过/失败/跳过数）如实汇报，未删测试或放宽断言伪造通过。

### 11.8 UI 响应与主动沟通验收

- [ ] UI 线程无 `.Result` / `.Wait()` / `GetAwaiter().GetResult()` / `Thread.Sleep` / 同步大 IO / 同步网络 / `Process.WaitForExit()`。
- [ ] 耗时 CPU 任务已 `Task.Run` 移出 UI 线程并支持取消；异步全链路传 `CancellationToken`；`async void` 仅限事件处理器且有异常兜底。
- [ ] 慢 IO、文件占用、大图 OCR/计算、连续切页、窗口拖动、取消任务和关闭窗口时 UI 不卡死，异常后状态与资源可恢复。
- [ ] 需求不明、规范冲突、契约/安全变更、INFO 文案、警告压制及排查未解的问题，均已主动询问作者并获得明确答复，未靠猜测落地。
- [ ] 向作者提问时附带了问题位置、报错证据、已尝试结论和 2～3 个可选方案，未反复盲改或隐瞒失败。

---

## 12. 常见问题排查

| 现象 | 优先检查 |
|---|---|
| 报错找不到 Visual Studio C++ build tools | 安装“使用 C++ 的桌面开发”工作负载和 MSVC x64 工具；`build.ps1` 是主程序构建前置 |
| `vcvars64.bat` 不存在 | 检查 VS / Build Tools 安装和 C++ 组件，不要只装 .NET SDK |
| `TrustStar.ModuleOptimizer.Native.dll` 缺失 | 查看原生构建日志，检查 `native/.../bin/x64/Release/` 和 csproj 复制项 |
| 原生 DLL 存在但加载失败 | 检查 x64、VC++ 可再发行组件、AVX2 支持、P/Invoke 名称和依赖 |
| 枚举不到网卡 | 安装 Npcap 并启用 WinPcap API 兼容模式，以管理员运行 |
| 抓包启动但没有战斗数据 | 换到实际游戏流量经过的网卡，检查 PKT 日志、协议版本和场景服识别 |
| 排行刷新后数据被旧值覆盖 | 检查 `CombatEpoch` 和快照到达顺序，不要绕开现有快照机制 |
| 截图黑屏或为空 | 换引擎，检查游戏是否最小化、窗口句柄是否变化以及 PrintWindow 兜底日志 |
| DXGI 档截到其他窗口 | 当前该档是屏幕直读，需要游戏区域无遮挡；需要后台截图时换其他引擎 |
| 模板在不同分辨率下偏移 | 确认使用 1920×1080 标准帧和坐标转换，检查宽高比与 ROI |
| OCR 没结果 | 检查 `rec.onnx`、`rec.yml` 是否复制；确认输入是清晰的单行 ROI，而非整屏多行检测 |
| JS 中 `require` 或 npm 不可用 | 当前是 ClearScript V8 受限宿主，不是 Node.js；按 `JsApiReference.md` 编写 |
| JS / 宏停止后仍按键 | 不应绕过现有输入路由；检查是否新增了未纳入停止清理的输入代码 |
| 自动化互相抢键鼠 | 检查 `TaskLaneCoordinator`、运行注册表和实时触发互斥，不要并行启动多个输入任务 |
| 配置重启后丢失 | 检查程序目录写权限、是否实际调用 `Save()`、主实例与分身是否看了不同配置文件 |
| 更新器拒绝启动 | 检查更新器文件哈希是否与主程序注入值一致；本地构建和 CI 构建行为不同 |
| CI 报必须传 `UpdaterSha256` | 按 `publish.yml` 先发布更新器再注入主程序，不要删除 fail-closed 守卫 |
| 更新下载 404 | 检查 tag、Release 资产名、`download_url_template` 和版本替换结果 |
| 更新后用户数据丢失 | 检查更新包结构和跳过目录；恢复前先查看 `%ProgramData%/TrustStar/.../UpdateBackup/` |
| 透明遮罩变成不透明背景 | 检查主题是否在任何窗口创建前应用，以及哪个窗口先被 WPF 识别为 MainWindow |
| 桌面分身无法启动 | 先运行“诊断与修复”，检查管理员权限、RDP 服务、系统文件和会话环境 |

---

## 13. Fork 或改名时必须同步的位置

不要只改解决方案文件名。至少检查以下耦合点：

### 13.1 程序身份

- `src/TrustStar/TrustStar.csproj`：`AssemblyName`、`Product`、`AssemblyTitle`。
- `src/TrustStar/Views/MainWindow.xaml`：窗口标题。
- `src/TrustStar.Update/Program.cs`：`AppDisplayName`、`MainExeName`、进程名。
- `setup.iss`：应用名、exe 名、图标、AppId、安装目录。
- 主程序和更新器的 manifest、图标、托盘文字。
- `App.xaml.cs` 和 `ChildSessionCli` 中的互斥锁、管道和实例标识。

主程序 exe 名若改变而不同步更新器，更新后将无法正确等待或重启主程序。

### 13.2 更新源与安全配置

- `UpdateService.cs` 中的远端 `notice.json` 地址与主源顺序（CNB raw 优先、GitHub raw 兜底）。
- `notice.json` 中的 Release 下载模板（`download_url_template` / `cnb_download_url_template` / `download_urls`）和 `manifest { url, sha256 }`（CNB `updates` 分支固定 commit 的根目录 `files.json`）。
- `.github/workflows/publish.yml` 与 `mirrorchyan_release*.yml` 中的仓库、版本、资产逻辑与 `MirrorChyanUploadToken` Secret。
- `.cnb.yml` 与 `tools/cnb/publish_incremental.py` 中的仓库名、资产名、跳过规则、CNB Release 与 `updates` 分支逻辑。
- `updates` 旁路分支（独立 orphan 分支，根目录 `files.json` + `vX.Y.Z/files/...` 变化文件）。
- `UpdateToken.cs` 中的共享签名密钥与下载域名白名单（`cnb.cool`、`raw.githubusercontent.com` 等）。
- Mirror 酱资源 ID（`TrustStar`）、字体下载地址、社区或网盘链接、QQ 群链接（<https://qm.qq.com/q/hCqYILN8fS>）。
- 新项目的 Release 权限、`main` 分支写回权限与 `actions: write` 触发权限。

**Fork 后必须切断原项目更新源。**否则原项目发布新版本时，可能把你的修改版替换成上游程序。

主程序与更新器共用对称签名密钥，更换后必须一起重新构建发布。不要把新密钥、CDK、Windows 凭据或用户令牌写入公开文档和日志。

### 13.3 数据与品牌

- 替换 LOGO、标题图、关于页和社区链接。
- 检查 `Assets/Data` 是否含原项目专用数据。
- 检查根目录 `Assets/` 是否包含不应公开的设计稿或研究材料。
- 保留代码许可证要求的版权与许可文本，并单独处理游戏素材授权。
- 不提交 `UDP/`、`config*.json`、Logs、用户脚本中的隐私信息或本机路径凭据。

---

## 14. 已知限制与开发注意事项

1. **游戏版本耦合**：服务 UUID、方法 ID、属性 ID、Buff ID、技能 ID、模板和 ROI 都可能失效，更新游戏后必须回归。
2. **隐私风险**：抓包样本、玩家 UID、角色名和日志都可能含隐私，公开仓库和 issue 中不要直接上传原文。
3. **管理员权限**：这是抓包和桌面分身的现实需求，也意味着代码缺陷的影响范围更大，外部输入和更新包必须严格校验。
4. **UI 线程严禁阻塞**：抓包、截图、脚本和原生计算多位于后台线程；WPF 对象更新要回 UI 线程。严格遵守顶部「UI 线程与窗口拖动硬性规范」：UI 线程禁止 `.Result`/`.Wait()`/`Thread.Sleep`/同步耗时 IO 与计算；窗口拖动禁止 `DragMove()` 等同步模态拖动，拖动期间暂停高频刷新/定时器，松手恢复并只补一次最新数据。
5. **帧与句柄生命周期**：截图帧、Mat、原生指针、窗口句柄和设备会话都不能无限缓存或跨生命周期使用。
6. **状态清理**：换场景、停止抓包、停止截图、退出程序和分身注销是不同边界，分别检查需要清理的状态。
7. **原生可移植性**：当前 DLL 为 Windows x64、MSVC、AVX2；改 C ABI 时必须同步 C#。
8. **OCR 能力边界**：当前是单行识别，不是通用检测识别一体化 OCR。
9. **当前 GPU 默认未启用**：保留源码不等于默认可用，不应在发布说明中夸大。
10. **异次元活动与点击校验仍有未完事项**：`Assets/Docs/yiciyuan-guide.md` 记录当前点击效果校验仅接入「导航」一个点击点，其余导航点击点（前往嘉年华 / 切换到异次元 / 立即前往）和 P2（实时触发、自救、JS 脚本）待扩展；扩展前先读该文档与 6.9。
11. **内置文档可能含上游历史描述**：特别是输入驱动、其他游戏能力或 TrustNTE 命名；当前 TrustStar 行为以代码和实际界面为准。
12. **自动化测试安全网需持续补齐**：仓库基线无内置测试项目，但核心逻辑新增/修改必须按顶部单测规范补测异常分支；修改协议、更新器、桌面分身和输入系统后，除单元测试外还必须扩大实机/集成回归范围。

---

## 15. 推荐阅读顺序与交付检查表

### 15.1 新接手开发者

按以下顺序阅读，能最快建立完整上下文：

1. `README.md`：产品能力和发布方式。
2. 本文：先读完目录前列出的全部顶部硬性规范（日志、功能入口、UI 非阻塞、代码健壮性与零警告、单元测试异常分支、主动问作者），再读结构、约束和复用路径。
3. `src/TrustStar/TrustStar.csproj`：真实依赖、资源复制和构建目标。
4. `App.xaml.cs`：启动、常驻服务、命令行和退出。
5. `ServiceCollectionExtensions.cs`：当前实际模块总表。
6. `Views/MainWindow.xaml`：页面与导航入口。
7. `Models/AppConfig.cs`、`ConfigService.cs`：全局配置和数据位置。
8. 根据任务进入 `Capture`、`Protocol`、`Automation`、`ModuleOptimizer` 或 `ChildSession`。
9. 修改具体业务前阅读 `Assets/Docs/` 中对应指南。
10. 发布前完整阅读 `.github/workflows/publish.yml`、`setup.iss` 和更新器 `Program.cs`。

### 15.2 按需求选择最短复用路径

| 需求 | 建议复用 |
|---|---|
| 做一个 Windows 窗口截图工具 | `ICaptureEngineService` + `Services/Capture`，去掉游戏协议和业务服务 |
| 做一个单行 OCR 工具 | `IOcrService` + `Services/Ocr` + OCR 模型 + OpenCvSharp / ONNX 依赖 |
| 做另一款游戏的数据统计 | 复用抓包与 MVVM 分层思路，重写 `GameProto`、协议字段和数据目录 |
| 做窗口内可拖动信息层 | `IOverlayRegionHost`、遮罩窗口、窗口几何与配置持久化 |
| 做受限 JS 自动化宿主 | `ScriptEngineService`、JS API、输入路由、模板安全、停止与任务互斥 |
| 做组合优化工具 | `native/ModuleOptimizer` + `NativeModuleOptimizer`，重新定义业务模型和评分规则 |
| 做带安全更新的 WPF 程序 | `TrustStar.Shared` + `TrustStar.Update` + 两阶段 CI，但先替换所有身份、更新源和密钥 |
| 继续开发完整 TrustStar | 保留整个解决方案，按模块修改，不要先拆项目 |

### 15.3 修改完成后的交付检查

- [ ] 修改涉及的服务已注册，生命周期选择有理由。
- [ ] 后台事件没有直接操作 UI。
- [ ] **严禁 UI 阻塞**：UI 线程无同步等待 Task、`Thread.Sleep`、耗时 IO/网络/计算；窗口拖动未使用 `DragMove()` 等同步模态拖动，拖动期间已暂停高频刷新和定时器，松手能恢复并补刷最新数据。
- [ ] **三类边界与异常处理**：已覆盖空值、参数越界、IO 异常；`try-catch` 明确捕获且未吞错，取消路径独立处理，资源/租约/按键在 `finally` 或 `using` 中可靠释放。
- [ ] **.NET 8 零警告**：Debug 与 Release 构建均 0 警告、0 错误，未擅自扩大 `<NoWarn>` 或使用 `#pragma`/`!` 掩盖问题。
- [ ] **单元测试**：核心逻辑已补单元测试覆盖正常路径与异常分支并实际运行通过；测试隔离真实用户数据，结果如实汇报。
- [ ] **主动沟通**：遇到的问题、规则冲突、模糊意图及 INFO 文案需求均已主动问作者确认，未猜测补全或反复盲改。
- [ ] 截图、抓包、脚本和原生资源均能停止并释放。
- [ ] 配置兼容旧文件，非法值有兜底。
- [ ] 新数据文件已加入正确的复制规则。
- [ ] 没有把运行时输出、本机配置、抓包或密钥加入 Git。
- [ ] 实机验证覆盖游戏版本、分辨率和场景切换。
- [ ] 若改变 exe 名、更新地址或更新器，相关耦合点已全部同步。
- [ ] README、本文和 `Assets/Docs/` 中受影响的说明已同步更新。
- [ ] 日志符合“日志功能硬性规范”：模板与坐标只在 DEBUG，INFO 只写已实际执行的动作，没有 AI 自行新增的 INFO，WARN / ERROR 保留级别且能被收集。

---

## 附：事实优先级

当文档、注释和代码出现差异时，按以下顺序确认：

1. 当前可编译源码与项目文件。
2. 当前 GitHub Actions 工作流。
3. 对应模块的内置使用文档。
4. 根目录 README。
5. 历史注释、设计稿和上游项目说明。

本文用于降低接手成本，不替代对当前代码的审查。每次大规模功能变更后，应同步更新相关章节，尤其是目录、运行命令、数据路径、更新机制和已知限制。
