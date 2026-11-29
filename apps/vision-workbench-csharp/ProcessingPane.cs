namespace VisionWorkbench;

/// <summary>依序處理目前結果，保留原圖、十步復原及原圖座標裁切選區。</summary>
internal sealed class ProcessingPane : UserControl, IWorkbenchActivity
{
    /// <summary>文件獨占處理影像，預覽控制項自行複製畫面。</summary>
    private readonly ImageProcessingDocument _document = new();
    /// <summary>左側表單、分類操作及動態數值欄位共用目前文件狀態。</summary>
    private readonly FlowLayoutPanel _form = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    /// <summary>選取目前操作所屬分類。</summary>
    private readonly ComboBox _category = new() { Width = 290, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "處理分類" };
    /// <summary>保存已對應原生編號的操作描述。</summary>
    private readonly ComboBox _operation = new() { Width = 290, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "處理操作" };
    /// <summary>隨操作切換重建標籤與參數控制項。</summary>
    private readonly FlowLayoutPanel _parameters = new() { Width = 300, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    /// <summary>依原生參數順序讀取目前的數值欄位與選項索引。</summary>
    private readonly List<Control> _values = [];
    /// <summary>來源及結果分別預覽；直方圖的通道模式獨立於影像操作。</summary>
    private readonly ImageView _before = new() { Dock = DockStyle.Fill, AccessibleName = "原始影像" };
    /// <summary>顯示目前處理結果並接收裁切滑鼠事件。</summary>
    private readonly ImageView _after = new() { Dock = DockStyle.Fill, Cursor = Cursors.Cross, AccessibleName = "目前結果及裁切選區" };
    /// <summary>顯示目前結果完整像素的整數分箱。</summary>
    private readonly ImageHistogramView _histogram = new() { Dock = DockStyle.Fill };
    /// <summary>選取灰階或 RGB 統計，與目前處理結果一起匯出。</summary>
    private readonly ComboBox _histogramMode = new() { Width = 85, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "直方圖模式" };
    /// <summary>顯示來源、結果尺寸、裁切座標與最後一次操作狀態。</summary>
    private readonly Label _source = new() { Width = 290, AutoSize = true, MaximumSize = new Size(290, 0), Text = "尚未開啟影像" };
    /// <summary>處理、復原或還原成功後顯示目前結果尺寸。</summary>
    private readonly Label _dimensions = new() { Width = 290, AutoSize = true };
    /// <summary>顯示半開像素選區的左上角及尺寸。</summary>
    private readonly Label _roiLabel = new() { Width = 290, AutoSize = true, MaximumSize = new Size(290, 0), Text = "裁切前請在右側拖曳選區" };
    /// <summary>顯示背景工作進度、成功結果或例外訊息。</summary>
    private readonly Label _status = new() { Width = 290, AutoSize = true, MaximumSize = new Size(290, 0), Text = "開啟 PNG／JPEG 後可依序套用操作。" };
    /// <summary>依文件與忙碌狀態啟用可用操作。</summary>
    private readonly Button _apply;
    /// <summary>目前選擇全圖門檻時可只量測數值。</summary>
    private readonly Button _measureThreshold;
    /// <summary>至少有一個成功處理步驟才可復原。</summary>
    private readonly Button _undo;
    /// <summary>載入影像後允許回復原始像素。</summary>
    private readonly Button _reset;
    /// <summary>目前結果可用時允許另存影像。</summary>
    private readonly Button _save;
    /// <summary>目前結果可用時允許設定 OpenCV 編碼參數並另存。</summary>
    private readonly Button _encode;
    /// <summary>完整直方圖可用且未忙碌時允許匯出 CSV。</summary>
    private readonly Button _csv;
    /// <summary>選區以目前結果的像素座標保存，替換像素後重設。</summary>
    private Rectangle? _roi;
    /// <summary>僅在按下至放開左鍵期間保存選框起點。</summary>
    private Point? _dragStart;
    /// <summary>背景運算期間禁止更換文件，主視窗可據此延後關閉。</summary>
    internal bool IsBusy { get; private set; }
    /// <summary>讓主視窗透過共用活動契約延後背景工作中的關閉。</summary>
    bool IWorkbenchActivity.IsBusy => IsBusy;

    /// <summary>建立分類表單、來源／結果預覽、直方圖與真實滑鼠裁切事件。</summary>
    internal ProcessingPane()
    {
        Dock = DockStyle.Fill;
        Padding = new Padding(12);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 325));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(_form, 0, 0);
        Controls.Add(layout);
        _form.Controls.Add(new Label { Text = "常用影像處理", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 3, 3, 12) });
        var fileRow = AddRow(_form);
        AddButton(fileRow, "開啟影像", async (_, _) => await OpenImageAsync());
        _save = AddButton(fileRow, "另存結果", async (_, _) => await ExportImageAsync(useOpenCv: false));
        var encodeRow = AddRow(_form);
        _encode = AddButton(encodeRow, "OpenCV 編碼另存", async (_, _) => await ExportImageAsync(useOpenCv: true));
        AddButton(encodeRow, "來源另存 PNG", async (_, _) => await ExportOriginalPngAsync());
        _form.Controls.Add(_source);
        _form.Controls.Add(_dimensions);
        _form.Controls.Add(new Label { Text = "處理分類", AutoSize = true, Margin = new Padding(3, 12, 3, 3) });
        _form.Controls.Add(_category);
        _form.Controls.Add(new Label { Text = "處理操作", AutoSize = true });
        _form.Controls.Add(_operation);
        _form.Controls.Add(_parameters);
        _form.Controls.Add(_roiLabel);
        var applyRow = AddRow(_form);
        _apply = AddButton(applyRow, "套用操作", async (_, _) => await ApplyAsync());
        _undo = AddButton(applyRow, "復原上一步", async (_, _) => { bool rgb = IsRgb; await ChangeAsync(() => _document.Undo(rgb), "正在復原…", "已復原上一步。"); });
        _measureThreshold = AddButton(applyRow, "只量測門檻", async (_, _) => await MeasureThresholdAsync());
        _reset = AddButton(AddRow(_form), "還原原圖", async (_, _) => { bool rgb = IsRgb; await ChangeAsync(() => _document.Reset(rgb), "正在還原…", "已還原原圖。"); });
        _form.Controls.Add(new Label { Text = "復原保留最近 10 步；縮放上限 4,000 萬像素。\n亮度：像素 × 對比 + 亮度；Gamma > 1 變亮。", AutoSize = true, MaximumSize = new Size(290, 0), Margin = new Padding(3, 10, 3, 12) });
        _form.Controls.Add(_status);

        var screen = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        screen.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        screen.RowStyles.Add(new RowStyle(SizeType.Absolute, 210));
        layout.Controls.Add(screen, 1, 0);
        var previews = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        previews.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        previews.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var beforeBox = new GroupBox { Text = "原始影像", Dock = DockStyle.Fill };
        var afterBox = new GroupBox { Text = "目前結果／拖曳裁切選區", Dock = DockStyle.Fill };
        beforeBox.Controls.Add(_before); afterBox.Controls.Add(_after);
        previews.Controls.Add(beforeBox, 0, 0); previews.Controls.Add(afterBox, 1, 0);
        screen.Controls.Add(previews, 0, 0);
        var histogramBox = new GroupBox { Text = "目前結果的像素分布", Dock = DockStyle.Fill };
        var histogramLayout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        histogramLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        histogramLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var histogramRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        histogramRow.Controls.Add(new Label { Text = "直方圖", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        _histogramMode.Items.AddRange(["灰階", "RGB"]);
        _histogramMode.SelectedIndex = 0;
        histogramRow.Controls.Add(_histogramMode);
        _csv = AddButton(histogramRow, "匯出直方圖 CSV", async (_, _) => await ExportHistogramAsync());
        histogramLayout.Controls.Add(histogramRow, 0, 0); histogramLayout.Controls.Add(_histogram, 0, 1);
        histogramBox.Controls.Add(histogramLayout); screen.Controls.Add(histogramBox, 0, 1);

        _category.SelectedIndexChanged += (_, _) => ChooseCategory();
        _operation.SelectedIndexChanged += (_, _) => { BuildParameters(); UpdateButtons(); };
        _histogramMode.SelectedIndexChanged += async (_, _) =>
        {
            bool rgb = IsRgb;
            await ChangeAsync(() => _document.UpdateHistogram(rgb), "正在計算直方圖…", "直方圖已更新。", replacePixels: false);
        };
        _category.Items.AddRange(ImageToolsOperations.All.Select(operation => operation.Category).Distinct().Cast<object>().ToArray());
        _category.SelectedIndex = 0;
        _after.MouseDown += StartRoi;
        _after.MouseMove += MoveRoi;
        _after.MouseUp += FinishRoi;
        _after.Paint += PaintRoi;
        UpdateButtons();
    }

    /// <summary>辨識目前表單選取的統計通道。</summary>
    private bool IsRgb => _histogramMode.SelectedIndex == 1;

    /// <summary>建立可依左側欄寬換行的操作列。</summary>
    private static FlowLayoutPanel AddRow(FlowLayoutPanel parent)
    {
        var row = new FlowLayoutPanel { Width = 300, AutoSize = true, WrapContents = true, Margin = new Padding(0, 3, 0, 6) };
        parent.Controls.Add(row);
        return row;
    }

    /// <summary>建立可由鍵盤與輔助工具識別的實際操作按鈕。</summary>
    private static Button AddButton(FlowLayoutPanel parent, string text, EventHandler click)
    {
        var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(86, 29), AccessibleName = text };
        button.Click += click; parent.Controls.Add(button); return button;
    }

    /// <summary>切換分類時採用該分類第一個操作。</summary>
    private void ChooseCategory()
    {
        _operation.Items.Clear();
        _operation.Items.AddRange(ImageToolsOperations.All.Where(operation => operation.Category == (string?)_category.SelectedItem).Cast<object>().ToArray());
        if (_operation.Items.Count > 0) _operation.SelectedIndex = 0;
    }

    /// <summary>依操作建立具名選單與數值欄位，指定尺寸的縮放預設採用目前影像大小。</summary>
    private void BuildParameters()
    {
        foreach (Control control in _parameters.Controls.Cast<Control>().ToArray()) control.Dispose();
        _parameters.Controls.Clear(); _values.Clear();
        if (_operation.SelectedItem is not OperationDefinition operation) return;
        bool useCurrentSize = (ImageOperation)operation.Id is ImageOperation.Resize or ImageOperation.ResizeWithInterpolation;
        for (int i = 0; i < operation.Parameters.Length; i++)
        {
            ImageParameter parameter = operation.Parameters[i];
            _parameters.Controls.Add(new Label { Text = parameter.Label, AutoSize = true });
            if (parameter.Choices is { } choices)
            {
                var choice = new ComboBox { Width = 280, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = parameter.Label };
                choice.Items.AddRange(choices);
                choice.SelectedIndex = (int)parameter.Default;
                _parameters.Controls.Add(choice); _values.Add(choice);
                continue;
            }
            double initial = useCurrentSize && _document.Current is Bitmap image ? (i == 0 ? image.Width : image.Height) : parameter.Default;
            var entry = new NumericUpDown { Width = 280, DecimalPlaces = parameter.Integer ? 0 : 3,
                Minimum = (decimal)parameter.Minimum, Maximum = (decimal)parameter.Maximum,
                Increment = parameter.Odd ? 2 : parameter.Integer ? 1 : .1m,
                Value = (decimal)Math.Clamp(initial, parameter.Minimum, parameter.Maximum), AccessibleName = parameter.Label };
            _parameters.Controls.Add(entry); _values.Add(entry);
        }
    }

    /// <summary>解碼與統計完成後才替換目前文件，取消或讀取失敗保留既有內容。</summary>
    private async Task OpenImageAsync()
    {
        using var dialog = new OpenFileDialog { Filter = "PNG／JPEG 影像|*.png;*.jpg;*.jpeg", Title = "開啟影像" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string path = dialog.FileName; bool rgb = IsRgb;
        await ChangeAsync(() => { using var image = ImageFiles.Open(path); _document.Load(image, path, rgb); },
            "正在讀取影像…", $"已讀取 {Path.GetFileName(path)}；可依序套用操作。", sourceChanged: true);
    }

    /// <summary>擷取表單及選區，再交給背景工作執行可串接的原生操作。</summary>
    private async Task ApplyAsync()
    {
        if (_operation.SelectedItem is not OperationDefinition operation || _document.Current is null) return;
        var values = ReadOperationValues();
        Rectangle? roi = _roi; bool rgb = IsRgb;
        double? measured = null;
        await ChangeAsync(() => measured = _document.Apply(operation, values, roi, rgb),
            $"正在套用「{operation.Title}」…", $"已套用「{operation.Title}」。",
            successDetail: () => measured is double threshold ? $" 實際門檻 {threshold:G17}。" : "");
    }

    /// <summary>量測選取的全圖門檻，保留目前結果及選區。</summary>
    private async Task MeasureThresholdAsync()
    {
        if (_operation.SelectedItem is not OperationDefinition operation || _document.Current is null) return;
        var values = ReadOperationValues();
        double measured = 0;
        await ChangeAsync(() => measured = _document.MeasureThreshold(operation, values),
            $"正在量測「{operation.Title}」…", $"「{operation.Title}」", replacePixels: false,
            successDetail: () => $"實際門檻 {measured:G17}。");
    }

    /// <summary>依操作參數順序取得選單索引或數字值。</summary>
    private double[] ReadOperationValues() =>
        _values.Select(input => input is ComboBox choice ? choice.SelectedIndex : (double)((NumericUpDown)input).Value).ToArray();

    /// <summary>統一鎖定輸入及處理背景例外，成功才更新預覽與選區。</summary>
    private async Task ChangeAsync(Action work, string running, string success, bool sourceChanged = false,
        bool replacePixels = true, Func<string>? successDetail = null)
    {
        if (IsBusy || IsDisposed) return;
        IsBusy = true; _status.Text = running; UpdateButtons();
        try
        {
            await Task.Run(work);
            if (IsDisposed) return;
            if (sourceChanged)
            {
                _before.SetImage(_document.Original);
                _source.Text = _document.SourcePath is string path ? Path.GetFileName(path) : "尚未開啟影像";
                BuildParameters();
            }
            if (replacePixels)
            {
                _after.SetImage(_document.Current); _dragStart = null; _roi = null; _after.Capture = false;
                _roiLabel.Text = "裁切前請在右側拖曳選區";
                _dimensions.Text = _document.Current is Bitmap image ? $"目前結果：{image.Width} × {image.Height} px" : "";
            }
            _histogram.SetHistogram(_document.Histogram);
            _status.Text = success + (successDetail?.Invoke() ?? "");
        }
        catch (Exception exception) { if (!IsDisposed) _status.Text = exception.Message; }
        finally
        {
            IsBusy = false;
            if (IsDisposed) _document.Dispose(); else UpdateButtons();
        }
    }

    /// <summary>保留原另存行為，或先取得 OpenCV 編碼參數再寫出同一份預覽影像。</summary>
    private async Task ExportImageAsync(bool useOpenCv)
    {
        if (_document.Current is not Bitmap image) return;
        using var dialog = new SaveFileDialog { Filter = "PNG 影像|*.png|JPEG 影像|*.jpg;*.jpeg", FileName = "處理結果.png", DefaultExt = "png" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string path = dialog.FileName;
        string[] sources = _document.SourcePath is string source ? [source] : [];
        Action save = () => ImageFiles.Save(image, path, sources);
        if (useOpenCv)
        {
            bool jpeg = Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg";
            if (ChooseEncoding(jpeg) is not { } settings) return;
            save = () => ImageFiles.SaveWithOpenCv(image, path, settings.Level, settings.Progressive, sources);
        }
        await ChangeAsync(save, "正在儲存結果…", $"已儲存 {Path.GetFileName(path)}。", replacePixels: false);
    }

    /// <summary>選取來源檔並原樣編碼像素，與目前文件的處理結果各自保存。</summary>
    private async Task ExportOriginalPngAsync()
    {
        using var open = new OpenFileDialog { Filter = "PNG／JPEG 影像|*.png;*.jpg;*.jpeg", Title = "選擇原始影像" };
        if (open.ShowDialog(this) != DialogResult.OK) return;
        string source = open.FileName;
        using var save = new SaveFileDialog
        {
            Filter = "PNG 影像|*.png", DefaultExt = "png", Title = "來源另存 PNG",
            InitialDirectory = Path.GetDirectoryName(source)!,
            FileName = Path.GetFileNameWithoutExtension(source) + "-原始樣本.png"
        };
        if (save.ShowDialog(this) != DialogResult.OK || ChooseEncoding(jpeg: false, allowBilevel: true) is not { } settings) return;
        string path = save.FileName;
        string[] sources = _document.SourcePath is string current ? [current] : [];
        var options = new PngEncodingOptions(settings.Level, Bilevel: settings.Bilevel);
        await ChangeAsync(() => ImageFiles.SaveOriginalPng(source, path, options, sources),
            "正在編碼原始樣本…", $"已儲存原始樣本 {Path.GetFileName(path)}。", replacePixels: false);
    }

    /// <summary>只顯示目標格式可用的參數，取消對話框時尚未寫入檔案。</summary>
    private (int Level, bool Progressive, bool Bilevel)? ChooseEncoding(bool jpeg, bool allowBilevel = false)
    {
        using var dialog = new Form
        {
            Text = jpeg ? "OpenCV JPEG 編碼" : "OpenCV PNG 編碼", Font = Font,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, AutoScaleMode = AutoScaleMode.Dpi,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false
        };
        var fields = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(12)
        };
        dialog.Controls.Add(fields);
        string label = jpeg ? "JPEG 品質 0～100" : "PNG 壓縮級別 0～9";
        fields.Controls.Add(new Label { Text = label, AutoSize = true });
        var level = new NumericUpDown { AccessibleName = label, Maximum = jpeg ? 100 : 9, Value = jpeg ? 95 : 1 };
        fields.Controls.Add(level);
        CheckBox? progressive = null;
        if (jpeg)
        {
            progressive = new CheckBox { Text = "漸進式 JPEG", AutoSize = true };
            fields.Controls.Add(progressive);
        }
        CheckBox? bilevel = null;
        if (allowBilevel)
        {
            bilevel = new CheckBox { Text = "1 位元黑白 PNG（來源限 0 或 255 灰階）", AutoSize = true };
            fields.Controls.Add(bilevel);
        }
        var buttons = AddRow(fields);
        var accept = new Button { Text = "編碼並儲存", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(accept);
        buttons.Controls.Add(cancel);
        dialog.AcceptButton = accept;
        dialog.CancelButton = cancel;
        return dialog.ShowDialog(this) == DialogResult.OK
            ? (decimal.ToInt32(level.Value), progressive?.Checked == true, bilevel?.Checked == true)
            : null;
    }

    /// <summary>將全部 256 個亮度與通道整數分箱另存 CSV，保護來源檔案。</summary>
    private async Task ExportHistogramAsync()
    {
        if (_document.Histogram is not ImageHistogram counts) return;
        using var dialog = new SaveFileDialog { Filter = "CSV 檔案|*.csv", FileName = "影像直方圖.csv", DefaultExt = "csv" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string path = dialog.FileName;
        string[] sources = _document.SourcePath is string source ? [source] : [];
        await ChangeAsync(() => Csv.Write(path, counts.Rows(), sources), "正在匯出直方圖…", $"已匯出 {Path.GetFileName(path)}。", replacePixels: false);
    }

    /// <summary>在結果圖內按下滑鼠，開始新的像素座標選區。</summary>
    private void StartRoi(object? sender, MouseEventArgs e)
    {
        if (IsBusy || e.Button != MouseButtons.Left || _document.Current is null) return;
        if (_after.ImageBoundaryPoint(e.Location) is not Point point) return;
        _dragStart = point; _roi = null; _after.Capture = true; _after.Invalidate();
    }

    /// <summary>拖曳超過影像時將選區限制在目前結果邊界。</summary>
    private void MoveRoi(object? sender, MouseEventArgs e)
    {
        if (IsBusy || _dragStart is not Point start || _after.ImageBoundaryPoint(e.Location, true) is not Point point) return;
        var rectangle = Rectangle.FromLTRB(Math.Min(start.X, point.X), Math.Min(start.Y, point.Y), Math.Max(start.X, point.X), Math.Max(start.Y, point.Y));
        _roi = rectangle.Width > 0 && rectangle.Height > 0 ? rectangle : null;
        _roiLabel.Text = _roi is Rectangle roi ? $"裁切範圍：({roi.X}, {roi.Y})，{roi.Width} × {roi.Height} px" : "裁切前請在右側拖曳選區";
        _after.Invalidate();
    }

    /// <summary>使用放開時的位置完成選區並解除滑鼠擷取。</summary>
    private void FinishRoi(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _dragStart is null) return;
        MoveRoi(sender, e); _dragStart = null; _after.Capture = false;
    }

    /// <summary>將像素選區映射到目前預覽縮放比例，避免修改結果像素。</summary>
    private void PaintRoi(object? sender, PaintEventArgs e)
    {
        if (_roi is not Rectangle roi) return;
        using var pen = new Pen(Color.DeepSkyBlue, 2) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
        e.Graphics.DrawRectangle(pen, _after.ImageRectangle(roi));
    }

    /// <summary>忙碌時停用所有輸入，其餘操作依文件內容啟用。</summary>
    private void UpdateButtons()
    {
        _form.Enabled = !IsBusy; _histogramMode.Enabled = !IsBusy && _document.Current is not null;
        _after.Enabled = !IsBusy;
        _save.Enabled = _encode.Enabled = _apply.Enabled = _reset.Enabled = _document.Current is not null;
        _measureThreshold.Enabled = _document.Current is not null && _operation.SelectedItem is OperationDefinition operation
            && ImageProcessingDocument.GlobalThreshold(operation).HasValue;
        _undo.Enabled = _document.HistoryCount > 0; _csv.Enabled = !IsBusy && _document.Histogram is not null;
    }

    /// <summary>正常關閉立即釋放影像，背景工作中的文件待完成後釋放。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsBusy) _document.Dispose();
        base.Dispose(disposing);
    }
}
