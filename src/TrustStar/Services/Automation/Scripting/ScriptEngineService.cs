using Microsoft.ClearScript;
using Microsoft.ClearScript.V8;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Automation.Scripting
{
    /// <summary>脚本结束方式：用返回值传递状态，不向调用方抛异常。</summary>
    public enum ScriptFinish { Completed, Stopped, TimedOut, Error }

    /// <summary>脚本执行结果：状态 + 输出/错误。</summary>
    public sealed class ScriptExecResult
    {
        public ScriptFinish Finish { get; init; }
        public string Output { get; init; } = "";
        public string? Error { get; init; }
    }

    /// <summary>
    /// V8 脚本引擎：每次执行新建引擎并注入 log / file / vision / automation / sleep / env。
    /// 停止采用协作式冻结：检测到停止标志后脚本挂起在 await 上，不强制中断，避免引擎抛异常。
    /// </summary>
    public class ScriptEngineService : IDisposable
    {
        private V8ScriptEngine? _engine;
        private readonly ILogService _logService;
        private readonly JsGameApi _jsApi;
        private readonly JsVisionApi _vision;
        private readonly string _scriptDir;

        private readonly SemaphoreSlim _executeLock = new(1, 1);
        private readonly object _engineLock = new();

        private readonly object _tokenGate = new();
        private CancellationToken _currentToken = CancellationToken.None;
        private CancellationTokenSource? _runCts;

        private volatile bool _stopRequested;
        private volatile bool _lastRunStopped;

        private static readonly Task FrozenForever = new TaskCompletionSource<object?>().Task;

        public ScriptEngineService(ILogService logService, IInputRouter router, AutomationService automation,
            IRenderContextManager render, IOcrService ocr)
        {
            _logService = logService;
            _jsApi = new JsGameApi(router, automation, logService);
            _jsApi.DriveProvider = () => router.CurrentDrive;
            _vision = new JsVisionApi(automation, render, ocr);
            _scriptDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UserData", "Scripts");
            Directory.CreateDirectory(_scriptDir);
        }

        /// <summary>上一次执行是否被用户停止（读取后清零）。</summary>
        public bool ConsumeStoppedFlag()
        {
            bool v = _lastRunStopped;
            _lastRunStopped = false;
            return v;
        }

        private CancellationToken ReadToken() { lock (_tokenGate) return _currentToken; }
        private void WriteToken(CancellationToken t) { lock (_tokenGate) _currentToken = t; }

        public event Action<string, string>? OnJsLog;

        private void RaiseJsLog(string level, string msg)
        { try { OnJsLog?.Invoke(level, msg); } catch { } }

        private void InitializeEngine()
        {
            _engine = new V8ScriptEngine(V8ScriptEngineFlags.EnableTaskPromiseConversion);

            _engine.AddHostObject("log", new
            {
                info = new Action<string>(msg => { _logService.LogInfo($"[JS] {msg}"); RaiseJsLog("info", msg); }),
                error = new Action<string>(msg => { _logService.LogError($"[JS] {msg}"); RaiseJsLog("error", msg); }),
                debug = new Action<string>(msg => { _logService.LogDebug($"[JS] {msg}"); RaiseJsLog("debug", msg); })
            });

            _engine.AddHostObject("file", new LimitedFile(_scriptDir));
            _engine.AddHostObject("vision", _vision);

            // sleep 返回 Task（引擎已开启 Task→Promise 转换），JS 中 await sleep() 为真等待；
            // 检测到停止后返回永不完成的 Task，让脚本冻结在 await 上，不空转、不抛异常。
            _engine.AddHostObject("sleep", new Func<int, Task>(async ms =>
            {
                if (ms < 0) ms = 0;
                var token = ReadToken();
                if (token.IsCancellationRequested || _stopRequested)
                {
                    await FrozenForever;
                    return;
                }
                await Task.Delay(ms);
                if (token.IsCancellationRequested || _stopRequested)
                    await FrozenForever;
            }));

            _engine.AddHostObject("automation", _jsApi);
        }

        private static string Wrap(string code) => "(async () => {\r\n" + code + "\r\n})()";

        public bool TryCompile(string code, out string error)
        {
            try
            {
                using var e = new V8ScriptEngine();
                e.Compile(Wrap(code));
                error = "";
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        /// <summary>给脚本一个短宽限期在检查点收尾；纯 JS 死循环无法协作退出时放弃等待。</summary>
        private async Task SettleTaskAsync(Task task)
        {
            if (task.IsCompleted) { ObserveTask(task); return; }

            var grace = await Task.WhenAny(task, Task.Delay(300));
            if (grace == task) { ObserveTask(task); return; }

            _logService.LogWarning("[JS] 脚本未在检查点收尾，放弃等待（纯 JS 死循环将在后台继续运行）");
        }

        private static void ObserveTask(Task task)
        {
            _ = task.Exception;
        }

        public async Task<ScriptExecResult> ExecuteScriptAsync(string scriptContent, int timeoutMs, CancellationToken externalToken = default,
            int iteration = 0, string? groupName = null)
        {
            await _executeLock.WaitAsync(externalToken);
            Task<object?>? executeTask = null;
            Task? scriptTask = null;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            if (timeoutMs > 0) cts.CancelAfter(timeoutMs);

            _stopRequested = false;
            _lastRunStopped = false;
            _runCts = cts;
            WriteToken(cts.Token);
            _vision.ClearCache();
            _vision.StopRequested = () => _stopRequested || ReadToken().IsCancellationRequested;
            _jsApi.StopRequested = () => _stopRequested || ReadToken().IsCancellationRequested;

            var finish = ScriptFinish.Completed;
            string output = "";
            string? error = null;

            try
            {
                lock (_engineLock)
                {
                    InitializeEngine();
                    _engine?.AddHostObject("env", new { iteration, groupName });
                }

                var wrapped = Wrap(scriptContent);
                executeTask = Task.Run(() => (object?)_engine!.Evaluate(wrapped), cts.Token);

                var completedTask = await Task.WhenAny(executeTask, Task.Delay(Timeout.Infinite, cts.Token));

                if (completedTask != executeTask)
                {
                    scriptTask = executeTask;
                    await SettleTaskAsync(executeTask);
                    finish = (_stopRequested || externalToken.IsCancellationRequested)
                        ? ScriptFinish.Stopped : ScriptFinish.TimedOut;
                }
                else
                {
                    object? result = await executeTask;

                    if (result is Task jsTask)
                    {
                        scriptTask = jsTask;
                        var asyncCompletedTask = await Task.WhenAny(jsTask, Task.Delay(Timeout.Infinite, cts.Token));
                        if (asyncCompletedTask != jsTask)
                        {
                            await SettleTaskAsync(jsTask);
                            finish = (_stopRequested || externalToken.IsCancellationRequested)
                                ? ScriptFinish.Stopped : ScriptFinish.TimedOut;
                        }
                        else
                            result = jsTask.GetType().GetProperty("Result")?.GetValue(jsTask);
                    }
                    else scriptTask = executeTask;

                    if (finish == ScriptFinish.Completed)
                    {
                        if (_stopRequested)
                            finish = ScriptFinish.Stopped;
                        else
                            output = HandleJsResult(result);
                    }
                }
            }
            catch (ScriptInterruptedException) { finish = ScriptFinish.Stopped; }
            catch (OperationCanceledException)
            {
                finish = (_stopRequested || externalToken.IsCancellationRequested)
                    ? ScriptFinish.Stopped : ScriptFinish.TimedOut;
            }
            catch (ScriptEngineException ex) when (ex.InnerException is OperationCanceledException
                                                    || ex.InnerException is ScriptInterruptedException
                                                    || cts.IsCancellationRequested
                                                    || _stopRequested)
            {
                finish = (_stopRequested || externalToken.IsCancellationRequested)
                    ? ScriptFinish.Stopped : ScriptFinish.TimedOut;
            }
            catch (ScriptEngineException ex)
            {
                error = ex.Message;
                finish = ScriptFinish.Error;
                _logService.LogError($"[JS] 脚本运行时异常: {ex.Message}");
            }
            catch (Exception ex)
            {
                error = ex.Message;
                finish = ScriptFinish.Error;
                _logService.LogError($"[JS] 脚本运行时异常: {ex.Message}");
            }
            finally
            {
                WriteToken(CancellationToken.None);
                _jsApi.ReleaseHeldKeys();

                if (scriptTask != null && !scriptTask.IsCompleted)
                    _logService.LogWarning("[JS] 脚本仍在 await 上冻结（已停止输入动作），放弃等待");

                _runCts = null;

                V8ScriptEngine? engine;
                lock (_engineLock) { engine = _engine; _engine = null; }
                if (engine != null)
                {
                    if (scriptTask == null || scriptTask.IsCompleted)
                    {
                        try { engine.Dispose(); }
                        catch (Exception ex) { _logService.LogWarning($"[JS] V8 引擎释放失败：{ex.Message}"); }
                    }
                    else
                    {
                        // 脚本仍在 await 上冻结时不主动 Dispose 引擎，等任务结束后再释放，避免 native 层崩溃
                        _logService.LogWarning("[JS] 脚本已冻结，V8 引擎延后释放");
                        var task = scriptTask;
                        _ = task.ContinueWith(t =>
                        {
                            _ = t.Exception;
                            try { engine.Dispose(); } catch { }
                        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                    }
                }

                if (_stopRequested) _lastRunStopped = true;
                _stopRequested = false;
                _executeLock.Release();
            }

            return new ScriptExecResult { Finish = finish, Output = output, Error = error };
        }

        /// <summary>协作式停止：只置标志并取消内部等待，脚本在检查点自行冻结收尾。</summary>
        public void StopScript()
        {
            _stopRequested = true;
            try { _runCts?.Cancel(); } catch { }
        }

        private string HandleJsResult(object? jsResult)
        {
            if (jsResult == null) return string.Empty;
            if (jsResult is string || jsResult is int || jsResult is bool || jsResult is double)
                return jsResult.ToString()!;
            try
            {
                var json = _engine?.Script.JSON.stringify(jsResult);
                return json?.ToString() ?? "{}";
            }
            catch { return jsResult.ToString() ?? string.Empty; }
        }

        public void Dispose()
        {
            lock (_engineLock) { _engine?.Dispose(); _engine = null; }
            _executeLock.Dispose();
        }
    }
}