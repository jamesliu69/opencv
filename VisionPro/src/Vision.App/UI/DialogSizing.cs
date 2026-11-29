namespace VisionPro;

/// <summary>將對話框尺寸限制在螢幕工作區內，避免最小支援解析度（1366 × 768）下操作按鈕被遮蔽。</summary>
internal static class DialogSizing
{
    /// <summary>工作區四周保留的邊距，容納標題列、框線及各版 Windows 工作列的高度差異。</summary>
    private const int Margin = 48;

    /// <summary>驗證用的工作區覆寫；非 null 時 FitToWorkingArea 以此尺寸取代實際螢幕工作區，其餘流程相同。</summary>
    internal static Rectangle? WorkingAreaOverride { get; set; }

    /// <summary>若表單大於滑鼠所在螢幕的工作區，同步縮小初始及最小尺寸，使表單仍可完整顯示。</summary>
    internal static void FitToWorkingArea(Form form) =>
        Fit(form, WorkingAreaOverride ?? Screen.FromPoint(Cursor.Position).WorkingArea);

    /// <summary>依指定工作區限制表單的初始及最小尺寸；表單已在範圍內時不做任何變更。</summary>
    internal static void Fit(Form form, Rectangle workingArea)
    {
        ArgumentNullException.ThrowIfNull(form);
        var maximum = new Size(workingArea.Width - Margin, workingArea.Height - Margin);
        if (form.Width <= maximum.Width && form.Height <= maximum.Height) return;
        form.MinimumSize = new Size(Math.Min(form.MinimumSize.Width, maximum.Width),
            Math.Min(form.MinimumSize.Height, maximum.Height));
        form.Size = new Size(Math.Min(form.Width, maximum.Width), Math.Min(form.Height, maximum.Height));
    }
}
