using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Helpers;

namespace StarTrustDPS.ViewModels
{
    /// <summary>
    /// 「同时启动星痕共鸣」卡片命令（移植自 TrustNTE StartPageViewModel.Launcher.cs）：
    /// 浏览选择 wegame.exe、从注册表自动探测 WeGame 路径。
    /// </summary>
    public partial class StartPageViewModel
    {
        [RelayCommand]
        private void BrowseGamePath()
        {
            string? path = _fileDialog.PickOpenFile("可执行文件 (*.exe)|*.exe", "请选择 WeGame（wegame.exe）");
            if (!string.IsNullOrWhiteSpace(path)) GamePath = path;
        }

        [RelayCommand]
        private void AutoDetectGamePath()
        {
            string? path = RegistryHelper.FindWeGamePath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                GamePath = path;
                _log.LogInfo($"[启动器] 自动获取成功！WeGame 路径：{path}");
            }
            else
            {
                _log.LogWarning("[启动器] 自动获取失败：注册表中未找到 WeGame，请手动浏览 wegame.exe。");
            }
        }
    }
}