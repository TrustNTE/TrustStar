using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TrustStar.Helpers;
using TrustStar.Models;

namespace TrustStar.Controls
{
    /// <summary>玩家详细窗口的时间曲线图：秒伤折线 + 渐变面积 + 坐标轴 + 鼠标悬停提示。</summary>
    public sealed class DpsTimelineChart : FrameworkElement
    {
        public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
            nameof(Points), typeof(IReadOnlyList<DpsTimelinePoint>), typeof(DpsTimelineChart),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public IReadOnlyList<DpsTimelinePoint>? Points
        {
            get => (IReadOnlyList<DpsTimelinePoint>?)GetValue(PointsProperty);
            set => SetValue(PointsProperty, value);
        }

        public static readonly DependencyProperty UseChineseUnitsProperty = DependencyProperty.Register(
            nameof(UseChineseUnits), typeof(bool), typeof(DpsTimelineChart),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>是否使用中文伤害单位（万/亿）；关闭时保持 k/m 紧凑刻度。</summary>
        public bool UseChineseUnits
        {
            get => (bool)GetValue(UseChineseUnitsProperty);
            set => SetValue(UseChineseUnitsProperty, value);
        }

        private static readonly Brush GridBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x3A)));
        private static readonly Brush AxisTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x8B, 0x8B, 0xA0)));
        private static readonly Brush AccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x93)));
        private static readonly Brush AccentSoftBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0x5C, 0x93)));
        private static readonly Brush HoverLineBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0x5C, 0x93)));
        private static readonly Brush TooltipBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xF2, 0x16, 0x16, 0x20)));
        private static readonly Brush TooltipBorderBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x46, 0x36, 0x4E)));
        private static readonly Brush TextPrimaryBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF7)));
        private static readonly Brush TextSecondaryBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xBC)));

        private int _hoverIndex = -1;
        private Rect _lastPlot;

        public DpsTimelineChart()
        {
            SnapsToDevicePixels = true;
            Focusable = false;
        }

        private static T Freeze<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double width = ActualWidth;
            double height = ActualHeight;
            if (width < 80 || height < 60) return;

            var points = Points;
            if (points == null || points.Count == 0)
            {
                DrawEmpty(dc, width, height);
                return;
            }

            var plot = new Rect(58, 14, Math.Max(10, width - 58 - 18), Math.Max(10, height - 14 - 30));
            _lastPlot = plot;

            long maxValue = 0;
            foreach (var p in points)
                if (p.RealTimeDps > maxValue) maxValue = p.RealTimeDps;

            double step = NiceStep(Math.Max(1, maxValue / 4.0));
            double axisMax = step * 4;
            if (axisMax < 1) axisMax = 1;

            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var typeface = ResolveTypeface();

            // 横向网格与 Y 轴刻度
            for (int i = 0; i <= 4; i++)
            {
                double value = step * i;
                double y = plot.Bottom - value / axisMax * plot.Height;
                var pen = i == 0
                    ? new Pen(GridBrush, 1)
                    : new Pen(GridBrush, 1) { DashStyle = new DashStyle(new double[] { 3, 4 }, 0) };
                dc.DrawLine(pen, new Point(plot.Left, y), new Point(plot.Right, y));

                var label = MakeText(RankFormatter.FormatAxisValue(value, UseChineseUnits), 10.5, AxisTextBrush, typeface, dpi);
                dc.DrawText(label, new Point(plot.Left - label.Width - 10, y - label.Height / 2));
            }

            double firstSecond = points[0].Second;
            double lastSecond = points[^1].Second;
            double span = Math.Max(1, lastSecond - firstSecond);
            double X(double second) => plot.Left + (second - firstSecond) / span * plot.Width;
            double Y(double value) => plot.Bottom - Math.Min(axisMax, value) / axisMax * plot.Height;

            // X 轴时间标签
            int labelCount = 4;
            for (int i = 0; i < labelCount; i++)
            {
                double ratio = i / (double)(labelCount - 1);
                double second = firstSecond + span * ratio;
                var label = MakeText(FormatSecond(second), 10.5, AxisTextBrush, typeface, dpi);
                double cx = plot.Left + plot.Width * ratio;
                double lx = i == 0 ? plot.Left : (i == labelCount - 1 ? plot.Right - label.Width : cx - label.Width / 2);
                dc.DrawText(label, new Point(lx, plot.Bottom + 9));
            }

            // 渐变面积
            var area = new StreamGeometry();
            using (var ctx = area.Open())
            {
                ctx.BeginFigure(new Point(X(firstSecond), plot.Bottom), true, true);
                foreach (var p in points)
                    ctx.LineTo(new Point(X(p.Second), Y(p.RealTimeDps)), true, false);
                ctx.LineTo(new Point(X(lastSecond), plot.Bottom), true, false);
            }
            area.Freeze();
            var areaBrush = new LinearGradientBrush(
                Color.FromArgb(96, 0xFF, 0x5C, 0x93),
                Color.FromArgb(4, 0xFF, 0x5C, 0x93),
                new Point(0, 0), new Point(0, 1));
            areaBrush.Freeze();
            dc.DrawGeometry(areaBrush, null, area);

            // 折线
            if (points.Count >= 2)
            {
                var line = new StreamGeometry();
                using (var ctx = line.Open())
                {
                    ctx.BeginFigure(new Point(X(points[0].Second), Y(points[0].RealTimeDps)), false, false);
                    for (int i = 1; i < points.Count; i++)
                        ctx.LineTo(new Point(X(points[i].Second), Y(points[i].RealTimeDps)), true, false);
                }
                line.Freeze();
                var linePen = new Pen(AccentBrush, 2)
                {
                    LineJoin = PenLineJoin.Round,
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                linePen.Freeze();
                dc.DrawGeometry(null, linePen, line);
            }

            // 最新点高亮
            var lastPoint = points[^1];
            var lastPt = new Point(X(lastPoint.Second), Y(lastPoint.RealTimeDps));
            dc.DrawEllipse(AccentSoftBrush, null, lastPt, 7, 7);
            dc.DrawEllipse(AccentBrush, null, lastPt, 3.5, 3.5);

            // 鼠标悬停十字线与提示框
            if (_hoverIndex >= 0 && _hoverIndex < points.Count)
            {
                var hp = points[_hoverIndex];
                var pt = new Point(X(hp.Second), Y(hp.RealTimeDps));
                var hoverPen = new Pen(HoverLineBrush, 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) };
                hoverPen.Freeze();
                dc.DrawLine(hoverPen, new Point(pt.X, plot.Top), new Point(pt.X, plot.Bottom));
                dc.DrawEllipse(TooltipBgBrush, new Pen(AccentBrush, 1.5), pt, 4.5, 4.5);

                string tip = $"时间 {FormatSecond(hp.Second)}   ·   秒伤 {RankFormatter.FormatRate(hp.RealTimeDps, UseChineseUnits)}";
                var text = MakeText(tip, 11.5, TextPrimaryBrush, typeface, dpi);
                double boxW = text.Width + 18;
                double boxH = text.Height + 10;
                double boxX = Math.Min(plot.Right - boxW, Math.Max(plot.Left, pt.X - boxW / 2));
                double boxY = Math.Max(2, pt.Y - boxH - 10);
                var rect = new Rect(boxX, boxY, boxW, boxH);
                dc.DrawRoundedRectangle(TooltipBgBrush, new Pen(TooltipBorderBrush, 1), rect, 6, 6);
                dc.DrawText(text, new Point(boxX + 9, boxY + 5));
            }
        }

        private void DrawEmpty(DrawingContext dc, double width, double height)
        {
            var typeface = ResolveTypeface();
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var text = MakeText("暂无时间曲线数据，开始抓包后会自动记录", 12.5, TextSecondaryBrush, typeface, dpi);
            dc.DrawText(text, new Point((width - text.Width) / 2, (height - text.Height) / 2));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var points = Points;
            if (points == null || points.Count == 0 || _lastPlot.Width <= 0)
            {
                if (_hoverIndex != -1) { _hoverIndex = -1; InvalidateVisual(); }
                return;
            }

            var pos = e.GetPosition(this);
            if (pos.X < _lastPlot.Left || pos.X > _lastPlot.Right || pos.Y < _lastPlot.Top || pos.Y > _lastPlot.Bottom)
            {
                if (_hoverIndex != -1) { _hoverIndex = -1; InvalidateVisual(); }
                return;
            }

            double ratio = Math.Clamp((pos.X - _lastPlot.Left) / _lastPlot.Width, 0, 1);
            double first = points[0].Second;
            double last = points[^1].Second;
            double target = first + (last - first) * ratio;
            int best = 0;
            double bestDist = double.MaxValue;
            for (int i = 0; i < points.Count; i++)
            {
                double d = Math.Abs(points[i].Second - target);
                if (d < bestDist) { bestDist = d; best = i; }
            }
            if (best != _hoverIndex)
            {
                _hoverIndex = best;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex != -1)
            {
                _hoverIndex = -1;
                InvalidateVisual();
            }
        }

        private Typeface ResolveTypeface()
        {
            var family = TryFindResource("AppFontRegular") as FontFamily ?? new FontFamily("Segoe UI");
            return new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        }

        private static FormattedText MakeText(string text, double size, Brush brush, Typeface typeface, double pixelsPerDip)
        {
            return new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size, brush, pixelsPerDip);
        }

        private static string FormatSecond(double second)
        {
            int total = (int)Math.Round(Math.Max(0, second));
            return $"{total / 60}:{total % 60:00}";
        }

        private static double NiceStep(double raw)
        {
            if (raw <= 0) return 1;
            double magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double normalized = raw / magnitude;
            double nice = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 2.5 ? 2.5 : normalized <= 5 ? 5 : 10;
            return nice * magnitude;
        }
    }
}