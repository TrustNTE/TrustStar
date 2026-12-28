using System.IO;
using OpenCvSharp;
using TrustStar.Models.SelfRescue;

namespace TrustStar.Services.SelfRescue
{
    /// <summary>
    /// 一个自救模板的定义：文件名 / 显示名 / ROI（1920×1080 窗口内逻辑坐标 x,y,宽×高）/ 触发动作 / 阈值。
    /// ROI 由窗口内坐标 (x1,y1,x2,y2) 换算为 x, y, x2-x1, y2-y1。
    /// </summary>
    public sealed record SelfRescueTemplateDef(
        SelfRescueTemplateId Id,
        string FileName,
        string DisplayName,
        Rect Roi,
        SelfRescueActionKind Action,
        ushort VirtualKey,
        bool WaitForGameLoad,
        double Threshold = SelfRescueTemplateCatalog.DefaultThreshold)
    {
        /// <summary>是否整窗搜索（未配置 ROI 时）。</summary>
        public bool IsWholeWindow => Roi.Width <= 0 || Roi.Height <= 0;
    }

    /// <summary>
    /// 自救模板清单：统一 Btu_ 前缀，命名格式 图片_用途_图片名（Btu_SelfRescue_xxx.bmp），
    /// 模板放输出目录 Assets\RealtimeTriggers\SelfRescue\ 下；所有模板阈值 0.85。
    /// 顺序即匹配优先级：同一帧命中多个模板时只执行排在最前面的一个，避免连点误操作。
    /// </summary>
    public static class SelfRescueTemplateCatalog
    {
        /// <summary>模板资源相对目录（位于输出目录下）。</summary>
        public const string AssetFolder = "Assets/RealtimeTriggers/SelfRescue";

        /// <summary>模板匹配统一阈值。</summary>
        public const double DefaultThreshold = 0.85;

        /// <summary>ESC 虚拟键。</summary>
        public const ushort VkEscape = 0x1B;

        /// <summary>P 键虚拟键。</summary>
        public const ushort VkP = 0x50;

        private static readonly SelfRescueTemplateDef[] Defs =
        {
            // 窗口内 ROI：1841,28,1883,70 (42×42) → 左键点击
            new(SelfRescueTemplateId.X, "Btu_SelfRescue_X.bmp", "x",
                new Rect(1841, 28, 42, 42), SelfRescueActionKind.ClickLeft, 0, WaitForGameLoad: false),

            // 窗口内 ROI：657,863,763,962 (106×99) → 左键点击
            new(SelfRescueTemplateId.MaterialSelectCancel, "Btu_SelfRescue_MaterialSelectCancel.bmp", "材料自选_取消",
                new Rect(657, 863, 106, 99), SelfRescueActionKind.ClickLeft, 0, WaitForGameLoad: false),

            // 窗口内 ROI：1659,112,1711,161 (52×49) → 左键点击
            new(SelfRescueTemplateId.SkillUpgradeCancel, "Btu_SelfRescue_SkillUpgradeCancel.bmp", "技能进阶_取消",
                new Rect(1659, 112, 52, 49), SelfRescueActionKind.ClickLeft, 0, WaitForGameLoad: false),

            // 窗口内 ROI：13,21,92,86 (79×65) → 按 ESC
            new(SelfRescueTemplateId.FishingBack, "Btu_SelfRescue_FishingBack.bmp", "钓鱼_返回",
                new Rect(13, 21, 79, 65), SelfRescueActionKind.PressKey, VkEscape, WaitForGameLoad: false),

            // 窗口内 ROI：1129,918,1307,1049 (178×131) → 左键点击
            new(SelfRescueTemplateId.ExitFishing, "Btu_SelfRescue_ExitFishing.bmp", "退出钓鱼",
                new Rect(1129, 918, 178, 131), SelfRescueActionKind.ClickLeft, 0, WaitForGameLoad: false),

            // 窗口内 ROI：142,216,212,277 (70×61) → 左键点击；退出家园等待游戏加载
            new(SelfRescueTemplateId.ExitHomeKeyP, "Btu_SelfRescue_ExitHomeKeyP.bmp", "退出家园_按键P",
                new Rect(142, 216, 70, 61), SelfRescueActionKind.ClickLeft, 0, WaitForGameLoad: true),

            // 窗口内 ROI：1144,767,1239,826 (95×59) → 左键点击；退出家园等待游戏加载
            new(SelfRescueTemplateId.ExitHomeConfirm, "Btu_SelfRescue_ExitHomeConfirm.bmp", "退出家园_确认",
                new Rect(1144, 767, 95, 59), SelfRescueActionKind.ClickLeft, 0, WaitForGameLoad: true),

            // 窗口内 ROI：900,749,998,823 (98×74) → 左键点击
            new(SelfRescueTemplateId.Ok, "Btu_SelfRescue_Ok.bmp", "好的",
                new Rect(900, 749, 98, 74), SelfRescueActionKind.ClickLeft, 0, WaitForGameLoad: false),

            // 窗口内 ROI：181,211,270,265 (89×54) → 按 P；退出副本等待游戏加载
            new(SelfRescueTemplateId.ExitDungeonKeyP, "Btu_SelfRescue_ExitDungeonKeyP.bmp", "退出副本_按键P",
                new Rect(181, 211, 89, 54), SelfRescueActionKind.PressKey, VkP, WaitForGameLoad: true),

            // 窗口内 ROI：146,220,183,260 (37×40) → 按 P；按 P 后等待游戏加载
            new(SelfRescueTemplateId.BookP, "Btu_SelfRescue_BookP.bmp", "书本P_P",
                new Rect(146, 220, 37, 40), SelfRescueActionKind.PressKey, VkP, WaitForGameLoad: true),

            // 窗口内 ROI：1653,913,1750,978 (97×65) → 左键点击
            new(SelfRescueTemplateId.Revive, "Btu_SelfRescue_Revive.bmp", "角色阵亡点击复活",
                new Rect(1653, 913, 97, 65), SelfRescueActionKind.ClickLeft, 0, WaitForGameLoad: false),
        };

        /// <summary>全部模板定义（顺序固定，优先级与声明顺序一致）。</summary>
        public static IReadOnlyList<SelfRescueTemplateDef> All => Defs;

        public static SelfRescueTemplateDef? Find(SelfRescueTemplateId id)
        {
            foreach (var def in Defs)
            {
                if (def.Id == id) return def;
            }
            return null;
        }

        /// <summary>模板文件在输出目录下的相对路径。</summary>
        public static string RelativePathOf(SelfRescueTemplateId id)
        {
            var def = Find(id);
            return def == null ? string.Empty : Path.Combine(AssetFolder, def.FileName);
        }

        /// <summary>模板文件绝对路径（按当前程序输出目录定位）。</summary>
        public static string FullPathOf(SelfRescueTemplateDef def)
            => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, AssetFolder, def.FileName);
    }
}