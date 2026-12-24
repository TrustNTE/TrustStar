using StarTrustDPS.Models;

namespace StarTrustDPS.Services.Interfaces
{
    public interface IConfigService
    {
        AppConfig Current { get; }

        void Load();
        void Save();
    }
}