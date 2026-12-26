using StarTrustDPS.Helpers;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    public sealed class ClipboardService : IClipboardService
    {
        public bool SetText(string text)
        {
            return ClipboardHelper.SetText(text);
        }
    }
}