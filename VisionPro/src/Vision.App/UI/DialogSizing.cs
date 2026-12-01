namespace VisionPro
{
    /// <summary>依實際螢幕工作區限制對話框尺寸，避免操作按鈕超出可見範圍。</summary>
    internal static class DialogSizing
    {
        /// <summary>工作區四周保留的邊距，容納標題列、框線及各版 Windows 工作列的高度差異。</summary>
        private const int Margin = 48;

        /// <summary>驗證用的工作區覆寫；非 null 時以此尺寸取代實際螢幕工作區，其餘流程相同。</summary>
        internal static Rectangle? WorkingAreaOverride { get; set; }

        /// <summary>若表單大於滑鼠所在螢幕的工作區，同步縮小初始及最小尺寸，並限制表單不得放大或被拖出工作區。</summary>
        internal static void FitToWorkingArea(Form form) => Fit(form, WorkingAreaOverride ?? Screen.FromPoint(Cursor.Position).WorkingArea);

        /// <summary>依指定工作區限制表單的初始、最小及最大尺寸；表單已在範圍內時只設定後續放大的上限。</summary>
        internal static void Fit(Form form, Rectangle workingArea)
        {
            ArgumentNullException.ThrowIfNull(form);
            var maximum = new Size(workingArea.Width - Margin, workingArea.Height - Margin);

            if(form.Width > maximum.Width || form.Height > maximum.Height)
            {
                form.MinimumSize = new Size(Math.Min(form.MinimumSize.Width, maximum.Width), Math.Min(form.MinimumSize.Height, maximum.Height));
                form.Size        = new Size(Math.Min(form.Width,             maximum.Width), Math.Min(form.Height,             maximum.Height));
            }
            Cap(form, workingArea);
            form.LocationChanged -= LocationChanged;
            form.LocationChanged += LocationChanged;
        }

        /// <summary>表單移動後以其所在螢幕的工作區重新設上限，使對話框被拖到較小螢幕時仍完整顯示。</summary>
        private static void LocationChanged(object? sender, EventArgs e)
        {
            if(sender is not Form form)
            {
                return;
            }
            Cap(form, WorkingAreaOverride ?? Screen.FromControl(form).WorkingArea);
        }

        /// <summary>將表單的最大尺寸設為工作區大小；表單或其最小尺寸目前超出工作區時一併縮小。</summary>
        internal static void Cap(Form form, Rectangle workingArea)
        {
            ArgumentNullException.ThrowIfNull(form);
            var limit = new Size(Math.Max(1, workingArea.Width), Math.Max(1, workingArea.Height));

            if(form.MinimumSize.Width > limit.Width || form.MinimumSize.Height > limit.Height)
            {
                form.MinimumSize = new Size(Math.Min(form.MinimumSize.Width, limit.Width), Math.Min(form.MinimumSize.Height, limit.Height));
            }
            form.MaximumSize = limit;

            if(form.Width > limit.Width || form.Height > limit.Height)
            {
                form.Size = new Size(Math.Min(form.Width, limit.Width), Math.Min(form.Height, limit.Height));
            }
        }
    }
}
