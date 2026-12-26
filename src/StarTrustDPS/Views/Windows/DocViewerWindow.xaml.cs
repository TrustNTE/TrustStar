using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using Markdig;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Views.Windows
{
    /// <summary>软件内 Markdown 说明文档阅读器，避免把文档交给系统外部程序打开。</summary>
    public partial class DocViewerWindow : Wpf.Ui.Controls.FluentWindow
    {
        private readonly IStartPageNavigator? _startPageNavigator;

        public DocViewerWindow(string title, string content, IStartPageNavigator? startPageNavigator = null)
        {
            InitializeComponent();
            Title = $"说明文档 - {title}";
            _startPageNavigator = startPageNavigator;
            Loaded += async (_, _) => await LoadMarkdownAsync(content);
        }

        private async Task LoadMarkdownAsync(string markdownText)
        {
            try
            {
                string userDataFolder = Path.Combine(Path.GetTempPath(), "TrustStar_WebView2_Cache");
                var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, userDataFolder);

                await MarkdownWebView.EnsureCoreWebView2Async(env);
                MarkdownWebView.CoreWebView2.Profile.PreferredColorScheme =
                    Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Dark;
                MarkdownWebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;

                var pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();
                string htmlBody = Markdown.ToHtml(markdownText, pipeline);
                htmlBody = InlineLocalImages(htmlBody);

                string html = $@"
                    <!DOCTYPE html>
                    <html>
                    <head>
                        <meta charset=""utf-8"">
                        <style>
                            :root {{ color-scheme: dark; }}
                            body {{
                                font-family: 'MiSans', 'Segoe UI', 'Segoe UI Emoji', sans-serif;
                                background-color: transparent;
                                color: #E5E9F0;
                                line-height: 1.6;
                                padding: 20px 24px;
                                margin: 0;
                            }}
                            h1, h2, h3, h4, h5, h6 {{ color: #FFFFFF; margin-top: 1.5em; margin-bottom: 0.5em; }}
                            h1 {{ font-size: 26px; border-bottom: 1px solid #3E4452; padding-bottom: 8px; }}
                            h2 {{ font-size: 20px; border-bottom: 1px solid #30363D; padding-bottom: 6px; }}
                            h3 {{ font-size: 16px; color: #C9D1D9; }}
                            p, li {{ color: #B0B8C8; margin-bottom: 0.5em; }}
                            strong {{ color: #E5E9F0; }}
                            code {{ background-color: #2D333B; color: #C9D1D9; padding: 2px 5px; border-radius: 4px; }}
                            a {{ color: #58A6FF; text-decoration: none; cursor: pointer; font-weight: bold; }}
                            a:hover {{ text-decoration: underline; }}
                            ul, ol {{ padding-left: 1.5em; }}
                            blockquote {{
                                border-left: 4px solid #58A6FF;
                                margin: 1em 0;
                                padding: 0.5em 1em;
                                background-color: #2D333B;
                                border-radius: 0 4px 4px 0;
                                color: #8B949E;
                            }}
                            blockquote p {{ color: #8B949E; margin: 0; }}
                            img {{ max-width: 100%; border-radius: 6px; border: 1px solid #3E4452; margin: 8px 0; }}
                            table {{ border-collapse: collapse; width: 100%; margin: 12px 0; }}
                            th, td {{ border: 1px solid #3E4452; padding: 6px 10px; text-align: left; }}
                            th {{ background-color: #2D333B; color: #FFFFFF; }}
                        </style>
                    </head>
                    <body>
                        {htmlBody}
                        <script>
                            document.addEventListener('click', function(e) {{
                                if (e.target.tagName.toLowerCase() === 'a') {{
                                    var href = e.target.getAttribute('href');
                                    if (href && href.startsWith('app://')) {{
                                        e.preventDefault();
                                        window.chrome.webview.postMessage(href);
                                    }}
                                }}
                            }});
                        </script>
                    </body>
                    </html>";

                MarkdownWebView.NavigateToString(html);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"WebView2 初始化失败: {ex.Message}", "渲染错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string InlineLocalImages(string htmlBody)
        {
            try
            {
                string docRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Docs");
                return Regex.Replace(
                    htmlBody,
                    "<img\\s+[^>]*src=\"([^\"]+)\"[^>]*>",
                    match =>
                    {
                        string src = match.Groups[1].Value;
                        if (src.StartsWith("data:") || src.StartsWith("http:") ||
                            src.StartsWith("https:") || src.StartsWith("file:"))
                            return match.Value;

                        string rel = Uri.UnescapeDataString(src)
                            .Replace('/', Path.DirectorySeparatorChar)
                            .TrimStart('\\', '/');
                        string full = Path.Combine(docRoot, rel);
                        if (!File.Exists(full)) return match.Value;

                        try
                        {
                            byte[] bytes = File.ReadAllBytes(full);
                            string mime = Path.GetExtension(full).ToLowerInvariant() switch
                            {
                                ".png" => "image/png",
                                ".jpg" or ".jpeg" => "image/jpeg",
                                ".gif" => "image/gif",
                                ".webp" => "image/webp",
                                _ => "application/octet-stream"
                            };
                            string b64 = Convert.ToBase64String(bytes);
                            return match.Value.Replace($"src=\"{src}\"", $"src=\"data:{mime};base64,{b64}\"");
                        }
                        catch { return match.Value; }
                    });
            }
            catch { return htmlBody; }
        }

        private void OnWebMessageReceived(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string message = e.TryGetWebMessageAsString();
                if (!string.IsNullOrEmpty(message) && message.StartsWith("app://"))
                {
                    string target = message.Replace("app://", "");
                    Close();
                    _startPageNavigator?.NavigateTo(target);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DocViewer] 跳转失败: {ex.Message}");
            }
        }

        /// <summary>打开 Assets\Docs 下的 Markdown 文档。</summary>
        public static void ShowDoc(string title, string fileName, string fallbackContent = "")
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Docs", fileName);
                string content = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : fallbackContent;

                content = content
                    .Replace("1️⃣", "①").Replace("2️⃣", "②").Replace("3️⃣", "③")
                    .Replace("4️⃣", "④").Replace("5️⃣", "⑤").Replace("6️⃣", "⑥")
                    .Replace("7️⃣", "⑦").Replace("8️⃣", "⑧").Replace("9️⃣", "⑨")
                    .Replace("0️⃣", "⓪");

                Application.Current?.Dispatcher.Invoke(() =>
                {
                    var win = new DocViewerWindow(title, content);
                    if (Application.Current?.MainWindow is { IsLoaded: true } owner)
                        win.Owner = owner;
                    win.ShowDialog();
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"文档加载失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
    }
}