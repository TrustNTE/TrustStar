namespace TrustStar.Services.Interfaces
{
    /// <summary>文件选择对话框服务（ViewModel 不直接引用 Win32 对话框类型）。</summary>
    public interface IFileDialogService
    {
        /// <summary>弹出“打开文件”对话框，取消返回 null。</summary>
        string? PickOpenFile(string filter, string? title = null, string? initialDirectory = null);

        /// <summary>弹出“保存文件”对话框；取消返回 null。</summary>
        string? PickSaveFile(string filter, string? defaultFileName = null, string? initialDirectory = null, string? title = null);

        /// <summary>弹出选择文件夹对话框，取消返回 null。</summary>
        string? PickFolder(string description, string? initialDirectory = null);
    }
}