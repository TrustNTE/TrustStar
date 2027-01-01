using System.Windows;
using TrustStar.Views.Windows;

namespace TrustStar.Helpers.Presentation
{
    /// <summary>
    /// 项目统一的消息弹窗入口：转发到 Fluent 风格的 <see cref="MessageDialogWindow"/>，
    /// 替代 Win32 经典 MessageBox，并保持原有调用签名不变。
    /// </summary>
    public static class UiMessageBox
    {
        /// <summary>确认框：返回 true = 用户点了主按钮。</summary>
        public static bool Confirm(string title, string message,
            string confirmText = "确定", string cancelText = "取消", Window? owner = null)
        {
            return MessageDialogWindow.ShowConfirm(title, message, confirmText, cancelText, owner);
        }

        /// <summary>信息框：只有一个确认按钮。</summary>
        public static void Info(string title, string message, string okText = "好的", Window? owner = null)
        {
            MessageDialogWindow.ShowInfo(title, message, okText, owner);
        }

        /// <summary>信息框（带示意图与可点击链接）：按屏幕工作区自适应放大，图片可点击查看原图。</summary>
        public static void InfoWithImageAndLink(string title, string message, string imageUri,
            string linkPrompt, string linkText, string linkUri, string okText = "我知道了", Window? owner = null)
        {
            MessageDialogWindow.ShowInfoWithImageAndLink(title, message, imageUri,
                linkPrompt, linkText, linkUri, okText, owner);
        }

        /// <summary>错误框：只有一个确认按钮。</summary>
        public static void Error(string title, string message, string okText = "好的", Window? owner = null)
        {
            MessageDialogWindow.ShowError(title, message, okText, owner);
        }
    }
}
