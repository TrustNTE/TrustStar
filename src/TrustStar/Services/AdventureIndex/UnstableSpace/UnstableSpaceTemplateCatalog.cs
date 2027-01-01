using System.Collections.Generic;
using System.IO;
using OpenCvSharp;

namespace TrustStar.Services.AdventureIndex.UnstableSpace
{
    /// <summary>冒险索引 · 不稳定空间自动化用到的 UI 模板 ID（模板位于 Assets\RealtimeTriggers\UnstableSpace）。</summary>
    public enum UnstableSpaceTemplateId
    {
        /// <summary>不稳定空间_卡尼曼试炼_标题：卡尼曼试炼副本标题（仅资源归档，进本识别走抓包场景 ID 6024）。</summary>
        KanamiaTitle,
        /// <summary>不稳定空间_镜中的审判_标题：镜中的审判副本标题（仅资源归档，进本识别走抓包场景 ID 6595）。</summary>
        MirrorTitle,
        /// <summary>不稳定空间_通用_下一步：结算界面「下一步」。</summary>
        Next,
        /// <summary>不稳定空间_通用_退出：结算界面「退出」。</summary>
        Exit,
        /// <summary>不稳定空间_通用_加载中：读图左下角加载标识。</summary>
        Loading,
        /// <summary>不稳定空间_通用_复活：阵亡复活按钮。</summary>
        Revive,
        /// <summary>不稳定空间_通用_使用复活豆：复活豆确认弹窗（出现时点击弹窗外取消位置）。</summary>
        UseReviveBean,
        /// <summary>不稳定空间_通用_商店选中：赛季积分商店页签选中态。</summary>
        SeasonShopSelected,
        /// <summary>不稳定空间_通用_已售罄：赛季商店商品已售罄标记。</summary>
        SoldOut,
        /// <summary>btu_singleDuo：不稳定空间入口菜单「单人 / 双人」选项文字（与实时触发共用模板）。</summary>
        SingleDuo,
        /// <summary>btu_enterDungeon：不稳定空间入口菜单「进入副本」按钮（与实时触发共用模板）。</summary>
        EnterDungeon,
        /// <summary>btu_cancel：匹配确认弹窗「取消」（与实时触发共用模板）。</summary>
        Cancel,
        /// <summary>btu_teammate_confirm：队员确认弹窗「确认」（与实时触发共用模板）。</summary>
        TeammateConfirm
    }

    /// <summary>一个模板的定义：文件名 / 说明 / 是否必需 / ROI（1920×1080 基准坐标）/ 匹配阈值。</summary>
    public sealed record UnstableSpaceTemplateDef(
        UnstableSpaceTemplateId Id,
        string FileName,
        string Description,
        bool Required,
        Rect Roi,
        double Threshold = 0.75);

    /// <summary>
    /// 不稳定空间模板清单：各模板 ROI 按 1920×1080 基准坐标登记。
    /// 进本（匹配 / 确认 / 取消）不靠标题模板识别，统一用实时触发同款抓包（TeamActivity SceneId 6024 / 6595）判定。
    /// </summary>
    public static class UnstableSpaceTemplateCatalog
    {
        public const string AssetFolder = "Assets/RealtimeTriggers/UnstableSpace";

        private static readonly UnstableSpaceTemplateDef[] Defs =
        {
            new(UnstableSpaceTemplateId.KanamiaTitle, "不稳定空间_卡尼曼试炼_标题.png",
                "卡尼曼试炼 · 副本标题（进本识别走抓包 6024，仅保留模板归档）", false,
                new Rect(740, 630, 320, 120), 0.70),
            new(UnstableSpaceTemplateId.MirrorTitle, "不稳定空间_镜中的审判_标题.png",
                "镜中的审判 · 副本标题（进本识别走抓包 6595，仅保留模板归档）", false,
                new Rect(740, 330, 320, 120), 0.70),
            new(UnstableSpaceTemplateId.Next, "不稳定空间_通用_下一步.png",
                "结算界面「下一步」（点击中心）", true,
                new Rect(860, 920, 200, 100), 0.75),
            new(UnstableSpaceTemplateId.Exit, "不稳定空间_通用_退出.png",
                "结算界面「退出」（点击中心）", true,
                new Rect(1670, 960, 200, 110), 0.75),
            new(UnstableSpaceTemplateId.Loading, "不稳定空间_通用_加载中.png",
                "读图加载标识（仅判断）", true,
                new Rect(0, 820, 300, 90), 0.75),
            new(UnstableSpaceTemplateId.Revive, "不稳定空间_通用_复活.png",
                "阵亡复活按钮（点击中心）", true,
                new Rect(1540, 880, 260, 130), 0.75),
            new(UnstableSpaceTemplateId.UseReviveBean, "不稳定空间_通用_使用复活豆.png",
                "使用复活豆确认弹窗（出现时点击弹窗外的取消位置）", true,
                new Rect(560, 330, 800, 120), 0.75),
            new(UnstableSpaceTemplateId.SeasonShopSelected, "不稳定空间_通用_商店选中.png",
                "赛季积分商店选中态（仅判断）", true,
                new Rect(0, 520, 180, 160), 0.75),
            new(UnstableSpaceTemplateId.SoldOut, "不稳定空间_通用_已售罄.png",
                "赛季商店商品已售罄标记", true,
                new Rect(200, 430, 1450, 80), 0.75),
            new(UnstableSpaceTemplateId.SingleDuo, "btu_singleDuo.png",
                "入口菜单 单人 / 双人选项（模板为文字，点击左侧复选框）", true,
                new Rect(1475, 892, 180, 62), 0.74),
            new(UnstableSpaceTemplateId.EnterDungeon, "btu_enterDungeon.png",
                "入口菜单 进入副本（点击中心）", true,
                new Rect(1723, 966, 151, 66), 0.76),
            new(UnstableSpaceTemplateId.Cancel, "btu_cancel.PNG",
                "匹配确认弹窗 取消（点击中心）", true,
                new Rect(1648, 943, 151, 103), 0.76),
            new(UnstableSpaceTemplateId.TeammateConfirm, "btu_teammate_confirm.png",
                "队员确认弹窗 确认（点击中心）", true,
                new Rect(1676, 968, 116, 51), 0.76),
        };

        public static IReadOnlyList<UnstableSpaceTemplateDef> All => Defs;

        public static UnstableSpaceTemplateDef? Find(UnstableSpaceTemplateId id)
        {
            foreach (var def in Defs)
            {
                if (def.Id == id) return def;
            }
            return null;
        }

        public static string? RelativePathOf(UnstableSpaceTemplateId id)
        {
            var def = Find(id);
            if (def == null) return null;
            return Path.Combine(AssetFolder.Replace('/', Path.DirectorySeparatorChar), def.FileName);
        }

        /// <summary>模板文件是否就绪（清单登记且输出目录下文件存在）。</summary>
        public static bool IsAvailable(UnstableSpaceTemplateId id)
        {
            string? relative = RelativePathOf(id);
            if (string.IsNullOrEmpty(relative)) return false;
            return File.Exists(Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, relative));
        }
    }
}
