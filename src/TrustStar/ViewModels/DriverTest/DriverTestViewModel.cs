using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Models.DriverTest;
using TrustStar.Models.Ocr;
using TrustStar.Services;
using TrustStar.Services.DriverTest;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels.DriverTest
{
    /// <summary>
    /// 启动页「键鼠驱动测试」VM：点击测试 / OCR 测试 / 模板测试。
    /// 所有测试按钮先过 EngineGuard.EnsureReady（截图引擎未启动时弹出统一引导窗）；
    /// 测试结果统一输出到项目日志（前缀【键鼠驱动测试】），不在卡片上保留单独的结果区。
    /// </summary>
    public partial class DriverTestViewModel : ObservableObject
    {
        private const int BaseWidth = RenderContextManager.BaseWidth;
        private const int BaseHeight = RenderContextManager.BaseHeight;
        private const string LogTag = "【键鼠驱动测试】";

        private readonly IDriverTestService _service;
        private readonly IFileDialogService _fileDialog;
        private readonly ILogService _log;

        public IReadOnlyList<string> TemplateActionOptions { get; } = new[] { "点击", "按键" };
        public IReadOnlyList<string> ClickButtonOptions { get; } = new[] { "左键", "右键" };

        // ───────────── 快速填充（按分隔符拆分坐标串自动填入对应输入框） ─────────────
        [ObservableProperty] private string _coordinateSeparator = ",";
        [ObservableProperty] private string _quickClickText = string.Empty;
        [ObservableProperty] private string _quickOcrText = string.Empty;
        [ObservableProperty] private string _quickTemplateRoiText = string.Empty;

        // ───────────── 点击测试 ─────────────
        [ObservableProperty] private string _clickXText = string.Empty;
        [ObservableProperty] private string _clickYText = string.Empty;

        // ───────────── OCR 测试 ─────────────
        [ObservableProperty] private string _ocrX1Text = string.Empty;
        [ObservableProperty] private string _ocrY1Text = string.Empty;
        [ObservableProperty] private string _ocrX2Text = string.Empty;
        [ObservableProperty] private string _ocrY2Text = string.Empty;

        // ───────────── 模板测试 ─────────────
        [ObservableProperty] private string _templateX1Text = string.Empty;
        [ObservableProperty] private string _templateY1Text = string.Empty;
        [ObservableProperty] private string _templateX2Text = string.Empty;
        [ObservableProperty] private string _templateY2Text = string.Empty;
        [ObservableProperty] private string _templatePath = string.Empty;
        [ObservableProperty] private string _templateDisplayText = "未导入模板";
        [ObservableProperty] private int _selectedTemplateActionIndex;
        [ObservableProperty] private int _selectedClickButtonIndex;
        [ObservableProperty] private string _customKeyText = "F";

        [ObservableProperty] private bool _isBusy;

        public bool IsNotBusy => !IsBusy;
        public bool IsClickAction => SelectedTemplateActionIndex == 0;
        public bool IsKeyAction => !IsClickAction;

        public DriverTestViewModel(IDriverTestService service, IFileDialogService fileDialog, ILogService log)
        {
            _service = service;
            _fileDialog = fileDialog;
            _log = log;
        }

        partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsNotBusy));

        partial void OnSelectedTemplateActionIndexChanged(int value)
        {
            OnPropertyChanged(nameof(IsClickAction));
            OnPropertyChanged(nameof(IsKeyAction));
        }

        partial void OnTemplatePathChanged(string value)
        {
            TemplateDisplayText = string.IsNullOrWhiteSpace(value) ? "未导入模板" : Path.GetFileName(value);
        }

        partial void OnQuickClickTextChanged(string value)
        {
            if (TryParseQuickFillNumbers(value, 2, out int[] nums))
            {
                ClickXText = nums[0].ToString();
                ClickYText = nums[1].ToString();
            }
        }

        partial void OnQuickOcrTextChanged(string value)
        {
            if (TryParseQuickFillNumbers(value, 4, out int[] nums))
            {
                OcrX1Text = nums[0].ToString();
                OcrY1Text = nums[1].ToString();
                OcrX2Text = nums[2].ToString();
                OcrY2Text = nums[3].ToString();
            }
        }

        partial void OnQuickTemplateRoiTextChanged(string value)
        {
            if (TryParseQuickFillNumbers(value, 4, out int[] nums))
            {
                TemplateX1Text = nums[0].ToString();
                TemplateY1Text = nums[1].ToString();
                TemplateX2Text = nums[2].ToString();
                TemplateY2Text = nums[3].ToString();
            }
        }

        /// <summary>按分隔符拆分快速填充文本；数量正好等于期望个数且全部为整数才返回 true。</summary>
        private bool TryParseQuickFillNumbers(string? text, int expectedCount, out int[] numbers)
        {
            numbers = Array.Empty<int>();
            if (string.IsNullOrWhiteSpace(text)) return false;

            string separator = string.IsNullOrEmpty(CoordinateSeparator) ? "," : CoordinateSeparator;
            string[] parts = text.Split(new[] { separator }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != expectedCount) return false;

            var parsed = new int[expectedCount];
            for (int i = 0; i < expectedCount; i++)
            {
                if (!int.TryParse(parts[i], out parsed[i])) return false;
            }
            numbers = parsed;
            return true;
        }

        // ───────────── 模板导入 ─────────────

        [RelayCommand]
        private void ImportTemplate()
        {
            string? path = _fileDialog.PickOpenFile(
                "图片文件|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff|所有文件|*.*",
                "导入模板");
            if (string.IsNullOrWhiteSpace(path)) return;

            TemplatePath = path;
            _log.LogInfo($"{LogTag}已导入模板：{Path.GetFileName(path)}");
            _log.LogDebug($"{LogTag}模板路径：{path}");
        }

        // ───────────── 1. 点击测试 ─────────────

        [RelayCommand]
        private async Task RunClickTestAsync()
        {
            if (IsBusy) return;
            if (!EngineGuard.EnsureReady()) return;

            if (!TryParseInt(ClickXText, "X", out int x, out string error)
                || !TryParseInt(ClickYText, "Y", out int y, out error))
            {
                _log.LogWarning($"{LogTag}{error}");
                return;
            }
            if (x < 0 || x >= BaseWidth || y < 0 || y >= BaseHeight)
            {
                _log.LogWarning($"{LogTag}点击坐标超出范围：X 需在 0~{BaseWidth - 1}，Y 需在 0~{BaseHeight - 1}（1920×1080 逻辑坐标）");
                return;
            }

            IsBusy = true;
            try
            {
                await Task.Run(() => _service.ClickLogical(x, y));
            }
            catch (Exception ex)
            {
                _log.LogError($"{LogTag}点击测试异常：{ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ───────────── 2. OCR 测试 ─────────────

        [RelayCommand]
        private async Task RunOcrTestAsync()
        {
            if (IsBusy) return;
            if (!EngineGuard.EnsureReady()) return;

            if (!TryParseRegion(OcrX1Text, OcrY1Text, OcrX2Text, OcrY2Text, out OcrRegion? region, out string error))
            {
                _log.LogWarning($"{LogTag}{error}");
                return;
            }

            IsBusy = true;
            try
            {
                await Task.Run(() => _service.OcrAsync(region));
            }
            catch (Exception ex)
            {
                _log.LogError($"{LogTag}OCR 测试异常：{ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ───────────── 3. 模板测试 ─────────────

        [RelayCommand]
        private async Task RunTemplateTestAsync()
        {
            if (IsBusy) return;
            if (!EngineGuard.EnsureReady()) return;

            if (string.IsNullOrWhiteSpace(TemplatePath))
            {
                _log.LogWarning($"{LogTag}请先点击「导入模板」选择模板图片");
                return;
            }
            if (!TryParseRegion(TemplateX1Text, TemplateY1Text, TemplateX2Text, TemplateY2Text, out OcrRegion? roi, out string error))
            {
                _log.LogWarning($"{LogTag}{error}");
                return;
            }

            DriverTestAction action = IsClickAction ? DriverTestAction.Click : DriverTestAction.Key;
            DriverTestMouseButton button = SelectedClickButtonIndex == 1 ? DriverTestMouseButton.Right : DriverTestMouseButton.Left;
            string templatePath = TemplatePath;
            string customKey = CustomKeyText;

            IsBusy = true;
            try
            {
                await Task.Run(() => _service.TemplateAsync(templatePath, roi, action, button, customKey));
            }
            catch (Exception ex)
            {
                _log.LogError($"{LogTag}模板测试异常：{ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ───────────── 输入校验 ─────────────

        private static bool TryParseInt(string? text, string fieldName, out int value, out string error)
        {
            error = string.Empty;
            if (!int.TryParse((text ?? string.Empty).Trim(), out value))
            {
                error = $"{fieldName} 需填写整数";
                return false;
            }
            return true;
        }

        /// <summary>
        /// 解析区域输入：四项全部留空返回 null（调用方按整屏处理）；填了任意一项则四项都必须填写。
        /// 坐标范围统一为 1920×1080 逻辑坐标。
        /// </summary>
        private static bool TryParseRegion(string? x1Text, string? y1Text, string? x2Text, string? y2Text,
            out OcrRegion? region, out string error)
        {
            region = null;
            error = string.Empty;
            bool any = !string.IsNullOrWhiteSpace(x1Text) || !string.IsNullOrWhiteSpace(y1Text)
                       || !string.IsNullOrWhiteSpace(x2Text) || !string.IsNullOrWhiteSpace(y2Text);
            if (!any) return true;

            if (!int.TryParse((x1Text ?? string.Empty).Trim(), out int x1)
                || !int.TryParse((y1Text ?? string.Empty).Trim(), out int y1)
                || !int.TryParse((x2Text ?? string.Empty).Trim(), out int x2)
                || !int.TryParse((y2Text ?? string.Empty).Trim(), out int y2))
            {
                error = "区域坐标需同时填写 4 个整数（x1 y1 x2 y2），或全部留空使用整屏";
                return false;
            }
            if (x1 < 0 || y1 < 0 || x2 > BaseWidth || y2 > BaseHeight || x2 <= x1 || y2 <= y1)
            {
                error = $"区域坐标无效：需满足 0 ≤ x1 < x2 ≤ {BaseWidth}、0 ≤ y1 < y2 ≤ {BaseHeight}（1920×1080 逻辑坐标）";
                return false;
            }

            region = OcrRegion.From(x1, y1, x2, y2);
            return true;
        }
    }
}