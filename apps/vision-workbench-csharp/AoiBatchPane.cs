namespace VisionWorkbench;

/// <summary>套用共用 AOI 配方逐檔檢測，保留 Error、量測明細與統計圖。</summary>
internal sealed class AoiBatchPane : AoiPaneBase
{
    /// <summary>保存批次來源快照、量測列與目前可匯出的標註和統計圖。</summary>
    private string? folder, recipePath, referencePath;
    private AoiRecipe? recipe;
    private AoiBatchResult[] results = [];
    private Bitmap? overlay, chart;
    private readonly Label folderLabel, recipeLabel, referenceLabel, totals;
    private readonly ListView table;
    private readonly TextBox detail;
    private readonly ComboBox chartType;
    private readonly ImageView marked, statistics;
    private readonly TabControl tabs;

    /// <summary>建立批次輸入、彙總與明細 CSV、選圖標註及統計圖輸出。</summary>
    internal AoiBatchPane()
    {
        Hint("AOI 批次報表：同一配方檢測資料夾目前這一層的 PNG/JPEG。逐檔保留 OK、NG 與 Error；差異配方會排除基準圖。");
        Button(Row(), "選擇影像資料夾", ChooseFolder);
        folderLabel = Hint("尚未選擇資料夾");
        Button(Row(), "載入 AOI 配方 JSON", ChooseRecipe);
        recipeLabel = Hint("尚未選擇配方；請先在「AOI 檢測與量測」另存配方。");
        Button(Row(), "選擇基準圖（差異模式）", ChooseReference);
        referenceLabel = Hint("亮區或暗區配方不需要基準圖。");
        Button(Row(), "開始批次檢測", StartBatch);
        var reports = Row();
        Button(reports, "匯出彙總 CSV", ExportSummary);
        Button(reports, "匯出量測 CSV", ExportDetails);
        totals = Hint("尚未執行批次");
        table = Table(("檔名", 190), ("判定", 65), ("區域數", 65));
        table.SelectedIndexChanged += (_, _) => Try(SelectResult);
        detail = new TextBox { Width = 345, Height = 105, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, AccessibleName = "批次選取檔案明細" };
        FormPanel.Controls.Add(detail);
        Button(Row(), "匯出選取標註 PNG", ExportOverlay);
        var charts = Row();
        chartType = Choice(charts, "面積分布 px²", "逐張區域數");
        chartType.Width = 155;
        Button(charts, "匯出統計 PNG", ExportChart);
        chartType.SelectedIndexChanged += (_, _) => { if (!Busy) ShowChart(); };
        tabs = new TabControl { Dock = DockStyle.Fill };
        ContentPanel.Controls.Add(tabs);
        marked = Preview(tabs, "選取標註");
        statistics = Preview(tabs, "統計圖");
        ShowChart();
    }

    /// <summary>變更資料夾後清除舊批次，以免混用不同來源。</summary>
    private void ChooseFolder()
    {
        string? path = Ui.PickFolder(this);
        if (path is null) return;
        folder = path; folderLabel.Text = path;
        ClearResults();
    }

    /// <summary>只在配方完整驗證後採用，並清除舊結果。</summary>
    private void ChooseRecipe()
    {
        string? path = Ui.ChooseFile("AOI 配方 (*.json)|*.json", this);
        if (path is null) return;
        AoiRecipe loaded = AoiRecipe.Load(path);
        recipe = loaded; recipePath = path;
        recipeLabel.Text = $"{path}\n模式：{loaded.Mode}，對齊：{loaded.Alignment}，{loaded.Rois.Length} 個 ROI，最小面積 {loaded.MinArea} px²";
        ClearResults();
    }

    /// <summary>解碼確認基準圖可讀後才更新路徑。</summary>
    private void ChooseReference()
    {
        string? path = Ui.PickImage(this);
        if (path is null) return;
        using var image = ImageFiles.Open(path);
        referencePath = path;
        referenceLabel.Text = $"{path}\n{image.Width} × {image.Height}";
        ClearResults();
    }

    /// <summary>撤下舊量測、預覽與匯出內容。</summary>
    private void ClearResults()
    {
        results = [];
        table.Items.Clear();
        overlay?.Dispose(); overlay = null;
        marked.SetImage(null);
        detail.Clear();
        totals.Text = "尚未執行批次";
        ShowChart();
        Status.Text = "輸入已變更，請執行批次檢測。";
    }

    /// <summary>固定目前輸入與配方，在背景逐檔呼叫單張檢測核心。</summary>
    private void StartBatch()
    {
        string directory = folder ?? throw new ArgumentException("請先選擇影像資料夾。");
        var configuration = recipe ?? throw new ArgumentException("請先載入 AOI 配方。");
        if (configuration.Mode == "difference" && referencePath is null) throw new ArgumentException("差異配方需要基準圖。");
        string? first = referencePath;
        ClearResults();
        Work("正在逐檔檢測；單張失敗會保留 Error 並繼續…", () => AoiBatch.Inspect(directory, configuration, first), batch =>
        {
            results = batch;
            table.BeginUpdate();
            try
            {
                foreach (var item in results)
                    table.Items.Add(new ListViewItem([Path.GetFileName(item.Path), item.Status,
                        item.Status == "Error" ? "—" : item.Items.Length.ToString()]) { Tag = item });
            }
            finally { table.EndUpdate(); }
            totals.Text = $"{results.Length} 張：OK {results.Count(i => i.Status == "OK")}，NG {results.Count(i => i.Status == "NG")}，Error {results.Count(i => i.Status == "Error")}";
            ShowChart();
            tabs.SelectedIndex = 1;
            Status.Text = results.Length == 0 ? "資料夾沒有可處理的圖片。" : "批次完成。選取檔案可重新計算標註預覽。";
        });
    }

    /// <summary>選取 Error 時顯示原因；其餘檔案重算並確認量測未改變。</summary>
    private void SelectResult()
    {
        if (table.SelectedItems.Count == 0 || table.SelectedItems[0].Tag is not AoiBatchResult item) return;
        overlay?.Dispose(); overlay = null;
        marked.SetImage(null);
        detail.Text = $"{item.Path}\r\n{item.Status}　{item.Note}\r\n" +
            (item.Status == "Error" ? item.Error : string.Join("\r\n", item.Items.Select(i =>
                $"R{i.Roi} ({i.X},{i.Y}) {i.Width}×{i.Height}，{i.Area} px²" + (i.AreaMm2.HasValue ? $"，{i.AreaMm2:F3} mm²" : ""))));
        if (item.Status == "Error") { Status.Text = item.Error; tabs.SelectedIndex = 0; return; }
        var configuration = recipe ?? throw new InvalidOperationException("配方已失效，請重新執行批次。");
        string? first = referencePath;
        Work($"正在重新計算 {Path.GetFileName(item.Path)} 的標註…", () => AoiBatch.Preview(item, configuration, first), image =>
        {
            overlay = image;
            marked.SetImage(image);
            tabs.SelectedIndex = 0;
            Status.Text = $"{item.Status}　{item.Items.Length} 個區域　{item.Note}";
        });
    }

    /// <summary>重畫面積直方圖或含 Error 叉號的逐張件數趨勢。</summary>
    private void ShowChart()
    {
        chart?.Dispose();
        chart = AoiCharts.Draw(results, chartType.SelectedIndex == 1);
        statistics.SetImage(chart);
    }

    /// <summary>輸出每檔一列的狀態、總面積與錯誤。</summary>
    private void ExportSummary()
    {
        RequireResults();
        string? path = Ui.SaveFile("CSV (*.csv)|*.csv", "AOI批次彙總.csv", this);
        if (path is null) return;
        AoiBatch.ExportSummary(path, results, Inputs());
        Status.Text = $"已匯出 {path}";
    }

    /// <summary>輸出每個連通區的原圖座標與公制量測。</summary>
    private void ExportDetails()
    {
        RequireResults();
        string? path = Ui.SaveFile("CSV (*.csv)|*.csv", "AOI批次量測.csv", this);
        if (path is null) return;
        AoiBatch.ExportDetails(path, results, Inputs());
        Status.Text = $"已匯出 {path}";
    }

    /// <summary>只輸出已重新驗證的選取標註，保護所有批次來源。</summary>
    private void ExportOverlay()
    {
        if (overlay is null) throw new InvalidOperationException("請先選取一張完成檢測的影像。");
        string? path = Ui.SaveFile("PNG (*.png)|*.png", "AOI批次標註.png", this);
        if (path is null) return;
        ImageFiles.Save(overlay, path, Inputs());
        Status.Text = $"已匯出 {path}";
    }

    /// <summary>另存目前統計圖為獨立 PNG，不含原圖。</summary>
    private void ExportChart()
    {
        RequireResults();
        if (chart is null) return;
        string? path = Ui.SaveFile("PNG (*.png)|*.png", "AOI批次統計.png", this);
        if (path is null) return;
        ImageFiles.Save(chart, path, Inputs());
        Status.Text = $"已匯出 {path}";
    }

    /// <summary>拒絕在尚未執行或沒有圖片時匯出空批次。</summary>
    private void RequireResults()
    {
        if (results.Length == 0) throw new InvalidOperationException("請先完成至少一張圖片的批次檢測。");
    }

    /// <summary>保護候選圖、配方與基準圖，避免任何輸出覆寫輸入。</summary>
    private string[] Inputs() => results.Select(i => i.Path).Concat(new[] { recipePath, referencePath }.OfType<string>()).ToArray();

    /// <summary>關閉分頁時釋放選取標註與統計圖。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) { overlay?.Dispose(); chart?.Dispose(); }
        base.Dispose(disposing);
    }
}
