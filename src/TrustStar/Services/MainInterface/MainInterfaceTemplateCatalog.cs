using System.IO;
using OpenCvSharp;
using TrustStar.Models.MainInterface;

namespace TrustStar.Services.MainInterface
{
    /// <summary>
    /// 一个主界面判断模板的定义：文件名 / 显示名 / ROI（1920×1080 窗口内逻辑坐标 x,y,宽×高）/ 阈值。
    /// ROI 由窗口内坐标 (x1,y1,x2,y2) 换算为 x, y, x2-x1, y2-y1；宽高为 0 表示未配置 ROI，整窗搜索。
    /// </summary>
    public sealed record MainInterfaceTemplateDef(
        MainInterfaceTemplateId Id,
        string FileName,
        string DisplayName,
        Rect Roi,
        double Threshold = MainInterfaceTemplateCatalog.DefaultThreshold)
    {
        /// <summary>是否整窗搜索（没有配置 ROI 时）。</summary>
        public bool IsWholeWindow => Roi.Width <= 0 || Roi.Height <= 0;
    }

    /// <summary>
    /// 主界面判断模板清单：统一 Btu_ 前缀，命名格式 图片_用途_图片名（Btu_MainInterface_xxx.bmp），
    /// 模板放输出目录 Assets\RealtimeTriggers\MainInterface\ 下；所有模板阈值 0.85。
    /// 命中任意 3 个模板即判定玩家在主界面。
    /// </summary>
    public static class MainInterfaceTemplateCatalog
    {
        /// <summary>模板资源相对目录（位于输出目录下）。</summary>
        public const string AssetFolder = "Assets/RealtimeTriggers/MainInterface";

        /// <summary>模板匹配统一阈值。</summary>
        public const double DefaultThreshold = 0.85;

        private static readonly MainInterfaceTemplateDef[] Defs =
        {
            new(MainInterfaceTemplateId.ThreeDots, "Btu_MainInterface_ThreeDots.bmp", "三个点",
                new Rect(8, 668, 57, 59)),

            new(MainInterfaceTemplateId.Swim, "Btu_MainInterface_Swim.bmp", "游泳",
                new Rect(1238, 985, 100, 77)),

            new(MainInterfaceTemplateId.TrackQuest, "Btu_MainInterface_TrackQuest.bmp", "追中的任务",
                new Rect(28, 255, 73, 36)),

            new(MainInterfaceTemplateId.FourGrids, "Btu_MainInterface_FourGrids.bmp", "四个格子",
                new Rect(1800, 1000, 53, 54)),

            new(MainInterfaceTemplateId.PlayerId, "Btu_MainInterface_PlayerId.bmp", "玩家编号",
                new Rect(474, 1016, 68, 34)),

            // 长安导航：窗口内 ROI 1339,1051,1407,1079 (68×28)
            new(MainInterfaceTemplateId.ChanganNav, "Btu_MainInterface_ChanganNav.bmp", "长安导航",
                new Rect(1339, 1051, 68, 28)),
        };

        /// <summary>全部模板定义（顺序固定，长安导航在最后）。</summary>
        public static IReadOnlyList<MainInterfaceTemplateDef> All => Defs;

        public static MainInterfaceTemplateDef? Find(MainInterfaceTemplateId id)
        {
            foreach (var def in Defs)
            {
                if (def.Id == id) return def;
            }
            return null;
        }

        /// <summary>模板文件在输出目录下的相对路径。</summary>
        public static string RelativePathOf(MainInterfaceTemplateId id)
        {
            var def = Find(id);
            if (def == null) return string.Empty;
            return Path.Combine(AssetFolder.Replace('/', Path.DirectorySeparatorChar), def.FileName);
        }

        /// <summary>模板在输出目录下的完整路径（用于日志提示应放置的位置）。</summary>
        public static string FullPathOf(MainInterfaceTemplateDef def) =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, AssetFolder, def.FileName);
    }
}