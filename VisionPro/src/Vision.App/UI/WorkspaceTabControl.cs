namespace VisionPro;

/// <summary>描繪深色分頁外框，頁籤選取、鍵盤及子頁切換沿用 WinForms。</summary>
internal sealed class WorkspaceTabControl : TabControl
{
    public WorkspaceTabControl() =>
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);

    /// <summary>統一整條分頁背景與頁籤狀態，使用原生頁籤量測位置。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        var foreground = Color.FromArgb(229, 236, 243);
        var selected = Color.FromArgb(48, 76, 104);
        var surface = Color.FromArgb(35, 47, 61);
        e.Graphics.Clear(surface);
        using var selection = new SolidBrush(selected);
        for (int index = 0; index < TabCount; index++)
        {
            var bounds = GetTabRect(index);
            if (index == SelectedIndex) e.Graphics.FillRectangle(selection, bounds);
            TextRenderer.DrawText(e.Graphics, TabPages[index].Text, Font, bounds, foreground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (Focused && ShowFocusCues && index == SelectedIndex)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -2, -2), foreground, selected);
        }
    }

    /// <summary>切換頁籤後立即重繪選取外觀。</summary>
    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        Invalidate();
    }
}
