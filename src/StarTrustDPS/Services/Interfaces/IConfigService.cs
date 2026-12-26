using StarTrustDPS.Models;

namespace StarTrustDPS.Services.Interfaces
{
    public interface IConfigService
    {
        AppConfig Current { get; }

        /// <summary>配置保存成功后触发，用于设置页实时预览伤害排行等已打开窗口。</summary>
        event Action? Changed;

        void Load();
        void Save();
    }
}