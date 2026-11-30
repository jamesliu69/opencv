namespace VisionPro;

internal sealed partial class MainForm
{
    /// <summary>提供當次離線模擬取像的實際連線狀態，釋放後不保留裝置參照。</summary>
    private SimulatorCameraDevice? _activeProductionCamera;

    /// <summary>只呈現該次檢測的工具結果，依執行紀錄的順序保留停用或未執行項目。</summary>
    private static void ShowWorkspaceSteps(ListBox steps, InspectionRecord? record)
    {
        steps.BeginUpdate();
        try
        {
            steps.Items.Clear();
            if (record is not null) steps.Items.AddRange(record.Tools);
            steps.Visible = steps.Items.Count != 0;
        }
        finally { steps.EndUpdate(); }
    }

    /// <summary>向鍵盤導覽及輔助技術提供每張工具卡的完整名稱與判定。</summary>
    private static void WorkspaceStep_Format(object? sender, ListControlConvertEventArgs e)
    {
        if (e.ListItem is ToolResult result) e.Value = $"{result.Name} · {result.Status}";
    }

    /// <summary>依深色背景提供判定與進度的可閱讀色彩，同時保留判定文字。</summary>
    private static (Color Fill, Color Text) WorkspaceStatusStyle(InspectionStatus status) => status switch
    {
        InspectionStatus.OK => (Color.FromArgb(44, 82, 68), Color.FromArgb(166, 241, 195)),
        InspectionStatus.NG or InspectionStatus.ERROR => (Color.FromArgb(111, 54, 65), Color.FromArgb(255, 182, 187)),
        InspectionStatus.TIMEOUT => (Color.FromArgb(94, 67, 41), Color.FromArgb(255, 204, 141)),
        _ => (Color.FromArgb(44, 58, 75), Color.FromArgb(210, 224, 237))
    };

    /// <summary>以兩行卡片顯示工具名及真實判定，保留 ListBox 原有鍵盤操作與焦點。</summary>
    private static void WorkspaceStep_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (sender is not ListBox steps || e.Index < 0 || steps.Items[e.Index] is not ToolResult result) return;
        var style = WorkspaceStatusStyle(result.Status);
        using var surface = new SolidBrush(steps.BackColor);
        using var card = new SolidBrush(style.Fill);
        var bounds = Rectangle.Inflate(e.Bounds, -3, -2);
        e.Graphics.FillRectangle(surface, e.Bounds);
        e.Graphics.FillRectangle(card, bounds);
        int height = bounds.Height / 2;
        var name = new Rectangle(bounds.X + 4, bounds.Y + 2, bounds.Width - 8, height);
        var status = new Rectangle(bounds.X + 4, bounds.Y + height, bounds.Width - 8, bounds.Height - height);
        const TextFormatFlags align = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(e.Graphics, result.Name, steps.Font, name, steps.ForeColor, align);
        TextRenderer.DrawText(e.Graphics, result.Status.ToString(), steps.Font, status, style.Text, align);
        if ((e.State & DrawItemState.Focus) != 0)
            ControlPaint.DrawFocusRectangle(e.Graphics, bounds, style.Text, style.Fill);
    }
}
