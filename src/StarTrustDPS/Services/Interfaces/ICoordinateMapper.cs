using System;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>
    /// 1920×1080 逻辑坐标 → 目标窗口物理坐标的坐标映射。
    /// 单独抽成服务，供不同业务模块共享同一套换算，避免各自重复写分辨率比例计算。
    /// </summary>
    public interface ICoordinateMapper
    {
        /// <summary>1080P 逻辑坐标换算为该窗口客户区物理坐标。</summary>
        (int Px, int Py) LogicalToClient(IntPtr hwnd, int logicalX, int logicalY);

        /// <summary>1080P 逻辑坐标换算为屏幕物理坐标（客户区原点 + 客户区内偏移），可直接喂给屏幕点击。</summary>
        (int ScreenX, int ScreenY) LogicalToScreen(IntPtr hwnd, int logicalX, int logicalY);
    }
}