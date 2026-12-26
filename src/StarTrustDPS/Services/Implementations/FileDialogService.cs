using Microsoft.Win32;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>文件选择对话框服务实现。</summary>
    public sealed class FileDialogService : IFileDialogService
    {
        public string? PickOpenFile(string filter, string? title = null, string? initialDirectory = null)
        {
            var dialog = new OpenFileDialog { Filter = filter };
            if (!string.IsNullOrWhiteSpace(title)) dialog.Title = title;
            if (!string.IsNullOrWhiteSpace(initialDirectory)) dialog.InitialDirectory = initialDirectory;
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        public string? PickSaveFile(string filter, string? defaultFileName = null, string? initialDirectory = null, string? title = null)
        {
            var dialog = new SaveFileDialog { Filter = filter };
            if (!string.IsNullOrWhiteSpace(defaultFileName)) dialog.FileName = defaultFileName;
            if (!string.IsNullOrWhiteSpace(initialDirectory)) dialog.InitialDirectory = initialDirectory;
            if (!string.IsNullOrWhiteSpace(title)) dialog.Title = title;
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }
    }
}