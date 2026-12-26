namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>实时触发的语音播报（区域提醒等）。</summary>
    public interface IRealtimeTriggerVoiceService
    {
        void Speak(string text);
    }
}