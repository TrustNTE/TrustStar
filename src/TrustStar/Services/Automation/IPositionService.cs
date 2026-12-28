using System;
using TrustStar.Models.Automation;

namespace TrustStar.Services.Automation
{
    /// <summary>
    /// 定位服务契约（DI 单例）。数据来自玩家状态抓包，发布 PositionChanged。
    /// 注意：事件可能来自抓包线程，订阅方操作 UI 需自行切回 UI 线程。
    /// </summary>
    public interface IPositionService
    {
        /// <summary>坐标更新。</summary>
        event Action<PositionSample>? PositionChanged;

        /// <summary>状态文本变化。</summary>
        event Action<string>? StatusChanged;

        /// <summary>抓包是否运行中。</summary>
        bool IsRunning { get; }

        /// <summary>本次会话已解码帧数。</summary>
        int FrameCount { get; }

        /// <summary>最近一条定位样本；尚未定位时为 null。</summary>
        PositionSample? Latest { get; }

        /// <summary>当前抓包网卡名；未启动时为 null。</summary>
        string? DeviceName { get; }

        /// <summary>当前定位来源说明。</summary>
        string ProfileText { get; }

        /// <summary>启动抓包；无可用网卡或启动失败时抛出异常。</summary>
        void Start();

        /// <summary>停止抓包。</summary>
        void Stop();

        /// <summary>获取抓包租约（所有者引用计数）。首个租约启动抓包，后续只计数。</summary>
        void Acquire(string owner);

        /// <summary>释放租约；最后一个租约释放时停止由本服务启动的抓包。</summary>
        void Release(string owner);
    }
}