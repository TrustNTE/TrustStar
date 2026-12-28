namespace TrustStar.Models.SelfRescue
{
    /// <summary>
    /// 自救流程用到的模板 ID（顺序与自助脱困时的匹配优先级一致）。
    /// </summary>
    public enum SelfRescueTemplateId
    {
        /// <summary>右上角关闭按钮 x。</summary>
        X,

        /// <summary>材料自选_取消。</summary>
        MaterialSelectCancel,

        /// <summary>技能进阶_取消。</summary>
        SkillUpgradeCancel,

        /// <summary>钓鱼_返回（按 ESC）。</summary>
        FishingBack,

        /// <summary>退出钓鱼（左键点击）。</summary>
        ExitFishing,

        /// <summary>退出家园_按键P（左键点击）。</summary>
        ExitHomeKeyP,

        /// <summary>退出家园_确认（左键点击）。</summary>
        ExitHomeConfirm,

        /// <summary>好的（左键点击）。</summary>
        Ok,

        /// <summary>退出副本_按键P（按 P）。</summary>
        ExitDungeonKeyP,

        /// <summary>书本P_P（按 P）。</summary>
        BookP,

        /// <summary>角色阵亡点击复活（左键点击）。</summary>
        Revive,
    }

    /// <summary>模板命中后的执行动作。</summary>
    public enum SelfRescueActionKind
    {
        /// <summary>在命中中心左键点击（窗口内坐标）。</summary>
        ClickLeft,

        /// <summary>按下指定虚拟键。</summary>
        PressKey,
    }

    /// <summary>单个自救模板在当前帧的匹配结果（仅用于调试/日志，不向外暴露）。</summary>
    public sealed record SelfRescueTemplateResult(
        SelfRescueTemplateId Id,
        string DisplayName,
        string FileName,
        bool Available,
        bool Found,
        double BestScore,
        int CenterX,
        int CenterY,
        SelfRescueActionKind Action,
        ushort VirtualKey);
}