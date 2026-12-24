using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using StarTrustDPS.Shared.Updating;

namespace StarTrustDPS.Update
{
    /// <summary>
    /// StarTrustDPS 更新器：
    /// ① 由主程序带签名令牌（--manifest=...）启动 → 更新主程序（更新器更新主程序）；
    /// ② 独立启动 → 拉取 notice.json，可分别更新主程序 / 自更新更新器（更新器更新更新器）。
    /// ③ 主程序也可以直接下载并替换本更新器（主程序更新更新器）。
    /// </summary>
    public static class Program
    {
        private const string AppDisplayName = "TrustStar-Trust与你同在！";
        private const string DefaultFeedUrl = "https://raw.githubusercontent.com/StarTrustDPS/StarTrustDPS/main/notice.json";
        private const string MainExeName = AppDisplayName + ".exe";
        private const string UpdaterExeName = "StarTrustDPS.update.exe";

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
        private static Mutex? _mutex;

        public static async Task Start(string[] args)
        {
            _mutex = new Mutex(true, @"Global\StarTrustDPS_Update_Lock", out bool created);
            if (!created)
            {
                MessageBox.Show($"{AppDisplayName} 更新器已在运行中。", $"{AppDisplayName} 更新器", MessageBoxButton.OK, MessageBoxImage.Information);
                Application.Current.Shutdown();
                return;
            }

            var options = ParseArgs(args);
            options.TryGetValue("--updated-from-old", out _);

            var vm = new UpdaterViewModel();
            var window = new UpdateWindow { DataContext = vm };
            Application.Current.MainWindow = window;
            window.Show();

            try
            {
                await RunAsync(options, vm);
            }
            catch (Exception ex)
            {
                Log($"更新器异常：{ex}");
                Ui(() =>
                {
                    vm.StatusText = "更新失败：" + ex.Message;
                    vm.ProgressText = ex.GetType().Name;
                });
            }
        }

        public static void ReleaseMutex()
        {
            try { _mutex?.ReleaseMutex(); } catch { }
            _mutex?.Dispose();
            _mutex = null;
        }

        private static Dictionary<string, string?> ParseArgs(string[] args)
        {
            var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (string a in args)
            {
                int eq = a.IndexOf('=');
                if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    if (eq > 0) dict[a.Substring(0, eq)] = a.Substring(eq + 1);
                    else dict[a] = null;
                }
            }
            return dict;
        }

        private static string BaseDir => AppDomain.CurrentDomain.BaseDirectory;
        private static string MainExePath => Path.Combine(BaseDir, MainExeName);
        private static string SelfExePath => Environment.ProcessPath ?? Path.Combine(BaseDir, UpdaterExeName);

        private static string SelfVersion
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
            }
        }

        private static string GetFileVersion(string path, string fallback = "0.0.0")
        {
            try
            {
                if (!File.Exists(path)) return fallback;
                var ver = FileVersionInfo.GetVersionInfo(path).FileVersion;
                if (string.IsNullOrWhiteSpace(ver)) return fallback;
                ver = ver.Trim().TrimStart('v', 'V');
                int dash = ver.IndexOfAny(new[] { '-', '+' });
                if (dash > 0) ver = ver.Substring(0, dash);
                var parts = ver.Split('.');
                return parts.Length >= 3 ? string.Join('.', parts.Take(3)) : ver;
            }
            catch { return fallback; }
        }

        private static bool IsNewer(string? latest, string? current)
        {
            if (string.IsNullOrWhiteSpace(latest)) return false;
            if (string.IsNullOrWhiteSpace(current)) return true;
            return Version.TryParse(latest, out var lv) && Version.TryParse(current, out var cv) && lv > cv;
        }

        private static void Ui(Action action)
        {
            var d = Application.Current?.Dispatcher;
            if (d == null) return;
            if (d.CheckAccess()) action();
            else d.Invoke(action);
        }

        private static async Task RunAsync(Dictionary<string, string?> options, UpdaterViewModel vm)
        {
            string mainVersion = GetFileVersion(MainExePath);
            vm.DetailText = $"当前主程序：v{mainVersion}\n当前更新器：v{SelfVersion}";

            // 模式 A：主程序通过签名令牌唤起 → 更新主程序（更新器更新主程序）
            if (options.TryGetValue("--manifest", out string? token) && !string.IsNullOrWhiteSpace(token))
            {
                if (!UpdateToken.TryParse(token, out var payload, out string error))
                {
                    Ui(() => vm.StatusText = "更新清单校验失败：" + error);
                    Log("manifest 校验失败：" + error);
                    return;
                }

                int pid = options.TryGetValue("--pid", out string? pidText) && int.TryParse(pidText, out int p) ? p : 0;
                if (pid > 0)
                {
                    Ui(() => vm.StatusText = "等待主程序退出...");
                    await WaitForProcessExitAsync(pid, 15000);
                }

                Ui(() =>
                {
                    vm.DetailText = $"主程序：v{mainVersion} → v{payload.V}\n更新器：v{SelfVersion}";
                    vm.StatusText = "准备更新主程序...";
                });

                vm.UpdateMainAction = async () => await ApplyMainUpdateAsync(payload.V, payload.U, payload.S, vm);
                vm.StartMainAction = StartMainAndExit;
                await ApplyMainUpdateAsync(payload.V, payload.U, payload.S, vm);
                return;
            }

            // 模式 B：独立启动 → 拉取 notice.json，支持更新主程序 / 更新更新器
            string feedUrl = options.TryGetValue("--feed", out string? customFeed) && !string.IsNullOrWhiteSpace(customFeed)
                ? customFeed!
                : DefaultFeedUrl;

            Ui(() =>
            {
                vm.StatusText = "正在检查更新...";
                vm.ProgressText = feedUrl;
            });

            NoticeManifest? notice = null;
            try
            {
                string json = await Http.GetStringAsync(feedUrl);
                notice = NoticeManifest.Parse(json);
            }
            catch (Exception ex)
            {
                Ui(() => vm.StatusText = "检查更新失败：" + ex.Message);
                Log($"拉取 notice 失败：{ex.Message}");
                return;
            }

            if (notice == null || string.IsNullOrWhiteSpace(notice.Version))
            {
                Ui(() => vm.StatusText = "更新清单格式错误");
                return;
            }

            string mainUrl = notice.MainDownloadUrl ?? string.Empty;
            string mainSha = notice.MainSha256 ?? string.Empty;
            bool mainValid = UpdateToken.IsAllowedUrl(mainUrl) && UpdateToken.IsValidSha256(mainSha);
            bool hasMain = mainValid && IsNewer(notice.Version, mainVersion);

            string? upVer = notice.Updater?.Version;
            string? upUrl = notice.Updater?.DownloadUrl;
            string? upSha = notice.Updater?.Sha256;
            bool upValid = !string.IsNullOrWhiteSpace(upVer) && UpdateToken.IsAllowedUrl(upUrl) && UpdateToken.IsValidSha256(upSha);
            bool hasUpdater = upValid && IsNewer(upVer, SelfVersion);

            Ui(() =>
            {
                vm.DetailText = $"主程序：v{mainVersion} → 最新 v{notice.Version}{(hasMain ? "（可更新）" : "（已是最新）")}\n" +
                                $"更新器：v{SelfVersion} → 最新 {(string.IsNullOrWhiteSpace(upVer) ? "-" : "v" + upVer)}{(hasUpdater ? "（可更新）" : "（已是最新）")}";
                vm.StatusText = hasMain || hasUpdater ? "发现可用更新" : "当前已是最新版本";
                vm.ShowUpdateMain = hasMain;
                vm.ShowUpdateUpdater = hasUpdater;
                vm.ProgressPercent = 0;
                vm.RefreshCommands();
            });

            if (!hasMain && !hasUpdater) return;

            if (hasMain)
            {
                vm.UpdateMainAction = async () =>
                {
                    await ApplyMainUpdateAsync(notice.Version, mainUrl, mainSha, vm);
                };
            }

            if (hasUpdater)
            {
                vm.UpdateUpdaterAction = async () =>
                {
                    await SelfUpdateAsync(upVer!, upUrl!, upSha!, vm);
                };
            }

            vm.StartMainAction = StartMainAndExit;
        }

        // ══════════ 更新主程序（更新器更新主程序 / 主程序也可触发） ══════════

        private static async Task ApplyMainUpdateAsync(string version, string url, string sha256, UpdaterViewModel vm)
        {
            Ui(() =>
            {
                vm.IsBusy = true;
                vm.StatusText = $"正在下载主程序 v{version}...";
                vm.ProgressPercent = 0;
            });

            string tempDir = Path.Combine(Path.GetTempPath(), "StarTrustDPS_Update_" + Guid.NewGuid().ToString("N"));
            string zipPath = Path.Combine(tempDir, "package.zip");
            string extractDir = Path.Combine(tempDir, "extract");
            Directory.CreateDirectory(tempDir);

            try
            {
                if (!UpdateToken.IsAllowedUrl(url)) throw new InvalidOperationException("下载地址不在白名单内。");
                if (!UpdateToken.IsValidSha256(sha256)) throw new InvalidOperationException("缺少有效的 SHA256。");

                await DownloadFileAsync(url, zipPath, p =>
                {
                    vm.ProgressPercent = p.Percent;
                    vm.ProgressText = p.Message;
                    vm.StatusText = $"正在下载主程序 v{version}...{p.Message}";
                });

                string actualSha = await ComputeSha256Async(zipPath);
                if (!string.Equals(actualSha, sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("安装包 SHA256 校验失败，已中止更新。");

                Ui(() => { vm.StatusText = "正在解压安装包..."; vm.ProgressPercent = 100; });
                ZipFile.ExtractToDirectory(zipPath, extractDir);

                string sourceRoot = extractDir;
                string[] topDirs = Directory.GetDirectories(extractDir);
                if (topDirs.Length == 1 && !File.Exists(Path.Combine(extractDir, MainExeName))
                    && File.Exists(Path.Combine(topDirs[0], MainExeName)))
                    sourceRoot = topDirs[0];

                if (!File.Exists(Path.Combine(sourceRoot, MainExeName)))
                    throw new InvalidOperationException($"安装包内未找到 {MainExeName}。");

                Ui(() => vm.StatusText = "正在替换主程序文件...");
                ReplaceMainFiles(sourceRoot, tempDir);

                Ui(() =>
                {
                    vm.StatusText = $"主程序已更新到 v{version}";
                    vm.ProgressText = "点击「启动主程序」即可运行新版本";
                    vm.ShowStartMain = true;
                    vm.ShowUpdateMain = false;
                    vm.ShowUpdateUpdater = false;
                    vm.RefreshCommands();
                });
                Log($"主程序已更新到 v{version}");
            }
            catch (Exception ex)
            {
                Log($"更新主程序失败：{ex}");
                Ui(() =>
                {
                    vm.StatusText = "更新失败：" + ex.Message;
                    vm.ProgressText = "已保留原版本文件（失败时自动回滚）";
                });
            }
            finally
            {
                Ui(() => vm.IsBusy = false);
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void ReplaceMainFiles(string sourceRoot, string tempDir)
        {
            string backupDir = Path.Combine(tempDir, "backup");
            var copied = new List<string>();

            try
            {
                foreach (string src in Directory.GetFiles(sourceRoot, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(sourceRoot, src);
                    string fileName = Path.GetFileName(rel);

                    // 更新器自身不走主程序包，主程序更新更新器走 update 通道
                    if (string.Equals(fileName, UpdaterExeName, StringComparison.OrdinalIgnoreCase)) continue;
                    // 保留用户配置与日志
                    if (string.Equals(rel, "config.json", StringComparison.OrdinalIgnoreCase)) continue;
                    if (rel.StartsWith("Logs" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;

                    string dest = Path.Combine(BaseDir, rel);
                    string? destDir = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

                    if (File.Exists(dest))
                    {
                        string bak = Path.Combine(backupDir, rel);
                        string? bakDir = Path.GetDirectoryName(bak);
                        if (!string.IsNullOrEmpty(bakDir)) Directory.CreateDirectory(bakDir);
                        File.Copy(dest, bak, true);
                    }
                    File.Copy(src, dest, true);
                    copied.Add(dest);
                }
            }
            catch
            {
                // 回滚已复制的文件
                foreach (string dest in copied)
                {
                    string rel = Path.GetRelativePath(BaseDir, dest);
                    string bak = Path.Combine(backupDir, rel);
                    try
                    {
                        if (File.Exists(bak)) File.Copy(bak, dest, true);
                        else if (File.Exists(dest)) File.Delete(dest);
                    }
                    catch { }
                }
                throw;
            }
        }

        // ══════════ 更新器自更新（更新器更新更新器） ══════════

        private static async Task SelfUpdateAsync(string version, string url, string sha256, UpdaterViewModel vm)
        {
            Ui(() =>
            {
                vm.IsBusy = true;
                vm.StatusText = $"正在下载更新器 v{version}...";
                vm.ProgressPercent = 0;
            });

            string tempFile = Path.Combine(Path.GetTempPath(), "StarTrustDPS.update.new.exe");
            try
            {
                if (!UpdateToken.IsAllowedUrl(url)) throw new InvalidOperationException("下载地址不在白名单内。");
                if (!UpdateToken.IsValidSha256(sha256)) throw new InvalidOperationException("缺少有效的 SHA256。");

                await DownloadFileAsync(url, tempFile, p =>
                {
                    vm.ProgressPercent = p.Percent;
                    vm.ProgressText = p.Message;
                });

                string actualSha = await ComputeSha256Async(tempFile);
                if (!string.Equals(actualSha, sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("更新器 SHA256 校验失败，已中止更新。");

                string selfExe = SelfExePath;
                string oldExe = selfExe + ".old";
                try { if (File.Exists(oldExe)) File.Delete(oldExe); } catch { }

                File.Move(selfExe, oldExe);
                try
                {
                    File.Copy(tempFile, selfExe, true);
                }
                catch
                {
                    if (!File.Exists(selfExe) && File.Exists(oldExe)) File.Move(oldExe, selfExe);
                    throw;
                }

                Log($"更新器已更新到 v{version}");
                Ui(() =>
                {
                    vm.StatusText = $"更新器已更新到 v{version}，正在重启更新器...";
                    vm.ProgressPercent = 100;
                });
                await Task.Delay(500);

                Process.Start(new ProcessStartInfo
                {
                    FileName = selfExe,
                    Arguments = "--updated-from-old",
                    UseShellExecute = true,
                    WorkingDirectory = BaseDir
                });
                Ui(() => Application.Current.Shutdown());
            }
            catch (Exception ex)
            {
                Log($"更新器自更新失败：{ex}");
                Ui(() => vm.StatusText = "更新器自更新失败：" + ex.Message);
            }
            finally
            {
                Ui(() => vm.IsBusy = false);
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            }
        }

        // ══════════ 公共工具 ══════════

        private static async Task DownloadFileAsync(string url, string destPath, Action<DownloadProgressInfo> onProgress)
        {
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"下载失败：HTTP {(int)resp.StatusCode}");

            long total = resp.Content.Headers.ContentLength ?? -1;
            await using var input = await resp.Content.ReadAsStreamAsync();
            await using var output = File.Create(destPath);
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await input.ReadAsync(buffer)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n));
                read += n;
                if (total > 0)
                    onProgress(new DownloadProgressInfo(read * 100.0 / total, $"{read / 1024.0 / 1024.0:0.0} / {total / 1024.0 / 1024.0:0.0} MB"));
                else
                    onProgress(new DownloadProgressInfo(0, $"{read / 1024.0 / 1024.0:0.0} MB"));
            }
        }

        private static async Task<string> ComputeSha256Async(string path)
        {
            await using var fs = File.OpenRead(path);
            return Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
        }

        private static async Task WaitForProcessExitAsync(int pid, int timeoutMs)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                var waitTask = proc.WaitForExitAsync();
                await Task.WhenAny(waitTask, Task.Delay(timeoutMs));
            }
            catch { }
        }

        private static void StartMainAndExit()
        {
            try
            {
                if (File.Exists(MainExePath))
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = MainExePath,
                        UseShellExecute = true,
                        WorkingDirectory = BaseDir
                    });
            }
            catch (Exception ex)
            {
                Log($"启动主程序失败：{ex.Message}");
            }
            Application.Current.Shutdown();
        }

        private static void Log(string message)
        {
            try
            {
                string dir = Path.Combine(BaseDir, "Logs");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "update_log.txt"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        private sealed record DownloadProgressInfo(double Percent, string Message);
    }
}