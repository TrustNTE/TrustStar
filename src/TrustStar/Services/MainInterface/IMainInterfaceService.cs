using OpenCvSharp;
using TrustStar.Models.MainInterface;

namespace TrustStar.Services.MainInterface
{
    /// <summary>
    /// 主界面判断（只判断，不点击不按键）：
    /// 在 1920×1080 标准 BGR 帧上按 6 个模板各自的 ROI 搜索，
    /// 任意 3 个模板命中（相似度 ≥ 0.85）即判定玩家在主界面。
    /// 只写 DEBUG 日志：每个模板「找到了 / 没找到」，以及整体「找到了主界面 / 没找到主界面」。
    /// 其他功能注入本接口后直接调用 <see cref="IsMainInterface(Mat)"/> 即可。
    /// </summary>
    public interface IMainInterfaceService
    {
        /// <summary>
        /// 判断玩家是否在主界面：6 个模板命中任意 3 个即返回 true。
        /// 只做判断，不点击、不按键，只写 DEBUG 日志；传任意尺寸 BGR 帧会自动归一化到 1920×1080。
        /// 达到 3 个命中或剩余模板已不可能凑够 3 个时会短路，跳过剩余模板。
        /// </summary>
        bool IsMainInterface(Mat frame);

        /// <summary>
        /// 完整判断：逐个检查全部 6 个模板，返回每个模板的命中状态 / 最高相似度 / 命中中心，
        /// 同样只写 DEBUG 日志。需要细节或调试时使用。
        /// </summary>
        MainInterfaceJudgeResult Judge(Mat frame);

        /// <summary>
        /// 模板预检：检查 6 个主界面模板是否都存在、能成功解码且尺寸能放入各自 ROI。
        /// 返回 false 表示可用模板不足 3 个，无法形成有效的主界面判定，调用方应中止依赖主界面判断的流程。
        /// </summary>
        /// <param name="usableCount">可用模板数量。</param>
        /// <param name="error">不可用模板明细；可用但不足 6 个时也会返回明细，全部可用时为空字符串。</param>
        bool ValidateTemplates(out int usableCount, out string error);
    }
}