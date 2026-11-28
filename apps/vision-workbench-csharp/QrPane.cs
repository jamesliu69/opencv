namespace VisionWorkbench;

/// <summary>批次掃描資料夾中的 QR，保留每張圖片的狀態、所有框與逐碼文字。</summary>
internal sealed class QrPane : UserControl, IWorkbenchActivity
{
    /// <summary>控制批次讀取與目前結果的 CSV 匯出。</summary>
    private readonly Button choose = new() { Text = "選擇資料夾", AutoSize = true };
    private readonly Button export = new() { Text = "匯出 CSV", AutoSize = true };

    /// <summary>顯示輸入位置、選取的逐碼明細及目前工作進度。</summary>
    private readonly Label folderLabel = new() { Text = "尚未選擇資料夾", Dock = DockStyle.Fill, AutoSize = true };
    private readonly Label status = new() { Text = "選擇 PNG 或 JPEG 資料夾，檢視每張圖的解碼結果。", Dock = DockStyle.Fill, AutoSize = true };
    private readonly TextBox detail = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };

    /// <summary>以一列對應一張圖片，選取時展示其全部 QR 框。</summary>
    private readonly DataGridView table = new() { Dock = DockStyle.Fill, ReadOnly = true, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.White };
    private readonly ImageView preview = new() { Dock = DockStyle.Fill };

    /// <summary>保留最新完成的批次，忙碌時禁止選圖與匯出舊資料。</summary>
    private IReadOnlyList<QrResult> results = [];
    private bool busy;

    /// <summary>讓主視窗在批次工作完成後才關閉，避免中斷尚未回傳的原生呼叫。</summary>
    bool IWorkbenchActivity.IsBusy => busy;

    /// <summary>建立資料夾入口、結果表格、框選預覽與文字明細。</summary>
    internal QrPane()
    {
        Dock = DockStyle.Fill;
        Padding = new Padding(10);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        actions.Controls.AddRange([choose, export]);
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 8, 0, 8) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        var screen = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        screen.RowStyles.Add(new RowStyle(SizeType.Percent, 75));
        screen.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
        screen.Controls.Add(preview, 0, 0);
        screen.Controls.Add(detail, 0, 1);
        body.Controls.Add(table, 0, 0);
        body.Controls.Add(screen, 1, 0);
        root.Controls.Add(actions, 0, 0);
        root.Controls.Add(folderLabel, 0, 1);
        root.Controls.Add(body, 0, 2);
        root.Controls.Add(status, 0, 3);
        Controls.Add(root);
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "檔名", FillWeight = 48, SortMode = DataGridViewColumnSortMode.NotSortable });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "狀態", FillWeight = 36, SortMode = DataGridViewColumnSortMode.NotSortable });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "碼數", FillWeight = 16, SortMode = DataGridViewColumnSortMode.NotSortable });
        choose.Click += async (_, _) => await ChooseFolderAsync();
        export.Click += (_, _) => ExportResults();
        table.SelectionChanged += (_, _) => SelectResult();
        table.AccessibleName = "QR 圖片掃描結果";
        detail.AccessibleName = "選取圖片的全部 QR 文字";
        UpdateButtons();
    }

    /// <summary>選定資料夾後開始新批次，逐張更新已完成張數。</summary>
    private async Task ChooseFolderAsync()
    {
        string? folder = Ui.PickFolder(this);
        if (folder is null)
            return;
        busy = true;
        results = [];
        table.Rows.Clear();
        preview.SetImage(null);
        detail.Clear();
        folderLabel.Text = folder;
        status.Text = "正在掃描圖片…";
        UpdateButtons();
        var progress = new Progress<(int Done, int Total)>(value =>
        {
            if (!IsDisposed && busy)
                status.Text = $"正在掃描圖片… {value.Done}/{value.Total}";
        });
        try
        {
            var completed = await Task.Run(() => QrScanner.ScanFolder(folder,
                (done, total) => ((IProgress<(int, int)>)progress).Report((done, total))));
            if (IsDisposed)
                return;
            results = completed;
            foreach (QrResult result in results)
            {
                int row = table.Rows.Add(Path.GetFileName(result.Path), StatusText(result.Status), result.Hits.Count);
                table.Rows[row].Tag = result;
            }
            status.Text = results.Count == 0 ? "資料夾內沒有 PNG 或 JPEG 圖片。" : $"已掃描 {results.Count} 張圖片。";
        }
        catch (Exception error)
        {
            if (!IsDisposed)
                status.Text = $"掃描失敗：{error.Message}";
        }
        finally
        {
            busy = false;
            if (!IsDisposed)
            {
                UpdateButtons();
                SelectResult();
            }
        }
    }

    /// <summary>依選取資料列顯示原始文字與四角疊圖，讀取失敗時清除舊預覽。</summary>
    private void SelectResult()
    {
        if (busy || table.SelectedRows.Count == 0 || table.SelectedRows[0].Tag is not QrResult result)
            return;
        preview.SetImage(null);
        detail.Text = result.Path + Environment.NewLine + string.Join(Environment.NewLine,
            result.Hits.Select((hit, index) => $"QR {index + 1}：{hit.Text ?? "（未解碼）"}")) +
            (result.Detail.Length > 0 ? Environment.NewLine + result.Detail : "");
        if (result.Status == "read_error")
            return;
        try
        {
            using Bitmap original = ImageFiles.Open(result.Path);
            using Bitmap annotated = QrScanner.Annotate(original, result);
            preview.SetImage(annotated);
        }
        catch (Exception error) { status.Text = $"無法預覽：{error.Message}"; }
    }

    /// <summary>另存整個批次的逐碼 CSV，失敗時保留原批次供重新匯出。</summary>
    private void ExportResults()
    {
        string? path = Ui.SaveFile("CSV 檔案 (*.csv)|*.csv", "QR解碼.csv", this);
        if (path is null)
            return;
        try { QrScanner.Export(path, results); status.Text = $"已匯出 {path}"; }
        catch (Exception error) { status.Text = $"匯出失敗：{error.Message}"; }
    }

    /// <summary>將穩定的 CSV 狀態代碼轉成介面提示。</summary>
    private static string StatusText(string value) => value switch
    {
        "decoded" => "全部已解碼", "partial" => "部分已解碼", "detected" => "有框未解碼",
        "not_detected" => "未找到 QR", "read_error" => "讀取失敗", _ => value
    };

    /// <summary>以忙碌狀態與結果數量控制操作入口。</summary>
    private void UpdateButtons()
    {
        choose.Enabled = table.Enabled = !busy;
        export.Enabled = !busy && results.Count > 0;
    }
}
