using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;

namespace VisionWorkbench;

/// <summary>以原圖座標編輯幾何圖形、量測 A/B 關係並輸出保留孔洞的布林疊圖。</summary>
internal sealed class GeometryPane : UserControl, IWorkbenchActivity
{
    /// <summary>保存已完成且由本頁排序及選取的幾何定義。</summary>
    private readonly List<GeoShape> _shapes = [];
    /// <summary>集中放置可捲動的工具及參數，忙碌期間停止修改。</summary>
    private readonly FlowLayoutPanel _form = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Name = "GeometryControls" };
    /// <summary>持有底圖副本並將滑鼠位置映射回原圖座標。</summary>
    private readonly ImageView _preview = new() { Dock = DockStyle.Fill, Cursor = Cursors.Cross, TabStop = true, Name = "GeometryCanvas", AccessibleName = "幾何圖形畫布" };
    /// <summary>選取模式或下一次繪製的幾何種類。</summary>
    private readonly ComboBox _tool = new() { Width = 294, DropDownStyle = ComboBoxStyle.DropDownList, Name = "GeometryTool", AccessibleName = "幾何工具" };
    /// <summary>顯示全部圖形並保留單一編輯目標。</summary>
    private readonly ListBox _list = new() { Width = 294, Height = 95, IntegralHeight = false, Name = "GeometryShapes", AccessibleName = "幾何圖形清單" };
    /// <summary>指定雙圖量測及布林運算的第一個圖形。</summary>
    private readonly ComboBox _a = new() { Width = 108, DropDownWidth = 170, DropDownStyle = ComboBoxStyle.DropDownList, Name = "GeometryShapeA", AccessibleName = "圖形 A" };
    /// <summary>指定雙圖量測及布林運算的第二個圖形。</summary>
    private readonly ComboBox _b = new() { Width = 108, DropDownWidth = 170, DropDownStyle = ComboBoxStyle.DropDownList, Name = "GeometryShapeB", AccessibleName = "圖形 B" };
    /// <summary>以原圖像素顯示及修改目前圖形的定義點。</summary>
    private readonly TextBox _coordinates = new() { Width = 294, Height = 52, Multiline = true, ScrollBars = ScrollBars.Vertical, Name = "GeometryCoordinates", AccessibleName = "幾何座標 px" };
    /// <summary>選擇交集、聯集或有方向的 A 減 B。</summary>
    private readonly ComboBox _operation = new() { Width = 170, DropDownStyle = ComboBoxStyle.DropDownList, Name = "GeometryOperation", AccessibleName = "布林運算" };
    /// <summary>留空時僅顯示像素，輸入正值後換算毫米。</summary>
    private readonly TextBox _scale = new() { Width = 92, Name = "GeometryPixelsPerMm", AccessibleName = "每毫米像素 px/mm" };
    /// <summary>新建空白畫布的像素寬度。</summary>
    private readonly NumericUpDown _blankWidth = new() { Minimum = 1, Maximum = 16384, Value = 1280, Width = 83, Name = "GeometryCanvasWidth", AccessibleName = "幾何畫布寬度 px" };
    /// <summary>新建空白畫布的像素高度。</summary>
    private readonly NumericUpDown _blankHeight = new() { Minimum = 1, Maximum = 16384, Value = 720, Width = 83, Name = "GeometryCanvasHeight", AccessibleName = "幾何畫布高度 px" };
    /// <summary>依工具說明滑鼠操作與定義點的順序。</summary>
    private readonly Label _help = new() { AutoSize = true, MaximumSize = new Size(294, 0), Margin = new Padding(3, 5, 3, 5) };
    /// <summary>顯示完整底圖尺寸，檔名過長時換行。</summary>
    private readonly Label _source = new() { AutoSize = true, MaximumSize = new Size(294, 0), Margin = new Padding(3, 3, 3, 6) };
    /// <summary>顯示載入、量測、輸出及驗證錯誤。</summary>
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, Padding = new Padding(4, 6, 4, 0), Name = "GeometryStatus", AccessibleName = "幾何操作狀態" };
    /// <summary>顯示目前選取、A/B 及布林結果的像素與毫米數值。</summary>
    private readonly DataGridView _results = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = SystemColors.Window, Name = "GeometryResults", AccessibleName = "幾何量測結果" };
    /// <summary>多邊形至少有三點時才可完成。</summary>
    private readonly Button _finish;
    /// <summary>僅有選取圖形時可刪除。</summary>
    private readonly Button _delete;
    /// <summary>兩個不同且封閉的圖形才能執行布林運算。</summary>
    private readonly Button _calculate;
    /// <summary>拖曳圖形起點，不與多邊形草稿共用。</summary>
    private GeoPoint? _dragStart;
    /// <summary>草稿終點或多邊形的游標預覽位置。</summary>
    private GeoPoint? _cursor;
    /// <summary>多邊形逐次點下的頂點，完成前不寫入清單。</summary>
    private readonly List<GeoPoint> _polygon = [];
    /// <summary>快取目前 A/B 的比較結果供量測、交點及 CSV 使用。</summary>
    private GeoPairMetrics? _pair;
    /// <summary>僅保存最後一次明確計算且仍符合目前 A/B 的布林區域。</summary>
    private GeoRegion? _region;
    /// <summary>保存同一次運算的 A/B 交集面積，聯集及差集也能查看實際重疊量。</summary>
    private double? _overlapArea;
    /// <summary>記錄區域建立時的運算名稱，選單切換會清除舊結果。</summary>
    private string? _regionTitle;
    /// <summary>保護載入底圖的完整路徑，避免輸出覆寫來源。</summary>
    private string? _sourcePath;
    /// <summary>重建選單時暫停選取事件，避免中途量測不完整狀態。</summary>
    private bool _updating;
    /// <summary>讓主視窗在背景載入、運算或寫檔時延後關閉。</summary>
    public bool IsBusy { get; private set; }
    /// <summary>讓匯入呼叫端在替換已有幾何圖形前提示使用者。</summary>
    internal bool HasShapes => _shapes.Count > 0;

    /// <summary>建立預設可繪圖的空白畫布、原生工具與可捲動的量測表。</summary>
    internal GeometryPane()
    {
        Dock = DockStyle.Fill; Padding = new Padding(8); Name = "GeometryPane";
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 220));
        content.Controls.Add(_preview, 0, 0); content.Controls.Add(_results, 0, 1);
        layout.Controls.Add(_form, 0, 0); layout.Controls.Add(content, 1, 0);
        layout.Controls.Add(_status, 0, 1); layout.SetColumnSpan(_status, 2); Controls.Add(layout);
        _results.Columns.Add("Metric", "量測項目"); _results.Columns.Add("Pixels", "px／px²／°");
        _results.Columns.Add("Millimeters", "mm／mm²"); _results.Columns.Add("Note", "說明");
        _results.Columns[0].FillWeight = 105; _results.Columns[1].FillWeight = 75;
        _results.Columns[2].FillWeight = 75; _results.Columns[3].FillWeight = 130;
        var files = Row();
        Button(files, "開啟底圖", "GeometryOpen", async (_, _) => await OpenImageAsync());
        Button(files, "空白畫布", "GeometryNewCanvas", async (_, _) => await NewBlankAsync());
        var size = Row(); size.Controls.Add(new Label { Text = "寬 × 高 px", AutoSize = true });
        size.Controls.Add(_blankWidth); size.Controls.Add(_blankHeight); _form.Controls.Add(_source);
        _tool.Items.AddRange(["選取圖形", "點", "線段", "矩形", "圓（圓心→半徑端點）", "橢圓", "多邊形"]);
        _tool.SelectedIndex = 3; _form.Controls.Add(_tool); _form.Controls.Add(_help);
        var draft = Row();
        _finish = Button(draft, "完成多邊形", "GeometryFinishPolygon", (_, _) => Try(FinishPolygon));
        Button(draft, "取消草稿", "GeometryCancelDraft", (_, _) => ResetDraft());
        _form.Controls.Add(_list);
        var selection = Row();
        _delete = Button(selection, "刪除選中", "GeometryDelete", (_, _) => Try(DeleteSelected));
        Button(selection, "交換 A/B", "GeometrySwap", (_, _) => Swap());
        var operands = Row();
        operands.Controls.Add(new Label { Text = "A", AutoSize = true, ForeColor = Color.Teal }); operands.Controls.Add(_a);
        operands.Controls.Add(new Label { Text = "B", AutoSize = true, ForeColor = Color.DarkOrange }); operands.Controls.Add(_b);
        _form.Controls.Add(new Label { Text = "座標 px：x,y；x,y（可含小數）", AutoSize = true });
        _form.Controls.Add(_coordinates);
        var edit = Row();
        Button(edit, "套用選中座標", "GeometryApplyCoordinates", (_, _) => Try(() => EditCoordinates(false)));
        Button(edit, "依工具新增", "GeometryAddCoordinates", (_, _) => Try(() => EditCoordinates(true)));
        var calibration = Row(); calibration.Controls.Add(new Label { Text = "px/mm", AutoSize = true }); calibration.Controls.Add(_scale);
        Button(calibration, "換算", "GeometryApplyScale", (_, _) => Try(RefreshMeasurements));
        _form.Controls.Add(new Label { Text = "比例留空時僅顯示像素；角度維持度。", AutoSize = true });
        _operation.Items.AddRange(["交集 A ∩ B", "聯集 A ∪ B", "差集 A − B"]); _operation.SelectedIndex = 0;
        var boolean = Row(); boolean.Controls.Add(_operation);
        _calculate = Button(boolean, "計算", "GeometryCalculate", async (_, _) => await CalculateAsync());
        var output = Row();
        Button(output, "匯出 PNG", "GeometryExportPng", async (_, _) => await SavePngAsync());
        Button(output, "匯出 CSV", "GeometryExportCsv", async (_, _) => await SaveCsvAsync());
        _form.Controls.Add(new Label { Text = "青色 A｜橘色 B｜洋紅交點｜黃線共線重疊｜綠色布林結果（孔洞透出底圖）\n曲線拓撲使用細分近似；容許差為最短距離的誤差界，近相切時交點數可能不同。詳見量測與 CSV 誤差欄。", AutoSize = true, MaximumSize = new Size(294, 0), Margin = new Padding(3, 8, 3, 8) });
        _tool.SelectedIndexChanged += (_, _) => { ResetDraft(); UpdateHelp(); };
        _list.SelectedIndexChanged += (_, _) => { if (!_updating) Try(() => { ShowCoordinates(); RefreshMeasurements(); }); };
        _a.SelectedIndexChanged += OperandChanged; _b.SelectedIndexChanged += OperandChanged;
        _operation.SelectedIndexChanged += (_, _) => { if (!_updating) { _region = null; _overlapArea = null; _regionTitle = null; Try(RefreshMeasurements); } };
        _preview.MouseDown += StartDrawing; _preview.MouseMove += MoveDrawing; _preview.MouseUp += FinishDrawing;
        _preview.Paint += PaintOverlay;
        using var blank = CreateBlank(1280, 720); ImportAnnotations(blank, null, []); UpdateHelp();
    }

    /// <summary>加入固定寬度且可換行的工具列，讓較小視窗保有垂直捲動。</summary>
    private FlowLayoutPanel Row()
    {
        var row = new FlowLayoutPanel { Width = 300, AutoSize = true, WrapContents = true, Margin = new Padding(0, 2, 0, 3) };
        _form.Controls.Add(row); return row;
    }

    /// <summary>建立具固定自動化名稱的原生按鈕。</summary>
    private static Button Button(Control parent, string text, string name, EventHandler click)
    {
        var button = new Button { Text = text, Name = name, AccessibleName = text, AutoSize = true, MinimumSize = new Size(76, 29), Margin = new Padding(2) };
        button.Click += click; parent.Controls.Add(button); return button;
    }

    /// <summary>只在事件邊界攔截錯誤，保留現有文件及輸入供修正。</summary>
    private void Try(Action action)
    {
        if (IsBusy || IsDisposed) return;
        try { action(); }
        catch (Exception exception) { _status.Text = exception.Message; }
    }

    /// <summary>從使用者觸發的匯入替換底圖與圖形，複製影像且不取得來源所有權。</summary>
    internal void ImportAnnotations(Bitmap source, string? sourcePath, IReadOnlyList<GeoShape> shapes, int skipped = 0)
    {
        if (IsBusy) throw new InvalidOperationException("幾何頁仍在工作，請稍後匯入。");
        string? path = sourcePath is null ? null : Path.GetFullPath(sourcePath);
        GeoShape[] copy = shapes.Select(shape => GeoShape.Create(shape.Kind, shape.Points)).ToArray();
        _preview.SetImage(source); _sourcePath = path; _shapes.Clear(); _shapes.AddRange(copy); _scale.Clear();
        ResetDraft(); _region = null; _overlapArea = null; _regionTitle = null;
        _source.Text = $"{(path is null ? "空白畫布" : Path.GetFileName(path))} · {source.Width} × {source.Height} px";
        RebuildChoices(copy.Length > 0 ? 0 : -1, copy.Length > 0 ? 0 : -1, copy.Length > 1 ? 1 : -1);
        _status.Text = copy.Length > 0 ? $"已匯入 {copy.Length} 個幾何圖形；略過 {skipped} 個不支援的標註。" : "空白或底圖已就緒，請直接拖曳繪製；多邊形逐點按下後按完成。";
    }

    /// <summary>新底圖與空白畫布替換既有圖形前，允許使用者保留目前內容。</summary>
    private bool ConfirmReplacement() => !HasShapes || MessageBox.Show(this, "替換底圖會清除目前的幾何圖形與布林結果，是否繼續？", "替換幾何畫布", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    /// <summary>解碼成功後才替換目前底圖，失敗或取消時保留原有幾何。</summary>
    private async Task OpenImageAsync()
    {
        string? path = Ui.PickImage(this);
        if (path is null || !ConfirmReplacement()) return;
        Bitmap? loaded = null;
        try
        {
            await ExecuteAsync(() => loaded = ImageFiles.Open(path), "正在載入底圖…", () =>
            {
                if (loaded is not null) ReplaceCanvas(loaded, path);
            });
        }
        finally { loaded?.Dispose(); }
    }

    /// <summary>配置前限制總像素，在背景建立空白畫布。</summary>
    private async Task NewBlankAsync()
    {
        if (!ConfirmReplacement()) return;
        int width = (int)_blankWidth.Value, height = (int)_blankHeight.Value;
        Bitmap? blank = null;
        try
        {
            await ExecuteAsync(() => blank = CreateBlank(width, height), "正在建立空白畫布…", () =>
            {
                if (blank is not null) ReplaceCanvas(blank, null);
            });
        }
        finally { blank?.Dispose(); }
    }

    /// <summary>在已鎖住表單的完成階段採用新底圖，重設圖形及運算結果。</summary>
    private void ReplaceCanvas(Bitmap source, string? path)
    {
        _preview.SetImage(source); _sourcePath = path is null ? null : Path.GetFullPath(path);
        _shapes.Clear(); _scale.Clear(); _region = null; _overlapArea = null; _regionTitle = null; ResetDraft(); RebuildChoices(-1, -1, -1);
        _source.Text = $"{(path is null ? "空白畫布" : Path.GetFileName(path))} · {source.Width} × {source.Height} px";
        _status.Text = "畫布已就緒，可直接繪圖。";
    }

    /// <summary>以深色像素建立不超過六千四百萬像素的可繪圖底圖。</summary>
    private static Bitmap CreateBlank(int width, int height)
    {
        if (width < 1 || height < 1 || (long)width * height > 64_000_000) throw new ArgumentException("空白畫布須為正尺寸，且總像素不可超過 64,000,000。");
        var image = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(image); graphics.Clear(Color.FromArgb(26, 31, 37)); return image;
    }

    /// <summary>背景工作期間鎖定修改，關閉後也會讓外層釋放暫存影像。</summary>
    private async Task ExecuteAsync(Action work, string message, Action? completed = null)
    {
        if (IsBusy || IsDisposed) return;
        IsBusy = true; UpdateState(); _status.Text = message;
        try
        {
            await Task.Run(work);
            if (!IsDisposed) completed?.Invoke();
        }
        catch (Exception exception) { if (!IsDisposed) _status.Text = exception.Message; }
        finally { IsBusy = false; if (!IsDisposed) UpdateState(); }
    }

    /// <summary>將下拉選單索引換成圖形種類，選取模式沒有繪製種類。</summary>
    private GeoKind? DrawingKind => _tool.SelectedIndex <= 0 ? null : (GeoKind)(_tool.SelectedIndex - 1);

    /// <summary>依目前工具說明原圖座標的點序與完成方式。</summary>
    private void UpdateHelp()
    {
        _help.Text = DrawingKind switch
        {
            GeoKind.Point => "在畫布按一下建立點；座標只需 x,y。",
            GeoKind.Line => "從起點拖到終點；座標為起點、終點。",
            GeoKind.Circle => "從圓心拖到半徑端點；座標為圓心、圓周上一點。",
            GeoKind.Rectangle or GeoKind.Ellipse => "從外框一角拖到對角；座標為兩個對角點。",
            GeoKind.Polygon => "逐點按下頂點；至少三點後按完成／右鍵／Enter，Esc 取消。",
            _ => "點選圖形或左側清單選取；Delete 刪除，Esc 取消草稿。"
        };
    }

    /// <summary>將畫布中的位置轉成含右下邊界的原圖像素座標。</summary>
    private GeoPoint? ImagePoint(Point position, bool clamp = false)
    {
        Point? point = _preview.ImageBoundaryPoint(position, clamp);
        return point is Point pixels ? new GeoPoint(pixels.X, pixels.Y) : null;
    }

    /// <summary>開始拖曳、逐點建立多邊形，或由圖形邊界及內部選取既有圖形。</summary>
    private void StartDrawing(object? sender, MouseEventArgs e)
    {
        if (IsBusy) return;
        if (e.Button == MouseButtons.Right) { Try(FinishPolygon); return; }
        if (e.Button != MouseButtons.Left || ImagePoint(e.Location) is not GeoPoint point) return;
        _preview.Focus();
        Try(() =>
        {
            if (DrawingKind is not GeoKind kind) { _list.SelectedIndex = HitTest(point); return; }
            if (kind == GeoKind.Point) { AddShape(GeoShape.Create(kind, [point])); return; }
            if (kind == GeoKind.Polygon)
            {
                if (_polygon.Count == 0 || _polygon[^1] != point) _polygon.Add(point);
                _cursor = point; UpdateState(); _preview.Invalidate(); return;
            }
            _dragStart = point; _cursor = point; _preview.Capture = true; _preview.Invalidate();
        });
    }

    /// <summary>拖曳越界時貼齊畫布，更新原圖座標草稿但不重算正式幾何。</summary>
    private void MoveDrawing(object? sender, MouseEventArgs e)
    {
        if (IsBusy || (_dragStart is null && _polygon.Count == 0)) return;
        _cursor = ImagePoint(e.Location, true); _preview.Invalidate();
    }

    /// <summary>放開滑鼠後只提交一次圖形，無效的零尺寸草稿保留既有圖形。</summary>
    private void FinishDrawing(object? sender, MouseEventArgs e)
    {
        if (IsBusy || e.Button != MouseButtons.Left || _dragStart is not GeoPoint start || DrawingKind is not GeoKind kind) return;
        GeoPoint end = ImagePoint(e.Location, true) ?? start; ResetDraft();
        Try(() => AddShape(GeoShape.Create(kind, [start, end])));
    }

    /// <summary>只採用實際點下的多邊形頂點，驗證失敗時保留草稿以便調整。</summary>
    private void FinishPolygon()
    {
        if (_polygon.Count < 3) { _status.Text = "多邊形至少需要三個頂點。"; return; }
        GeoShape shape = GeoShape.Create(GeoKind.Polygon, _polygon); ResetDraft(); AddShape(shape);
    }

    /// <summary>取消草稿並釋放滑鼠擷取，不改動已完成圖形。</summary>
    private void ResetDraft()
    {
        _dragStart = null; _cursor = null; _polygon.Clear(); _preview.Capture = false;
        if (_finish is not null) UpdateState(); _preview.Invalidate();
    }

    /// <summary>提供與畫布操作一致的取消、完成與刪除快捷鍵。</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!IsBusy && keyData == Keys.Escape) { ResetDraft(); return true; }
        if (!IsBusy && keyData == Keys.Enter && _polygon.Count > 0) { Try(FinishPolygon); return true; }
        if (!IsBusy && keyData == Keys.Delete && (_preview.Focused || _list.Focused)) { Try(DeleteSelected); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>加入圖形並自動填入尚未指定的 A/B，後續圖形保留既有運算對象。</summary>
    private void AddShape(GeoShape shape)
    {
        int first = _a.SelectedIndex - 1, second = _b.SelectedIndex - 1;
        _shapes.Add(shape); int added = _shapes.Count - 1;
        if (first < 0) first = added; else if (second < 0) second = added;
        _region = null; _overlapArea = null; _regionTitle = null; RebuildChoices(added, first, second);
        _status.Text = $"已加入 #{added + 1} {KindName(shape.Kind)}。";
    }

    /// <summary>移除選中圖形，並將 A/B 索引調整到仍存在的圖形。</summary>
    private void DeleteSelected()
    {
        int selected = _list.SelectedIndex;
        if (selected < 0) return;
        int first = _a.SelectedIndex - 1, second = _b.SelectedIndex - 1;
        _shapes.RemoveAt(selected);
        first = first == selected ? -1 : first > selected ? first - 1 : first;
        second = second == selected ? -1 : second > selected ? second - 1 : second;
        _region = null; _overlapArea = null; _regionTitle = null; ResetDraft();
        RebuildChoices(Math.Min(selected, _shapes.Count - 1), first, second); _status.Text = "已刪除選中的幾何圖形。";
    }

    /// <summary>重建清單及 A/B 選單後再統一量測，避免索引改變時套用舊結果。</summary>
    private void RebuildChoices(int selected, int first, int second)
    {
        _updating = true;
        try
        {
            _list.Items.Clear(); _a.Items.Clear(); _b.Items.Clear(); _a.Items.Add("未指定"); _b.Items.Add("未指定");
            for (int i = 0; i < _shapes.Count; i++)
            {
                string text = $"#{i + 1} {KindName(_shapes[i].Kind)}";
                _list.Items.Add(text); _a.Items.Add(text); _b.Items.Add(text);
            }
            _list.SelectedIndex = selected; _a.SelectedIndex = first + 1; _b.SelectedIndex = second + 1;
        }
        finally { _updating = false; }
        ShowCoordinates(); RefreshMeasurements(); UpdateState();
    }

    /// <summary>切換 A/B 後清除不再對應目前選取的布林結果。</summary>
    private void OperandChanged(object? sender, EventArgs e)
    {
        if (_updating) return;
        _region = null; _overlapArea = null; _regionTitle = null; Try(RefreshMeasurements); UpdateState();
    }

    /// <summary>交換 A/B 以反轉差集及座標標記，保留幾何定義。</summary>
    private void Swap()
    {
        if (IsBusy) return;
        int first = _a.SelectedIndex, second = _b.SelectedIndex;
        _updating = true; _a.SelectedIndex = second; _b.SelectedIndex = first; _updating = false;
        OperandChanged(this, EventArgs.Empty);
    }

    /// <summary>將所選圖形的原始定義點填入可編輯座標欄。</summary>
    private void ShowCoordinates()
    {
        _coordinates.Text = _list.SelectedIndex is int i && i >= 0 ? string.Join("; ", _shapes[i].Points.Select(p => p.X.ToString("G17", CultureInfo.InvariantCulture) + "," + p.Y.ToString("G17", CultureInfo.InvariantCulture))) : string.Empty;
    }

    /// <summary>以有限小數座標新增目前工具圖形，或替換選中圖形的定義點。</summary>
    private void EditCoordinates(bool add)
    {
        int selected = _list.SelectedIndex;
        GeoKind kind = add ? DrawingKind ?? throw new ArgumentException("請先選擇要新增的幾何工具。") : selected >= 0 ? _shapes[selected].Kind : throw new ArgumentException("請先選中要修改的圖形。");
        var points = new List<GeoPoint>();
        foreach (string part in _coordinates.Text.Split([';', '；', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] pair = part.Split([',', '，', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || !double.TryParse(pair[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) || !double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) || !double.IsFinite(x) || !double.IsFinite(y))
                throw new ArgumentException("座標格式為 x,y；x,y，請使用有限數值及小數點。");
            points.Add(new GeoPoint(x, y));
        }
        GeoShape shape = GeoShape.Create(kind, points);
        if (add) AddShape(shape);
        else
        {
            _shapes[selected] = shape; _region = null; _overlapArea = null; _regionTitle = null; ResetDraft();
            RebuildChoices(selected, _a.SelectedIndex - 1, _b.SelectedIndex - 1); _status.Text = "已套用選中圖形的座標。";
        }
    }

    /// <summary>以畫面可見線寬選取最上層圖形，封閉圖形內部也可點選。</summary>
    private int HitTest(GeoPoint point)
    {
        if (_preview.CurrentImage is not Bitmap image) return -1;
        Rectangle viewport = _preview.ImageRectangle(new Rectangle(Point.Empty, image.Size));
        float tolerance = (float)(7.0 * image.Width / Math.Max(1, viewport.Width));
        using var pen = new Pen(Color.White, tolerance * 2);
        for (int i = _shapes.Count - 1; i >= 0; i--)
        {
            GeoShape shape = _shapes[i];
            if (shape.Kind == GeoKind.Point)
            {
                GeoPoint p = shape.Points[0];
                if (Math.Sqrt((p.X - point.X) * (p.X - point.X) + (p.Y - point.Y) * (p.Y - point.Y)) <= tolerance) return i;
            }
            else
            {
                using GraphicsPath path = ShapePath(shape);
                if ((shape.IsClosed && path.IsVisible((float)point.X, (float)point.Y)) || path.IsOutlineVisible((float)point.X, (float)point.Y, pen)) return i;
            }
        }
        return -1;
    }

    /// <summary>取得不同的兩個 A/B 圖形，不足時不產生誤導的比較數值。</summary>
    private bool Operands(out GeoShape first, out GeoShape second)
    {
        first = null!; second = null!;
        int a = _a.SelectedIndex - 1, b = _b.SelectedIndex - 1;
        if (a < 0 || b < 0 || a >= _shapes.Count || b >= _shapes.Count || a == b) return false;
        first = _shapes[a]; second = _shapes[b]; return true;
    }

    /// <summary>只在明確按下計算後產生區域，並保留多區及孔洞結構供顯示與輸出。</summary>
    private async Task CalculateAsync()
    {
        if (!Operands(out GeoShape first, out GeoShape second) || !first.IsClosed || !second.IsClosed) { _status.Text = "布林運算需要兩個不同的封閉圖形 A/B。"; return; }
        var operation = (GeoOperation)_operation.SelectedIndex; string title = _operation.Text;
        GeoRegion? region = null; double overlap = 0;
        await ExecuteAsync(() =>
        {
            region = GeoEngine.Combine(first, second, operation);
            overlap = operation == GeoOperation.Intersection ? region.Area : GeoEngine.Combine(first, second, GeoOperation.Intersection).Area;
        }, "正在計算幾何區域…", () =>
        {
            _region = region; _overlapArea = overlap; _regionTitle = title; RefreshMeasurements();
            _status.Text = region is null ? "未取得運算結果。" : $"{title}：{region.Parts.Count} 個離散區、{region.Parts.Sum(part => part.Holes.Count)} 個孔洞；綠色為結果。";
        });
    }

    /// <summary>驗證選用的像素比例，換算只改顯示與輸出且不改動原圖座標。</summary>
    private double? Scale()
    {
        if (string.IsNullOrWhiteSpace(_scale.Text)) return null;
        if (!double.TryParse(_scale.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale) || !double.IsFinite(scale) || scale is < 1e-9 or > 1e9)
            throw new ArgumentException("px/mm 須為 10⁻⁹ 至 10⁹ 之間的正數，或留空僅使用像素。");
        return scale;
    }

    /// <summary>更新選中圖形、雙圖關係及已計算區域的可比較數值。</summary>
    private void RefreshMeasurements()
    {
        _results.Rows.Clear(); _pair = null;
        double? scale = null;
        try { scale = Scale(); }
        catch (ArgumentException exception) { _status.Text = exception.Message; }
        if (_region is GeoRegion region)
        {
            foreach (var metric in RegionMetrics(region)) AddResult(metric.Name, metric.Value, metric.Power, scale, metric.Note);
            if (_overlapArea is double area) AddResult("A/B 重疊面積", area, 2, scale, "A ∩ B 面積；與目前運算種類無關");
        }
        if (Operands(out GeoShape first, out GeoShape second))
        {
            _pair = GeoEngine.Compare(first, second);
            foreach (var metric in PairMetrics(_pair)) AddResult(metric.Name, metric.Value, metric.Power, scale, metric.Note);
        }
        else if (_a.SelectedIndex > 0 && _a.SelectedIndex == _b.SelectedIndex) _status.Text = "A/B 目前是同一圖形；請改選兩個不同圖形。";
        if (_list.SelectedIndex is int selected && selected >= 0)
        {
            foreach (var metric in ShapeMetrics(_shapes[selected])) AddResult($"#{selected + 1} {metric.Name}", metric.Value, metric.Power, scale, metric.Note);
        }
        if (_pair is GeoPairMetrics pair)
        {
            for (int i = 0; i < Math.Min(25, pair.Intersections.Count); i++)
            {
                GeoPoint point = pair.Intersections[i];
                string millimeters = scale is double ratio ? $"({Number(point.X / ratio)}, {Number(point.Y / ratio)})" : "—";
                _results.Rows.Add($"交點 {i + 1} (X,Y)", $"({Number(point.X)}, {Number(point.Y)})", millimeters, "原圖座標；洋紅標記");
            }
            if (pair.Intersections.Count > 25) _results.Rows.Add("其餘交點", $"共 {pair.Intersections.Count} 點", "—", "表格列前 25 點；CSV 包含全部座標");
        }
        UpdateState(); _preview.Invalidate();
    }

    /// <summary>以一致欄位顯示長度、面積、角度及無單位數量。</summary>
    private void AddResult(string name, double value, int power, double? scale, string note)
    {
        string unit = power switch { 1 => " px", 2 => " px²", -1 => "°", _ => "" };
        string millimeters = scale is double ratio && power > 0 ? Number(value / Math.Pow(ratio, power)) + (power == 2 ? " mm²" : " mm") : "—";
        _results.Rows.Add(name, Number(value) + unit, millimeters, note);
    }

    /// <summary>產生單圖面積、周長、質心及線段長度的共用量測列。</summary>
    private static IEnumerable<(string Name, double Value, int Power, string Note)> ShapeMetrics(GeoShape shape)
    {
        GeoMetrics metrics = GeoEngine.Measure(shape);
        yield return ("中心／質心 X", metrics.Center.X, 1, shape.IsClosed ? "面積中心／質心" : "點或線段中心");
        yield return ("中心／質心 Y", metrics.Center.Y, 1, "原圖座標");
        if (shape.IsClosed)
        {
            yield return ("面積", metrics.Area, 2, "單一圖形");
            yield return ("周長", metrics.Perimeter, 1, shape.Kind == GeoKind.Ellipse ? "橢圓周長近似" : "單一圖形");
            if (metrics.PerimeterErrorBound > 0) yield return ("周長誤差上界", metrics.PerimeterErrorBound, 1, "橢圓周長的絕對誤差上界");
        }
        if (metrics.Length is double length) yield return ("線長", length, 1, "線段端點距離");
    }

    /// <summary>產生距離、較小夾角、交點及共線重疊的共用量測列。</summary>
    private static IEnumerable<(string Name, double Value, int Power, string Note)> PairMetrics(GeoPairMetrics metrics)
    {
        yield return ("A/B 中心距離", metrics.CenterDistance, 1, "兩個中心／質心的距離");
        yield return ("A/B 最短距離", metrics.MinimumDistance, 1, "封閉區域相交或包含時為 0");
        if (metrics.AngleDegrees is double angle) yield return ("線段較小夾角", angle, -1, "無方向夾角 0–90°");
        yield return ("邊界交點數", metrics.Intersections.Count, 0, "洋紅標記；不將整段重疊列為無限交點");
        yield return ("共線重疊段數", metrics.SharedSegments.Count, 0, "黃色線段");
        yield return ("邊界重合", metrics.Coincident ? 1 : 0, 0, metrics.Coincident ? "是" : "否");
        if (metrics.ApproximationTolerance > 0) yield return ("曲線距離誤差界", metrics.ApproximationTolerance, 1, "細分距離誤差上界；近相切交點數可能不同");
    }

    /// <summary>產生區域總面積、含洞周長、質心及拓樸數量的共用量測列。</summary>
    private static IEnumerable<(string Name, double Value, int Power, string Note)> RegionMetrics(GeoRegion region)
    {
        yield return ("結果面積", region.Area, 2, "已扣除孔洞；交集即重疊面積");
        yield return ("結果周長", region.Perimeter, 1, "包含外框及孔洞邊界");
        yield return ("離散區數", region.Parts.Count, 0, "每個獨立外框為一區");
        yield return ("孔洞數", region.Parts.Sum(part => part.Holes.Count), 0, "孔洞保留底圖");
        if (region.Centroid is GeoPoint center)
        {
            yield return ("結果質心 X", center.X, 1, "依所有區域扣洞後加權");
            yield return ("結果質心 Y", center.Y, 1, "空結果沒有質心");
        }
        if (region.ApproximationTolerance > 0) yield return ("結果曲線容許差", region.ApproximationTolerance, 1, "布林區域為曲線細分近似");
    }

    /// <summary>依文件及選取狀態啟用有效操作，背景工作鎖住可變內容。</summary>
    private void UpdateState()
    {
        _form.Enabled = !IsBusy; _preview.Enabled = !IsBusy;
        _finish.Enabled = _polygon.Count >= 3; _delete.Enabled = _list.SelectedIndex >= 0;
        _calculate.Enabled = Operands(out GeoShape first, out GeoShape second) && first.IsClosed && second.IsClosed;
    }

    /// <summary>在保持原圖比例的預覽上疊加正式幾何及尚未提交的草稿。</summary>
    private void PaintOverlay(object? sender, PaintEventArgs e)
    {
        if (_preview.CurrentImage is not Bitmap image) return;
        Rectangle bounds = _preview.ImageRectangle(new Rectangle(Point.Empty, image.Size));
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        GraphicsState state = e.Graphics.Save();
        try
        {
            e.Graphics.SetClip(bounds); e.Graphics.TranslateTransform(bounds.Left, bounds.Top);
            float zoom = bounds.Width / (float)image.Width;
            e.Graphics.ScaleTransform(zoom, bounds.Height / (float)image.Height); DrawOverlay(e.Graphics, zoom, true);
        }
        finally { e.Graphics.Restore(state); }
    }

    /// <summary>以同一繪圖入口產生畫面及原尺寸 PNG，孔洞使用交替填色保留透明底圖。</summary>
    private void DrawOverlay(Graphics graphics, float zoom, bool includeDraft)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float width = 2.2f / zoom;
        if (_region is GeoRegion region)
        {
            using var brush = new SolidBrush(Color.FromArgb(80, 100, 240, 90)); using var pen = new Pen(Color.LawnGreen, width);
            foreach (GeoPolygon part in region.Parts)
            {
                using var path = new GraphicsPath(FillMode.Alternate); AddRing(path, part.Outer);
                foreach (var hole in part.Holes) AddRing(path, hole);
                graphics.FillPath(brush, path); graphics.DrawPath(pen, path);
            }
        }
        for (int i = 0; i < _shapes.Count; i++)
        {
            Color color = i == _a.SelectedIndex - 1 ? Color.Cyan : i == _b.SelectedIndex - 1 ? Color.Orange : Color.Silver;
            DrawShape(graphics, _shapes[i], color, width, false);
            GeoPoint first = _shapes[i].Points[0];
            using var brush = new SolidBrush(color); using var font = new Font("Microsoft JhengHei UI", 13f / zoom, FontStyle.Bold, GraphicsUnit.Pixel);
            string label = $"#{i + 1}" + (i == _a.SelectedIndex - 1 ? " A" : "") + (i == _b.SelectedIndex - 1 ? " B" : "");
            graphics.DrawString(label, font, brush, (float)first.X + 5 / zoom, (float)first.Y + 4 / zoom);
            if (i == _list.SelectedIndex)
            {
                using var pen = new Pen(Color.White, 1 / zoom) { DashStyle = DashStyle.Dash };
                foreach (GeoPoint point in _shapes[i].Points) graphics.DrawRectangle(pen, (float)point.X - 4 / zoom, (float)point.Y - 4 / zoom, 8 / zoom, 8 / zoom);
            }
        }
        if (_pair is GeoPairMetrics pair)
        {
            using var shared = new Pen(Color.Yellow, 4 / zoom);
            foreach (var segment in pair.SharedSegments) if (segment.Count > 1) graphics.DrawLines(shared, segment.Select(ToPoint).ToArray());
            using var marker = new Pen(Color.Magenta, 2.5f / zoom);
            foreach (GeoPoint point in pair.Intersections)
            {
                float x = (float)point.X, y = (float)point.Y, size = 5 / zoom;
                graphics.DrawEllipse(marker, x - size, y - size, 2 * size, 2 * size);
                graphics.DrawLine(marker, x - size, y, x + size, y); graphics.DrawLine(marker, x, y - size, x, y + size);
            }
        }
        if (!includeDraft) return;
        List<GeoPoint> points = _polygon.Count > 0 ? new List<GeoPoint>(_polygon) : _dragStart is GeoPoint start ? [start] : [];
        if (_cursor is GeoPoint cursor && (points.Count == 0 || points[^1] != cursor)) points.Add(cursor);
        if (points.Count == 0) return;
        using var draftPen = new Pen(Color.White, width) { DashStyle = DashStyle.Dash };
        if (DrawingKind == GeoKind.Polygon)
        {
            if (points.Count > 1) graphics.DrawLines(draftPen, points.Select(ToPoint).ToArray());
            foreach (GeoPoint point in _polygon) graphics.DrawEllipse(draftPen, (float)point.X - width, (float)point.Y - width, width * 2, width * 2);
        }
        else if (points.Count > 1 && DrawingKind is GeoKind kind)
        {
            try { DrawShape(graphics, GeoShape.Create(kind, points), Color.White, width, true); }
            catch (ArgumentException) { graphics.DrawLine(draftPen, ToPoint(points[0]), ToPoint(points[^1])); }
        }
    }

    /// <summary>以細分外框建立顯示路徑；單圖量測仍由幾何核心保留解析公式。</summary>
    private static GraphicsPath ShapePath(GeoShape shape)
    {
        var path = new GraphicsPath(); PointF[] points = GeoEngine.Outline(shape).Select(ToPoint).ToArray();
        if (points.Length > 1) { path.AddLines(points); if (shape.IsClosed) path.CloseFigure(); }
        return path;
    }

    /// <summary>將區域環加入同一路徑，外框及孔洞由 Alternate 規則判斷填色。</summary>
    private static void AddRing(GraphicsPath path, IReadOnlyList<GeoPoint> ring)
    {
        if (ring.Count < 3) return;
        path.AddPolygon(ring.Select(ToPoint).ToArray());
    }

    /// <summary>繪製點或圖形外框，正式圖形使用實線且草稿使用虛線。</summary>
    private static void DrawShape(Graphics graphics, GeoShape shape, Color color, float width, bool draft)
    {
        using var pen = new Pen(color, width) { DashStyle = draft ? DashStyle.Dash : DashStyle.Solid };
        if (shape.Kind == GeoKind.Point)
        {
            PointF p = ToPoint(shape.Points[0]); float radius = width * 2;
            graphics.DrawEllipse(pen, p.X - radius, p.Y - radius, radius * 2, radius * 2); return;
        }
        using GraphicsPath path = ShapePath(shape); graphics.DrawPath(pen, path);
    }

    /// <summary>只在繪圖邊界將雙精度幾何座標轉成 GDI+ 所需的單精度。</summary>
    private static PointF ToPoint(GeoPoint point) => new((float)point.X, (float)point.Y);

    /// <summary>複製底圖並重繪所有正式圖形及目前布林結果，不輸出草稿。</summary>
    private Bitmap Render()
    {
        Bitmap image = _preview.CurrentImage is Bitmap source ? (Bitmap)source.Clone() : throw new InvalidOperationException("目前沒有畫布。");
        try { using var graphics = Graphics.FromImage(image); DrawOverlay(graphics, 1, false); return image; }
        catch { image.Dispose(); throw; }
    }

    /// <summary>透過共用原子寫入入口輸出實際原圖大小的 PNG，禁止覆寫來源底圖。</summary>
    private async Task SavePngAsync()
    {
        string? path = Ui.SaveFile("PNG 影像|*.png", "幾何量測.png", this);
        if (path is null) return;
        Bitmap? output = null;
        try
        {
            if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("幾何疊圖須另存為 PNG。");
            output = Render(); string[] protectedPaths = _sourcePath is string source ? [source] : [];
            await ExecuteAsync(() => ImageFiles.Save(output, path, protectedPaths), "正在匯出 PNG 疊圖…", () => _status.Text = $"已匯出 {Path.GetFileName(path)}（原圖尺寸，保留孔洞）。");
        }
        catch (Exception exception) { _status.Text = exception.Message; }
        finally { output?.Dispose(); }
    }

    /// <summary>輸出所有圖形定義、量測、交點、共線段及布林環的像素與毫米數值。</summary>
    private async Task SaveCsvAsync()
    {
        string? path = Ui.SaveFile("CSV 表格|*.csv", "幾何量測.csv", this);
        if (path is null) return;
        try
        {
            if (!string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("數值結果須另存為 CSV。");
            List<object?[]> rows = CsvRows(); string[] protectedPaths = _sourcePath is string source ? [source] : [];
            await ExecuteAsync(() => Csv.Write(path, rows, protectedPaths), "正在匯出幾何數值…", () => _status.Text = $"已匯出 {Path.GetFileName(path)}，含圖形座標、單位與布林區域。" );
        }
        catch (Exception exception) { _status.Text = exception.Message; }
    }

    /// <summary>建立固定欄位的完整數值快照，寫檔期間不再讀取可變控制項。</summary>
    private List<object?[]> CsvRows()
    {
        double? scale = Scale();
        List<object?[]> rows = [["分類", "對象", "項目", "數值", "單位", "毫米換算", "毫米單位", "X(px)", "Y(px)", "X(mm)", "Y(mm)", "備註"]];
        rows.Add(["設定", "畫布", "px/mm", scale, "px/mm", null, null, null, null, null, null, _sourcePath ?? "空白畫布"]);
        for (int i = 0; i < _shapes.Count; i++)
        {
            GeoShape shape = _shapes[i]; string target = $"#{i + 1} {KindName(shape.Kind)}" + (i == _a.SelectedIndex - 1 ? " A" : "") + (i == _b.SelectedIndex - 1 ? " B" : "");
            foreach (var metric in ShapeMetrics(shape)) AppendMetric(rows, target, metric, scale);
            AppendPoints(rows, target, "定義點", shape.Points, scale);
        }
        if (_pair is GeoPairMetrics pair)
        {
            foreach (var metric in PairMetrics(pair)) AppendMetric(rows, "A/B", metric, scale);
            AppendPoints(rows, "A/B", "交點", pair.Intersections, scale);
            for (int i = 0; i < pair.SharedSegments.Count; i++) AppendPoints(rows, "A/B", $"共線重疊 {i + 1}", pair.SharedSegments[i], scale);
        }
        if (_region is GeoRegion region)
        {
            if (_overlapArea is double area) AppendMetric(rows, "A/B", ("重疊面積", area, 2, "A ∩ B 面積"), scale);
            foreach (var metric in RegionMetrics(region)) AppendMetric(rows, _regionTitle ?? "布林結果", metric, scale);
            for (int i = 0; i < region.Parts.Count; i++)
            {
                GeoPolygon part = region.Parts[i]; AppendPoints(rows, $"結果區域 {i + 1}", "外框", part.Outer, scale);
                for (int j = 0; j < part.Holes.Count; j++) AppendPoints(rows, $"結果區域 {i + 1}", $"孔洞 {j + 1}", part.Holes[j], scale);
            }
        }
        return rows;
    }

    /// <summary>將量測列保留為數值型別，面積以比例平方換算且角度不換算。</summary>
    private static void AppendMetric(List<object?[]> rows, string target, (string Name, double Value, int Power, string Note) metric, double? scale)
    {
        string unit = metric.Power switch { 1 => "px", 2 => "px²", -1 => "degree", _ => "count" };
        double? millimeters = scale is double ratio && metric.Power > 0 ? metric.Value / Math.Pow(ratio, metric.Power) : null;
        rows.Add(["量測", target, metric.Name, metric.Value, unit, millimeters, millimeters is null ? "" : metric.Power == 2 ? "mm²" : "mm", null, null, null, null, metric.Note]);
    }

    /// <summary>以逐點列保存定義點、交點及布林外框／孔洞，不遺失離散區結構。</summary>
    private static void AppendPoints(List<object?[]> rows, string target, string kind, IReadOnlyList<GeoPoint> points, double? scale)
    {
        for (int i = 0; i < points.Count; i++)
        {
            GeoPoint point = points[i]; rows.Add(["座標", target, $"{kind} {i + 1}", null, null, null, null, point.X, point.Y, scale is double sx ? point.X / sx : null, scale is double sy ? point.Y / sy : null, "原圖座標"]);
        }
    }

    /// <summary>以固定文化顯示可重讀的小數，避免座標小數點與分隔符混淆。</summary>
    private static string Number(double value) => value.ToString("G10", CultureInfo.InvariantCulture);

    /// <summary>顯示與工具一致的繁體中文圖形名稱。</summary>
    private static string KindName(GeoKind kind) => kind switch { GeoKind.Point => "點", GeoKind.Line => "線段", GeoKind.Rectangle => "矩形", GeoKind.Circle => "圓", GeoKind.Ellipse => "橢圓", GeoKind.Polygon => "多邊形", _ => kind.ToString() };
}
