using System.Globalization;

namespace VisionWorkbench;

/// <summary>管理棋盤照片、單相機參數及同解析度的去畸變預覽與匯出。</summary>
internal sealed class CalibrationPane : UserControl, IWorkbenchActivity
{
    /// <summary>保留目前選取、檢查與求解的同一組來源及棋盤尺寸。</summary>
    private string[] paths = [];
    private IReadOnlyList<CalibrationPhoto> photos = [];
    private Size board;
    private CalibrationResult? result;
    private CalibrationParameters? parameters;

    /// <summary>追蹤載入的參數來源與目前校正圖，避免匯出覆寫來源或使用舊結果。</summary>
    private string? parameterSource;
    private string? imageSource;
    private Bitmap? corrected;
    private bool busy;

    /// <summary>讓主視窗等候照片檢查、參數載入或校正工作完成後再關閉。</summary>
    bool IWorkbenchActivity.IsBusy => busy;

    /// <summary>提供內角點欄列數與實際棋盤格距。</summary>
    private readonly NumericUpDown columns = new() { Minimum = 3, Maximum = 100, Value = 9, Width = 55, AccessibleName = "棋盤內角點欄數" };
    private readonly NumericUpDown rows = new() { Minimum = 3, Maximum = 100, Value = 6, Width = 55, AccessibleName = "棋盤內角點列數" };
    private readonly TextBox square = new() { Width = 75, AccessibleName = "棋盤格距 mm" };

    /// <summary>提供照片、參數與單張影像的選取、計算和另存入口。</summary>
    private readonly Button choose = new() { Text = "選擇棋盤照片", AutoSize = true };
    private readonly Button inspect = new() { Text = "檢查照片", AutoSize = true };
    private readonly Button compute = new() { Text = "計算校正", AutoSize = true };
    private readonly Button load = new() { Text = "載入參數", AutoSize = true };
    private readonly Button save = new() { Text = "另存參數", AutoSize = true };
    private readonly Button apply = new() { Text = "校正單張", AutoSize = true };
    private readonly Button export = new() { Text = "匯出校正圖", AutoSize = true };

    /// <summary>展示每張照片的採用狀態、排除原因與計算完成後的 RMS。</summary>
    private readonly DataGridView table = new() { Dock = DockStyle.Fill, ReadOnly = true, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.White };
    private readonly ImageView before = new() { Dock = DockStyle.Fill };
    private readonly ImageView after = new() { Dock = DockStyle.Fill };
    private readonly Label photoLabel = new() { Text = "尚未選擇棋盤照片", Dock = DockStyle.Fill, AutoSize = true };
    private readonly Label status = new() { Text = "使用同一鏡頭、焦距和解析度，準備至少 5 張不同傾角與距離的棋盤照片。", Dock = DockStyle.Fill, AutoSize = true };

    /// <summary>建立完整校正操作列、照片表格以及原始與去畸變的並排預覽。</summary>
    internal CalibrationPane()
    {
        Dock = DockStyle.Fill;
        Padding = new Padding(10);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        actions.Controls.AddRange([choose, new Label { Text = "內角點欄", AutoSize = true, Padding = new Padding(0, 7, 0, 0) }, columns,
            new Label { Text = "列", AutoSize = true, Padding = new Padding(0, 7, 0, 0) }, rows,
            new Label { Text = "格距 mm", AutoSize = true, Padding = new Padding(0, 7, 0, 0) }, square,
            inspect, compute, load, save, apply, export]);
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 8, 0, 8) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        var screen = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        screen.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        screen.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        screen.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        screen.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        screen.Controls.Add(new Label { Text = "原始影像／棋盤角點", AutoSize = true }, 0, 0);
        screen.Controls.Add(new Label { Text = "去畸變結果", AutoSize = true }, 1, 0);
        screen.Controls.Add(before, 0, 1);
        screen.Controls.Add(after, 1, 1);
        body.Controls.Add(table, 0, 0);
        body.Controls.Add(screen, 1, 0);
        root.Controls.Add(actions, 0, 0);
        root.Controls.Add(photoLabel, 0, 1);
        root.Controls.Add(body, 0, 2);
        root.Controls.Add(status, 0, 3);
        Controls.Add(root);
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "檔名", FillWeight = 32, SortMode = DataGridViewColumnSortMode.NotSortable });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "狀態／排除原因", FillWeight = 48, SortMode = DataGridViewColumnSortMode.NotSortable });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "RMS px", FillWeight = 20, SortMode = DataGridViewColumnSortMode.NotSortable });
        table.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        table.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        table.AccessibleName = "校正照片狀態與逐張重投影 RMS";
        choose.Click += (_, _) => ChoosePhotos();
        columns.ValueChanged += (_, _) => ChangeBoard();
        rows.ValueChanged += (_, _) => ChangeBoard();
        square.TextChanged += (_, _) => ChangeSquare();
        inspect.Click += async (_, _) => await InspectAsync();
        compute.Click += async (_, _) => await ComputeAsync();
        load.Click += async (_, _) => await LoadAsync();
        save.Click += (_, _) => SaveParameters();
        apply.Click += async (_, _) => await ApplyAsync();
        export.Click += (_, _) => ExportImage();
        table.SelectionChanged += (_, _) => SelectPhoto();
        UpdateButtons();
    }

    /// <summary>選取整組棋盤照片；取消時保留原本狀態。</summary>
    private void ChoosePhotos()
    {
        using var dialog = new OpenFileDialog { Filter = Ui.ImageFilter, Multiselect = true, CheckFileExists = true, RestoreDirectory = true };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        paths = dialog.FileNames;
        photoLabel.Text = $"已選擇 {paths.Length} 張照片";
        ChangeBoard();
    }

    /// <summary>棋盤或照片改變時作廢角點、參數與舊校正預覽。</summary>
    private void ChangeBoard()
    {
        photos = [];
        table.Rows.Clear();
        before.SetImage(null);
        ClearParameters();
        if (paths.Length > 0)
            status.Text = "請檢查棋盤照片。";
    }

    /// <summary>格距改變只作廢本次求解結果，已偵測角點可重用。</summary>
    private void ChangeSquare()
    {
        if (result is null)
            return;
        ClearParameters();
        ShowPhotos();
        status.Text = "格距已變更，請重新計算校正。";
    }

    /// <summary>清除參數及其 RMS 歸屬，並釋放不能再匯出的校正圖。</summary>
    private void ClearParameters()
    {
        result = null;
        parameters = null;
        parameterSource = null;
        foreach (DataGridViewRow row in table.Rows)
            row.Cells[2].Value = "—";
        ClearCorrected();
        UpdateButtons();
    }

    /// <summary>釋放上一張去畸變影像並清除它的來源。</summary>
    private void ClearCorrected()
    {
        corrected?.Dispose();
        corrected = null;
        imageSource = null;
        after.SetImage(null);
    }

    /// <summary>以目前欄列設定重新偵測角點，輸入在背景工作期間固定。</summary>
    private async Task InspectAsync()
    {
        ChangeBoard();
        board = new Size((int)columns.Value, (int)rows.Value);
        bool completed = await PerformAsync("正在偵測棋盤角點…", async () =>
        {
            var inspected = await Task.Run(() => CalibrationCore.Inspect(paths, board));
            if (!IsDisposed)
            {
                photos = inspected;
                ShowPhotos();
            }
        });
        if (completed && !IsDisposed)
            SelectPhoto();
    }

    /// <summary>列出照片採用情況及目前求解的逐張誤差，保留原本選取。</summary>
    private void ShowPhotos()
    {
        int selected = table.SelectedRows.Count > 0 ? table.SelectedRows[0].Index : 0;
        table.Rows.Clear();
        foreach (CalibrationPhoto photo in photos)
        {
            string error = result is not null && result.Errors.TryGetValue(photo.Path, out double value) ? value.ToString("F3", CultureInfo.InvariantCulture) : "—";
            int index = table.Rows.Add(Path.GetFileName(photo.Path), photo.Issue.Length == 0 ? "可用" : photo.Issue, error);
            table.Rows[index].Tag = photo;
        }
        if (table.Rows.Count > 0)
        {
            table.ClearSelection();
            table.Rows[Math.Min(selected, table.Rows.Count - 1)].Selected = true;
        }
        status.Text = $"{photos.Count(photo => photo.Issue.Length == 0)}/{photos.Count} 張可用。" +
            (result is not null ? $"　整體重投影 RMS {result.Rms:F3} px" : "");
    }

    /// <summary>預覽選取照片的角點，適用的參數存在時同時產生可匯出的去畸變圖。</summary>
    private void SelectPhoto()
    {
        if (busy || table.SelectedRows.Count == 0 || table.SelectedRows[0].Tag is not CalibrationPhoto photo)
            return;
        before.SetImage(null);
        ClearCorrected();
        try
        {
            using Bitmap bitmap = ImageFiles.Open(photo.Path);
            using Bitmap drawn = CalibrationCore.DrawCorners(bitmap, photo, board);
            before.SetImage(drawn);
            if (parameters is not null && photo.Issue.Length == 0)
            {
                corrected = CalibrationCore.Undistort(bitmap, parameters);
                imageSource = photo.Path;
                after.SetImage(corrected);
            }
            else if (photo.Issue.Length > 0)
                status.Text = photo.Issue;
        }
        catch (Exception error) { status.Text = $"無法預覽：{error.Message}"; }
        UpdateButtons();
    }

    /// <summary>解析實際格距並求解相機參數，失敗時禁止使用舊參數。</summary>
    private async Task ComputeAsync()
    {
        ClearParameters();
        if (!double.TryParse(square.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double length) || !double.IsFinite(length) || length <= 0)
        {
            ShowPhotos();
            status.Text = "請輸入棋盤每格的實際正數長度，單位為 mm。";
            return;
        }
        bool completed = await PerformAsync("正在計算相機校正…", async () =>
        {
            var computed = await Task.Run(() => CalibrationCore.Calibrate(photos, board, length));
            if (!IsDisposed)
            {
                result = computed;
                parameters = computed.Parameters;
                ShowPhotos();
            }
        });
        if (completed && !IsDisposed)
            SelectPhoto();
    }

    /// <summary>載入已驗證的 JSON，成功後清除舊 RMS 以免錯誤歸屬到新模型。</summary>
    private async Task LoadAsync()
    {
        string? path = Ui.ChooseFile("JSON 參數 (*.json)|*.json", this);
        if (path is null)
            return;
        bool completed = await PerformAsync("正在讀取校正參數…", async () =>
        {
            CalibrationParameters loaded = await Task.Run(() => CalibrationCore.Load(path));
            if (IsDisposed)
                return;
            ClearParameters();
            parameters = loaded;
            parameterSource = path;
            ShowPhotos();
            status.Text = $"已載入 {Path.GetFileName(path)}　{loaded.Size.Width}×{loaded.Size.Height} px";
        });
        if (completed && !IsDisposed)
            SelectPhoto();
    }

    /// <summary>將同解析度的另一張影像套用目前參數，並同步更新預覽與匯出來源。</summary>
    private async Task ApplyAsync()
    {
        string? path = Ui.PickImage(this);
        if (path is null || parameters is null)
            return;
        CalibrationParameters model = parameters;
        before.SetImage(null);
        ClearCorrected();
        await PerformAsync("正在校正影像…", async () =>
        {
            var images = await Task.Run(() =>
            {
                Bitmap original = ImageFiles.Open(path);
                try { return (Original: original, Corrected: CalibrationCore.Undistort(original, model)); }
                catch { original.Dispose(); throw; }
            });
            using (images.Original)
            {
                if (IsDisposed)
                {
                    images.Corrected.Dispose();
                    return;
                }
                before.SetImage(images.Original);
                corrected = images.Corrected;
                imageSource = path;
                after.SetImage(corrected);
                status.Text = $"已校正 {Path.GetFileName(path)}";
            }
        });
    }

    /// <summary>將目前相機參數另存 JSON，保護照片與已讀入的參數檔。</summary>
    private void SaveParameters()
    {
        if (parameters is null)
            return;
        string? path = Ui.SaveFile("JSON 參數 (*.json)|*.json", "相機校正.json", this);
        if (path is null)
            return;
        try { CalibrationCore.Save(path, parameters, ProtectedPaths()); status.Text = $"已匯出 {path}"; }
        catch (Exception error) { status.Text = $"參數匯出失敗：{error.Message}"; }
    }

    /// <summary>另存最新去畸變圖，不得覆寫照片、參數或單張校正的輸入。</summary>
    private void ExportImage()
    {
        if (corrected is null)
            return;
        string? path = Ui.SaveFile("PNG 影像 (*.png)|*.png", "去畸變.png", this);
        if (path is null)
            return;
        try { ImageFiles.Save(corrected, path, ProtectedPaths()); status.Text = $"已匯出 {path}"; }
        catch (Exception error) { status.Text = $"影像匯出失敗：{error.Message}"; }
    }

    /// <summary>集合此分頁仍依賴的來源檔案，供共用原子寫入器拒絕覆寫。</summary>
    private string[] ProtectedPaths() => paths.Concat(new[] { parameterSource, imageSource }.OfType<string>()).ToArray();

    /// <summary>固定操作期間的控制項，集中處理背景工作錯誤並保留可重新操作的狀態。</summary>
    private async Task<bool> PerformAsync(string message, Func<Task> action)
    {
        busy = true;
        status.Text = message;
        UpdateButtons();
        try { await action(); return true; }
        catch (Exception error) { if (!IsDisposed) status.Text = error.Message; return false; }
        finally
        {
            busy = false;
            if (!IsDisposed)
                UpdateButtons();
        }
    }

    /// <summary>依忙碌狀態、照片與目前參數控制各操作入口。</summary>
    private void UpdateButtons()
    {
        choose.Enabled = load.Enabled = columns.Enabled = rows.Enabled = square.Enabled = table.Enabled = !busy;
        inspect.Enabled = !busy && paths.Length > 0;
        compute.Enabled = !busy && photos.Count > 0;
        save.Enabled = apply.Enabled = !busy && parameters is not null;
        export.Enabled = !busy && corrected is not null;
    }

    /// <summary>關閉分頁時釋放由本分頁持有的校正圖。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            corrected?.Dispose();
            corrected = null;
        }
        base.Dispose(disposing);
    }
}
