using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using StarTrustDPS.Helpers;
using StarTrustDPS.Models.DungeonMonitor;

namespace StarTrustDPS.ViewModels.DungeonMonitor
{
    /// <summary>
    /// 队友列表遮罩的 ViewModel：1~50 人自适应列数（不越出屏幕），只显示玩家名与告警 Buff 名。
    /// 名字配色：默认色（设置页可改，默认白色）/ 告警色（默认红色），告警出现时名字变告警色。
    /// </summary>
    public sealed partial class DungeonMonitorTeamOverlayViewModel : ObservableObject
    {
        /// <summary>每列固定宽度（与遮罩视图里 WrapPanel 的 ItemWidth 保持一致）。</summary>
        public const double ColumnWidthDip = DungeonMonitorOverlayLayout.TeamColumnWidthDip;

        public ObservableCollection<TeamMonitorRowViewModel> Rows { get; } = new();

        [ObservableProperty] private int _columnCount = 1;
        [ObservableProperty] private double _panelWidth = DungeonMonitorOverlayLayout.ComputeTeamPanelWidthDip(0);
        [ObservableProperty] private string _headerText = "队友 · 0 人";
        [ObservableProperty] private bool _isPreview;

        public Brush NormalNameBrush { get; private set; } = Brushes.White;
        public Brush AlertNameBrush { get; private set; } = new SolidColorBrush(Color.FromRgb(0xFF, 0x52, 0x52));

        /// <summary>应用设置页配色（#RRGGBB）：默认名字色、告警名字色；已存在的行立即换色。</summary>
        public void ApplyColors(string? normalHex, string? alertHex)
        {
            NormalNameBrush = HexColor.ToBrush(normalHex, Colors.White);
            AlertNameBrush = HexColor.ToBrush(alertHex, Color.FromRgb(0xFF, 0x52, 0x52));
            foreach (var row in Rows) row.ApplyBrushes(NormalNameBrush, AlertNameBrush);
        }

        public void Update(DungeonMonitorSnapshot snapshot, bool isPreview)
        {
            IsPreview = isPreview;
            IReadOnlyList<TeamMonitorRowData> rows = snapshot.TeamRows;

            bool sameRows = rows.Count == Rows.Count;
            if (sameRows)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    if (Rows[i].Uid != rows[i].Uid)
                    {
                        sameRows = false;
                        break;
                    }
                }
            }

            if (!sameRows)
            {
                Rows.Clear();
                foreach (var row in rows) Rows.Add(new TeamMonitorRowViewModel(row, NormalNameBrush, AlertNameBrush));
            }
            else
            {
                for (int i = 0; i < rows.Count; i++) Rows[i].Apply(rows[i], NormalNameBrush, AlertNameBrush);
            }

            int count = Rows.Count;
            int columns = DungeonMonitorOverlayLayout.ComputeTeamColumns(count);
            if (ColumnCount != columns) ColumnCount = columns;
            double width = DungeonMonitorOverlayLayout.ComputeTeamPanelWidthDip(count);
            if (Math.Abs(PanelWidth - width) > 0.01) PanelWidth = width;
            string header = $"队友 · {count} 人";
            if (HeaderText != header) HeaderText = header;
        }

        public void Clear()
        {
            Rows.Clear();
            ColumnCount = 1;
            PanelWidth = DungeonMonitorOverlayLayout.ComputeTeamPanelWidthDip(0);
            HeaderText = "队友 · 0 人";
            IsPreview = false;
        }
    }
}