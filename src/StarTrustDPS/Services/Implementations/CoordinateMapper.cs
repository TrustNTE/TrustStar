using StarTrustDPS.Services.Capture;
using StarTrustDPS.Services.Interfaces;
using System;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 坐标映射：把 1080P 逻辑坐标经 <see cref="IRenderContextManager"/> 换算成当前视口的客户区物理坐标，
    /// 需要点击时再叠加客户区屏幕原点得到屏幕物理坐标。
    /// </summary>
    public sealed class CoordinateMapper : ICoordinateMapper
    {
        private readonly IRenderContextManager _ctx;

        public CoordinateMapper(IRenderContextManager ctx)
        {
            _ctx = ctx;
        }

        public (int Px, int Py) LogicalToClient(IntPtr hwnd, int logicalX, int logicalY)
        {
            return _ctx.TranslatePointer(logicalX, logicalY);
        }

        public (int ScreenX, int ScreenY) LogicalToScreen(IntPtr hwnd, int logicalX, int logicalY)
        {
            var (px, py) = _ctx.TranslatePointer(logicalX, logicalY);
            var client = GameWindowGeometry.GetClientArea(hwnd);
            if (client.IsEmpty) return (px, py);
            return (client.Left + px, client.Top + py);
        }
    }
}