using OpenCvSharp;

namespace TrustStar.Services.ClickVerification
{
    public sealed class ClickEffectVerifier : IClickEffectVerifier
    {
        public bool IsAlreadySatisfied(ClickEffectSpec? spec, Mat frame)
        {
            if (spec == null || frame == null || frame.Empty()) return false;
            try { return spec.IsSatisfied(frame); }
            catch { return false; }
        }

        public ClickEffectWatch Begin(ClickEffectSpec spec, long baselineFrameSeq, long clickCompletedAtMs)
            => new(spec, baselineFrameSeq, clickCompletedAtMs);
    }
}