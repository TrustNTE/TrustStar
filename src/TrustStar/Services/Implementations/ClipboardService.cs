using TrustStar.Helpers;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    public sealed class ClipboardService : IClipboardService
    {
        public bool SetText(string text)
        {
            return ClipboardHelper.SetText(text);
        }
    }
}