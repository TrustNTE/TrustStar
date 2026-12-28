using System.IO;
using OpenCvSharp;

namespace TrustStar.Services.Yiciyuan
{
    /// <summary>异次元惩戒自动化用到的 UI 模板 ID（统一 Btu_ 前缀，放 Assets\RealtimeTriggers\Yiciyuan\）。</summary>
    public enum YiciyuanTemplateId
    {
        /// <summary>Btu_Carnival_ActivityImage：前往嘉年华入口图标（和文字模板同时存在才点它的中心）。</summary>
        CarnivalImage,

        /// <summary>Btu_Carnival_ActivityText：前往嘉年华入口文字「嘉年华活动」（和图片模板同时存在才算找到）。</summary>
        CarnivalText,

        /// <summary>Btu_Carnival_YiciyuanTab：「异次元」页签（点击中心切换到异次元活动界面）。</summary>
        YiciyuanTab,

        /// <summary>Btu_Carnival_YiciyuanPage：异次元活动界面标题（仅判断，不点击不按键）。</summary>
        YiciyuanPage,

        /// <summary>Btu_Carnival_GoNow：「立即前往」按钮（点击中心）。</summary>
        GoNow,

        /// <summary>Btu_Carnival_Nav：「导航」按钮（点击中心；点击后按钮消失）。</summary>
        Nav,
    }

    /// <summary>
    /// 一个模板的定义：文件名 / 说明 / 是否必需 / ROI（1920×1080 窗口内逻辑坐标 x,y,w,h）/ 匹配阈值。
    /// ROI 由用户实测的窗口内坐标 (x1,y1,x2,y2) 换算而来。
    /// </summary>
    public sealed record YiciyuanTemplateDef(
        YiciyuanTemplateId Id,
        string FileName,
        string Description,
        bool Required,
        Rect Roi,
        double Threshold = 0.85)
    {
        /// <summary>ROI 是否已配置（宽高都 &gt; 0）；未配置时整帧搜索。</summary>
        public bool HasRoi => Roi.Width > 0 && Roi.Height > 0;
    }

    /// <summary>
    /// 异次元惩戒模板清单：6 个活动导航模板已按用户提供的窗口内 ROI 填好（阈值 0.85）。
    /// 报名不再依赖交互提示模板（NPC 咪夏旁边一圈内按距离判断即可按 F）。
    /// 导航流程：按 ESC 打开活动入口 → 前往嘉年华（图片+文字两个模板都在）→ 切换到异次元 → 异次元活动界面（仅判断）
    /// → 立即前往 → 导航（点击后按钮消失）→ 缺德地图自动寻路，停住后还没到 NPC 就用 WASD 补齐。
    /// </summary>
    public static class YiciyuanTemplateCatalog
    {
        /// <summary>模板资源相对目录（与 UnstableSpace 同级，位于输出目录下的 Assets\RealtimeTriggers\Yiciyuan）。</summary>
        public const string AssetFolder = "Assets/RealtimeTriggers/Yiciyuan";

        private static readonly YiciyuanTemplateDef[] Defs =
        {
            new(YiciyuanTemplateId.CarnivalImage, "Btu_Carnival_ActivityImage.bmp",
                "前往嘉年华 · 活动图标（点击中心）", true,
                new Rect(1510, 425, 78, 88), 0.85),

            new(YiciyuanTemplateId.CarnivalText, "Btu_Carnival_ActivityText.bmp",
                "前往嘉年华 · 活动文字「嘉年华活动」（仅判断）", true,
                new Rect(1510, 425, 78, 88), 0.85),

            new(YiciyuanTemplateId.YiciyuanTab, "Btu_Carnival_YiciyuanTab.bmp",
                "切换到异次元 · 「异次元」页签（点击中心）", true,
                new Rect(223, 308, 139, 69), 0.85),

            new(YiciyuanTemplateId.YiciyuanPage, "Btu_Carnival_YiciyuanPage.bmp",
                "异次元活动界面（仅判断）", true,
                new Rect(1549, 162, 102, 58), 0.85),

            new(YiciyuanTemplateId.GoNow, "Btu_Carnival_GoNow.bmp",
                "立即前往按钮（点击中心）", true,
                new Rect(1579, 955, 108, 61), 0.85),

            new(YiciyuanTemplateId.Nav, "Btu_Carnival_Nav.bmp",
                "导航按钮（点击中心；点击后消失）", true,
                new Rect(1447, 961, 61, 53), 0.85),
        };

        /// <summary>全部模板定义（顺序固定，供 UI 展示模板就绪检查）。</summary>
        public static IReadOnlyList<YiciyuanTemplateDef> All => Defs;

        public static YiciyuanTemplateDef? Find(YiciyuanTemplateId id)
        {
            foreach (var def in Defs)
            {
                if (def.Id == id) return def;
            }
            return null;
        }

        /// <summary>模板文件在输出目录下的相对路径。</summary>
        public static string? RelativePathOf(YiciyuanTemplateId id)
        {
            var def = Find(id);
            if (def == null) return null;
            return Path.Combine(AssetFolder.Replace('/', Path.DirectorySeparatorChar), def.FileName);
        }

        /// <summary>模板在输出目录下的完整路径（仅用于错误日志提示应放置的位置）。</summary>
        public static string FullPathOf(YiciyuanTemplateDef def) =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, AssetFolder, def.FileName);
    }
}