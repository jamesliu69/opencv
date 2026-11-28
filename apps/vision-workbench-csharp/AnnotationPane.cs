using System.Drawing.Drawing2D;

namespace VisionWorkbench;

/// <summary>提供空白或檔案畫布、七種標註工具、復原重做與原尺寸 PNG 匯出。</summary>
internal sealed class AnnotationPane : UserControl, IWorkbenchActivity
{
    /// <summary>目前文件與其所有標註歷程由分頁獨占。</summary>
    private ImageAnnotationDocument? _document;
    /// <summary>工具列與數值欄位描述下一次新標註的樣式。</summary>
    private readonly FlowLayoutPanel _form = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    /// <summary>選取下一次繪圖工具；切換會取消草稿。</summary>
    private readonly ComboBox _tool = new() { Width = 290, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "標註工具" };
    /// <summary>新圖形的線寬及文字的八倍像素字級。</summary>
    private readonly NumericUpDown _width = new() { Minimum = 1, Maximum = 100, Value = 3, Width = 85, AccessibleName = "線寬／字級" };
    /// <summary>建立新黑色畫布時使用的像素寬度。</summary>
    private readonly NumericUpDown _blankWidth = new() { Minimum = 1, Maximum = 16384, Value = 1280, Width = 95, AccessibleName = "空白影像寬度" };
    /// <summary>建立新黑色畫布時使用的像素高度。</summary>
    private readonly NumericUpDown _blankHeight = new() { Minimum = 1, Maximum = 16384, Value = 720, Width = 95, AccessibleName = "空白影像高度" };
    /// <summary>決定新矩形、橢圓或多邊形是否填滿。</summary>
    private readonly CheckBox _fill = new() { Text = "填滿", AutoSize = true, AccessibleName = "填滿形狀" };
    /// <summary>以背景色保存並顯示下一次標註的顏色。</summary>
    private readonly Panel _swatch = new() { Size = new Size(27, 27), BackColor = Color.FromArgb(225, 74, 67), BorderStyle = BorderStyle.FixedSingle };
    /// <summary>結果預覽持有重繪後的副本，滑鼠事件還原成原圖像素座標。</summary>
    private readonly ImageView _preview = new() { Dock = DockStyle.Fill, Cursor = Cursors.Cross, AccessibleName = "影像標註畫布" };
    /// <summary>顯示載入檔名或空白畫布尺寸。</summary>
    private readonly Label _source = new() { AutoSize = true, MaximumSize = new Size(290, 0), Text = "尚未開啟影像" };
    /// <summary>顯示載入、儲存結果及可讀的錯誤訊息。</summary>
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(290, 0), Text = "開啟 PNG／JPEG，或建立黑色空白影像。" };
    /// <summary>依文件及多邊形草稿內容啟用操作。</summary>
    private readonly Button _undo;
    /// <summary>目前歷程後仍有保留狀態才可重做。</summary>
    private readonly Button _redo;
    /// <summary>僅在目前有標註時允許清除。</summary>
    private readonly Button _clear;
    /// <summary>已有檔案或空白文件時允許另存 PNG。</summary>
    private readonly Button _save;
    /// <summary>有可量測的標註時將原圖和圖形送至幾何分頁。</summary>
    private readonly Button _sendGeometry;
    /// <summary>至少有三個已點選頂點才允許提交多邊形。</summary>
    private readonly Button _finishPolygon;
    /// <summary>拖曳路徑與多邊形頂點在提交前不寫進文件。</summary>
    private Point? _dragStart;
    /// <summary>保留手繪路徑，或兩點圖形的起點及終點。</summary>
    private readonly List<Point> _dragPoints = [];
    /// <summary>僅保留已點選的多邊形頂點，完成時排除游標尾點。</summary>
    private readonly List<Point> _polygonPoints = [];
    /// <summary>即時預覽多邊形最後一段的游標位置。</summary>
    private Point? _polygonCursor;
    /// <summary>由預覽 Paint 事件疊加的尚未提交圖形。</summary>
    private ImageAnnotation? _draft;
    /// <summary>開始繪製時擷取樣式，避免工具列變動改寫已開始的草稿。</summary>
    private ImageAnnotationTool _activeTool;
    /// <summary>目前草稿起始時的顏色。</summary>
    private Color _activeColor;
    /// <summary>目前草稿起始時的線寬。</summary>
    private int _activeWidth;
    /// <summary>目前草稿起始時的形狀填滿設定。</summary>
    private bool _activeFill;
    /// <summary>讀取及匯出期間鎖住文件，供主視窗關閉檢查。</summary>
    internal bool IsBusy { get; private set; }
    /// <summary>讓主視窗在讀取或儲存期間延後關閉。</summary>
    bool IWorkbenchActivity.IsBusy => IsBusy;
    /// <summary>用目前文件的快照觸發跨分頁轉入。</summary>
    internal event Action<ImageAnnotationDocument, GeoShape[], int>? GeometryRequested;

    /// <summary>建立原生 WinForms 工具列與原圖座標的即時草稿互動。</summary>
    internal AnnotationPane()
    {
        Dock = DockStyle.Fill; Padding = new Padding(12);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 325));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(_form, 0, 0); layout.Controls.Add(_preview, 1, 0); Controls.Add(layout);
        _form.Controls.Add(new Label { Text = "影像標註", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 3, 3, 12) });
        AddButton(AddRow(), "開啟圖片", async (_, _) => await OpenImageAsync());
        _form.Controls.Add(_source);
        var dimensions = AddRow();
        dimensions.Controls.Add(new Label { Text = "寬 px", AutoSize = true }); dimensions.Controls.Add(_blankWidth);
        dimensions.Controls.Add(new Label { Text = "高 px", AutoSize = true }); dimensions.Controls.Add(_blankHeight);
        AddButton(AddRow(), "建立空白影像", async (_, _) => await NewBlankAsync());
        _form.Controls.Add(new Label { Text = "工具", AutoSize = true, Margin = new Padding(3, 10, 3, 3) });
        _tool.Items.AddRange(["手繪線", "直線", "箭頭", "矩形", "橢圓", "多邊形", "文字"]);
        _tool.SelectedIndex = 0; _form.Controls.Add(_tool);
        var style = AddRow();
        style.Controls.Add(new Label { Text = "線寬／字級", AutoSize = true }); style.Controls.Add(_width); style.Controls.Add(_fill);
        var color = AddRow(); color.Controls.Add(_swatch);
        AddButton(color, "選擇顏色", (_, _) => ChooseColor());
        _finishPolygon = AddButton(AddRow(), "完成多邊形", (_, _) => FinishPolygon());
        var history = AddRow();
        _undo = AddButton(history, "復原", (_, _) => { ResetDraft(); _document?.Undo(); RefreshDocument(); });
        _redo = AddButton(history, "重做", (_, _) => { ResetDraft(); _document?.Redo(); RefreshDocument(); });
        _clear = AddButton(history, "清除", (_, _) => { ResetDraft(); _document?.Clear(); RefreshDocument(); });
        var outputs = AddRow();
        _save = AddButton(outputs, "另存標註 PNG", async (_, _) => await SavePngAsync());
        _sendGeometry = AddButton(outputs, "送至幾何運算", (_, _) => SendGeometry());
        _form.Controls.Add(new Label { Text = "拖曳繪製；多邊形逐點按下，按右鍵或「完成多邊形」結束。\n文字可輸入繁體中文及換行；字級為線寬 × 8 px。", AutoSize = true, MaximumSize = new Size(290, 0), Margin = new Padding(3, 8, 3, 12) });
        _form.Controls.Add(_status);
        _tool.SelectedIndexChanged += (_, _) => { ResetDraft(); UpdateButtons(); };
        _preview.MouseDown += StartDrawing; _preview.MouseMove += MoveDrawing; _preview.MouseUp += FinishDrawing;
        _preview.Paint += PaintDraft;
        UpdateButtons();
    }

    /// <summary>轉換目前可量測的標註並交由主視窗切換分頁。</summary>
    private void SendGeometry()
    {
        if (_document is not ImageAnnotationDocument document || GeometryRequested is null)
        {
            return;
        }

        var (shapes, skipped) = GeometryAnnotations.Convert(document.Annotations);
        if (shapes.Length == 0)
        {
            _status.Text = "目前沒有可量測的有效圖形。";
            return;
        }

        GeometryRequested.Invoke(document, shapes, skipped);
    }

    /// <summary>建立左側可換行的工具列。</summary>
    private FlowLayoutPanel AddRow()
    {
        var row = new FlowLayoutPanel { Width = 300, AutoSize = true, WrapContents = true, Margin = new Padding(0, 4, 0, 6) };
        _form.Controls.Add(row); return row;
    }

    /// <summary>建立具輔助名稱的原生按鈕並接上操作。</summary>
    private static Button AddButton(FlowLayoutPanel row, string text, EventHandler click)
    {
        var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(82, 29), AccessibleName = text };
        button.Click += click; row.Controls.Add(button); return button;
    }

    /// <summary>完成解碼後才替換目前標註文件。</summary>
    private async Task OpenImageAsync()
    {
        using var dialog = new OpenFileDialog { Filter = "PNG／JPEG 影像|*.png;*.jpg;*.jpeg", Title = "開啟標註圖片" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string path = dialog.FileName;
        await LoadDocumentAsync(() => { using var image = ImageFiles.Open(path); return new ImageAnnotationDocument(image, path); });
    }

    /// <summary>配置前驗證總像素，再建立黑色空白標註文件。</summary>
    private async Task NewBlankAsync()
    {
        int width = (int)_blankWidth.Value, height = (int)_blankHeight.Value;
        await LoadDocumentAsync(() => { using var image = ImageAnnotationDocument.CreateBlank(width, height); return new ImageAnnotationDocument(image); });
    }

    /// <summary>在背景建立新文件，取消、失敗或控制項已關閉時釋放暫存文件。</summary>
    private async Task LoadDocumentAsync(Func<ImageAnnotationDocument> load)
    {
        ImageAnnotationDocument? loaded = null;
        try
        {
            await ExecuteAsync(() => loaded = load(), "正在建立標註文件…", "已載入影像；可開始標註。", () =>
            {
                if (loaded is null) return;
                using Bitmap image = loaded.Render();
                _preview.SetImage(image);
                _document?.Dispose(); _document = loaded; loaded = null;
                ResetDraft();
                _source.Text = _document.SourcePath is string path ? Path.GetFileName(path) : $"空白影像 {_document.Original.Width} × {_document.Original.Height} px";
            });
        }
        finally { loaded?.Dispose(); }
    }

    /// <summary>忙碌期間鎖住文件，將背景錯誤回報到本頁狀態。</summary>
    private async Task ExecuteAsync(Action work, string running, string success, Action? completed = null)
    {
        if (IsBusy || IsDisposed) return;
        IsBusy = true; _status.Text = running; UpdateButtons();
        try
        {
            await Task.Run(work);
            if (IsDisposed) return;
            completed?.Invoke(); _status.Text = success;
        }
        catch (Exception exception) { if (!IsDisposed) _status.Text = exception.Message; }
        finally
        {
            IsBusy = false;
            if (IsDisposed) { _document?.Dispose(); _document = null; } else UpdateButtons();
        }
    }

    /// <summary>由系統色彩對話框更新下一次標註的顏色。</summary>
    private void ChooseColor()
    {
        using var dialog = new ColorDialog { Color = _swatch.BackColor, FullOpen = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) _swatch.BackColor = dialog.Color;
    }

    /// <summary>依目前工具開始拖曳、加入多邊形頂點，或在點選位置輸入文字。</summary>
    private void StartDrawing(object? sender, MouseEventArgs e)
    {
        if (IsBusy || _document is null) return;
        if (e.Button == MouseButtons.Right) { FinishPolygon(); return; }
        if (e.Button != MouseButtons.Left || _preview.ImagePoint(e.Location) is not Point point) return;
        var tool = (ImageAnnotationTool)_tool.SelectedIndex;
        if (tool != ImageAnnotationTool.Polygon || _polygonPoints.Count == 0) CaptureStyle(tool);
        if (tool == ImageAnnotationTool.Text)
        {
            string? text = AskText();
            if (!string.IsNullOrEmpty(text)) { _document.Add(MakeAnnotation([point], text)); RefreshDocument(); }
            return;
        }
        if (tool == ImageAnnotationTool.Polygon)
        {
            _polygonPoints.Add(point); _polygonCursor = point; UpdatePolygonDraft(); UpdateButtons(); return;
        }
        _dragStart = point; _dragPoints.Clear(); _dragPoints.Add(point);
        if (tool != ImageAnnotationTool.Freehand) _dragPoints.Add(point);
        _draft = MakeAnnotation(_dragPoints); _preview.Capture = true; _preview.Invalidate();
    }

    /// <summary>複製目前顏色、線寬與填滿設定，草稿後續不再讀取工具列。</summary>
    private void CaptureStyle(ImageAnnotationTool tool)
    {
        _activeTool = tool; _activeColor = _swatch.BackColor; _activeWidth = (int)_width.Value; _activeFill = _fill.Checked;
    }

    /// <summary>以擷取的樣式建立不會共用可變座標的草稿或正式標註。</summary>
    private ImageAnnotation MakeAnnotation(IEnumerable<Point> points, string text = "") =>
        new(_activeTool, points, _activeColor, _activeWidth, _activeFill, text);

    /// <summary>游標超出影像時限制在邊界，更新拖曳形狀或多邊形尾端預覽。</summary>
    private void MoveDrawing(object? sender, MouseEventArgs e)
    {
        if (IsBusy || _document is null || _preview.ImagePoint(e.Location, true) is not Point point) return;
        if (_polygonPoints.Count > 0) { _polygonCursor = point; UpdatePolygonDraft(); return; }
        if (_dragStart is null) return;
        if (_activeTool == ImageAnnotationTool.Freehand)
        {
            if (_dragPoints[^1] != point) _dragPoints.Add(point);
        }
        else _dragPoints[1] = point;
        _draft = MakeAnnotation(_dragPoints); _preview.Invalidate();
    }

    /// <summary>每次拖曳只提交一次圖形，放開時納入最後位置。</summary>
    private void FinishDrawing(object? sender, MouseEventArgs e)
    {
        if (IsBusy || e.Button != MouseButtons.Left || _document is null || _dragStart is null) return;
        MoveDrawing(sender, e);
        if (_draft is not null) _document.Add(_draft);
        ResetDraft(); RefreshDocument();
    }

    /// <summary>以已點選頂點及目前游標顯示填滿或開放的多邊形草稿。</summary>
    private void UpdatePolygonDraft()
    {
        var points = new List<Point>(_polygonPoints);
        if (_polygonCursor is Point cursor && points[^1] != cursor) points.Add(cursor);
        _draft = MakeAnnotation(points); _preview.Invalidate();
    }

    /// <summary>至少三個頂點才能完成；草稿游標不會成為額外頂點。</summary>
    private void FinishPolygon()
    {
        if (IsBusy || _document is null || _polygonPoints.Count < 3) return;
        _document.Add(MakeAnnotation(_polygonPoints)); ResetDraft(); RefreshDocument();
    }

    /// <summary>切換工具、文件或歷程時捨棄尚未提交的草稿。</summary>
    private void ResetDraft()
    {
        _dragStart = null; _dragPoints.Clear(); _polygonPoints.Clear(); _polygonCursor = null; _draft = null;
        _preview.Capture = false; _preview.Invalidate();
    }

    /// <summary>完成標註後由原圖重繪，維持預覽與 PNG 匯出的相同內容。</summary>
    private void RefreshDocument()
    {
        if (_document is not null) { using Bitmap image = _document.Render(); _preview.SetImage(image); }
        UpdateButtons();
    }

    /// <summary>在既有預覽上以原圖比例疊上草稿，不修改文件或建立整張像素副本。</summary>
    private void PaintDraft(object? sender, PaintEventArgs e)
    {
        if (_draft is null || _document is null) return;
        Rectangle bounds = _preview.ImageRectangle(new Rectangle(Point.Empty, _document.Original.Size));
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        GraphicsState state = e.Graphics.Save();
        try
        {
            e.Graphics.SetClip(bounds);
            e.Graphics.TranslateTransform(bounds.Left, bounds.Top);
            e.Graphics.ScaleTransform(bounds.Width / (float)_document.Original.Width, bounds.Height / (float)_document.Original.Height);
            ImageAnnotationDrawing.Draw(e.Graphics, _draft, draft: true, openPolygon: _polygonPoints.Count > 0);
        }
        finally { e.Graphics.Restore(state); }
    }

    /// <summary>顯示支援繁體中文與換行的原生文字輸入視窗。</summary>
    private string? AskText()
    {
        using var dialog = new Form { Text = "文字標註", Size = new Size(430, 250), StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false };
        var text = new TextBox { Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, AccessibleName = "標註文字" };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        var ok = new Button { Text = "確定", DialogResult = DialogResult.OK, AutoSize = true };
        buttons.Controls.Add(cancel); buttons.Controls.Add(ok); dialog.Controls.Add(text); dialog.Controls.Add(buttons);
        dialog.CancelButton = cancel;
        dialog.Shown += (_, _) => text.Focus();
        return dialog.ShowDialog(this) == DialogResult.OK ? text.Text : null;
    }

    /// <summary>原圖尺寸重繪後僅允許 PNG，並由共用儲存入口保護來源。</summary>
    private async Task SavePngAsync()
    {
        if (_document is not ImageAnnotationDocument document) return;
        using var dialog = new SaveFileDialog { Filter = "PNG 影像|*.png", FileName = "標註.png", DefaultExt = "png" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string path = dialog.FileName;
        await ExecuteAsync(() =>
        {
            if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("標註結果須另存為 PNG。");
            using Bitmap image = document.Render();
            ImageFiles.Save(image, path, document.SourcePath is string source ? [source] : []);
        }, "正在另存標註…", $"已儲存 {Path.GetFileName(path)}。");
    }

    /// <summary>按文件歷程及多邊形頂點數啟用操作，背景工作期間停止繪製。</summary>
    private void UpdateButtons()
    {
        _form.Enabled = !IsBusy; _preview.Enabled = !IsBusy;
        _undo.Enabled = _document?.CanUndo == true; _redo.Enabled = _document?.CanRedo == true;
        _clear.Enabled = _document?.Annotations.Count > 0; _save.Enabled = _document is not null;
        _sendGeometry.Enabled = _document?.Annotations.Any(item => GeometryAnnotations.Kind(item.Tool).HasValue) == true;
        _finishPolygon.Enabled = _polygonPoints.Count >= 3;
    }

    /// <summary>關閉時釋放原圖；背景工作仍在使用文件時延至工作完成。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsBusy) { _document?.Dispose(); _document = null; }
        base.Dispose(disposing);
    }
}
