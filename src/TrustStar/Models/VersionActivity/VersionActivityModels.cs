using System.Collections.Generic;

namespace TrustStar.Models.VersionActivity
{
    /// <summary>版本归属枚举，分类判断的唯一依据。</summary>
    public enum VersionStage
    {
        Current,
        History,
        /// <summary>游星岛活动：不随版本更迭，单独归类到「游星岛」分类。</summary>
        Youxingdao,
    }

    /// <summary>版本活动目录条目：只描述活动的静态事实，收藏/喜欢状态由用户状态文件单独保存。</summary>
    public class VersionActivityInfo
    {
        public string Id { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        /// <summary>所属版本号，如 "S5"。</summary>
        public string Version { get; set; } = string.Empty;

        /// <summary>json 中的 stage 原始字符串（"Current"/"History"/"Youxingdao"）。</summary>
        public string Stage { get; set; } = "History";

        /// <summary>解析后的强类型归属，由目录服务加载时填充。</summary>
        public VersionStage StageKind { get; set; } = VersionStage.History;

        /// <summary>行内设置视图路由名，为空或未注册对应视图时不可展开设置。</summary>
        public string Route { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public List<string> Tags { get; set; } = new();

        public int SortOrder { get; set; }

        public bool Enabled { get; set; } = true;
    }

    /// <summary>activities.json 根对象。</summary>
    public class VersionActivityCatalog
    {
        public string CurrentVersion { get; set; } = string.Empty;

        public List<VersionActivityInfo> Activities { get; set; } = new();
    }

    /// <summary>用户状态文件（UserData/VersionActivities/VersionActivityState.json）的形状。</summary>
    public class UserActivityState
    {
        public List<string> Favorites { get; set; } = new();

        public List<string> Likes { get; set; } = new();
    }
}