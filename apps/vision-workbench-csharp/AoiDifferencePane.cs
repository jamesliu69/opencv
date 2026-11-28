namespace VisionWorkbench;

/// <summary>以雙圖整數平移與單一 ROI 顯示差異區域及精確連通面積。</summary>
internal sealed class AoiDifferencePane : AoiPaneBase
{
    /// <summary>持有來源影像、來源路徑與目前參考座標的選區及檢測結果。</summary>
    private Bitmap? reference, candidate;
    private string? referencePath, candidatePath;
    private Rectangle? roi, draft;
    private Point? origin;
    private AoiResult? result;
    private readonly ImageView before, input, after;
    private readonly TabControl tabs;
    private readonly TextBox threshold, minArea;
    private readonly Label sources, roiLabel;
    private readonly ListView table;

    /// <summary>建立選圖、單 ROI 拖曳、差異運算與安全匯出操作。</summary>
    internal AoiDifferencePane()
    {
        Hint("AOI 影像差異：以基準圖座標量測任一 BGR 通道的像素差。支援同尺寸、同角度且有紋理的影像，平移不得超過單軸圖幅四分之一。");
        var files = Row();
        Button(files, "開啟基準圖", () => Open(true));
        Button(files, "開啟待測圖", () => Open(false));
        sources = Hint("尚未選擇影像");
        var settings = Row();
        threshold = Field(settings, "差異門檻 0–255", "30", 125);
        minArea = Field(settings, "最小面積 px²", "20", 125);
        roiLabel = Hint("檢區：全圖；在「基準圖／選區」拖曳可設定 ROI。");
        var commands = Row();
        Button(commands, "清除 ROI", () => { roi = null; Changed(); });
        Button(commands, "開始比對", Compare);
        var exports = Row();
        Button(exports, "匯出差異 CSV", ExportCsv);
        Button(exports, "匯出標註 PNG", ExportImage);
        table = Table(("X", 50), ("Y", 50), ("寬", 55), ("高", 55), ("面積 px²", 100));
        tabs = new TabControl { Dock = DockStyle.Fill };
        ContentPanel.Controls.Add(tabs);
        before = Preview(tabs, "基準圖／選區");
        input = Preview(tabs, "待測原圖");
        after = Preview(tabs, "差異標註");
        before.Cursor = Cursors.Cross;
        before.MouseDown += BeginRoi;
        before.MouseMove += MoveRoi;
        before.MouseUp += EndRoi;
        before.Paint += PaintRoi;
        threshold.TextChanged += (_, _) => Changed();
        minArea.TextChanged += (_, _) => Changed();
    }

    /// <summary>成功解碼後才替換來源，並撤下不再適用的舊結果。</summary>
    private void Open(bool first)
    {
        string? path = Ui.PickImage(this);
        if (path is null) return;
        Work($"正在載入 {Path.GetFileName(path)}…", () => ImageFiles.Open(path), image =>
        {
            if (first)
            {
                reference?.Dispose(); reference = image; referencePath = path;
                roi = null; before.SetImage(image); tabs.SelectedIndex = 0;
            }
            else
            {
                candidate?.Dispose(); candidate = image; candidatePath = path; input.SetImage(image);
            }
            sources.Text = $"基準：{referencePath ?? "—"}\n待測：{candidatePath ?? "—"}";
            Changed();
            Status.Text = $"已載入 {Path.GetFileName(path)}";
        });
    }

    /// <summary>參數或 ROI 變更後撤下舊標註，避免錯誤匯出。</summary>
    private void Changed()
    {
        result?.Dispose(); result = null;
        table.Items.Clear();
        after.SetImage(candidate);
        roiLabel.Text = roi is Rectangle r ? $"ROI：X {r.X}，Y {r.Y}，寬 {r.Width}，高 {r.Height}" : "檢區：全圖；在「基準圖／選區」拖曳可設定 ROI。";
        before.Invalidate();
    }

    /// <summary>以點擊當下的影像副本與參數在背景比對。</summary>
    private void Compare()
    {
        if (reference is null || candidate is null) throw new ArgumentException("請先載入基準圖與待測圖。");
        int limit = Integer(threshold), area = Integer(minArea);
        if (limit is < 0 or > 255 || area < 1) throw new ArgumentException("門檻須為 0 至 255；最小面積須至少 1。");
        Changed();
        var first = (Bitmap)reference.Clone();
        var second = (Bitmap)candidate.Clone();
        Rectangle? selected = roi;
        Work("正在估計位移與檢測差異…", () =>
        {
            using (first) using (second) return AoiEngine.Compare(first, second, selected, limit, area);
        }, comparison =>
        {
            result = comparison;
            after.SetImage(comparison.Overlay);
            foreach (var item in comparison.Items)
                table.Items.Add(new ListViewItem([item.X.ToString(), item.Y.ToString(), item.Width.ToString(), item.Height.ToString(), item.Area.ToString()]));
            tabs.SelectedIndex = 2;
            Status.Text = $"{comparison.Items.Length} 個差異區域　{comparison.Note}";
        });
    }

    /// <summary>開始參考圖上的 ROI 拖曳，工作期間不修改選區。</summary>
    private void BeginRoi(object? sender, MouseEventArgs e)
    {
        if (Busy || e.Button != MouseButtons.Left) return;
        origin = BoundaryPoint(before, e.Location);
        if (origin.HasValue) before.Capture = true;
    }

    /// <summary>即時顯示尚未提交的選區。</summary>
    private void MoveRoi(object? sender, MouseEventArgs e)
    {
        if (origin is Point start && !Busy && BoundaryPoint(before, e.Location, true) is Point end)
        {
            draft = DragRectangle(start, end);
            before.Invalidate();
        }
    }

    /// <summary>放開滑鼠時提交有正面積的 ROI，並清除舊量測。</summary>
    private void EndRoi(object? sender, MouseEventArgs e)
    {
        if (origin is not Point start) return;
        origin = null; draft = null; before.Capture = false;
        if (!Busy && BoundaryPoint(before, e.Location, true) is Point end)
        {
            var rectangle = DragRectangle(start, end);
            if (rectangle.Width > 0 && rectangle.Height > 0) { roi = rectangle; Changed(); }
        }
        before.Invalidate();
    }

    /// <summary>用原圖座標重畫已提交與拖曳中的檢區。</summary>
    private void PaintRoi(object? sender, PaintEventArgs e)
    {
        using var pen = new Pen(Color.Turquoise, 2);
        if (roi is Rectangle selected) e.Graphics.DrawRectangle(pen, before.ImageRectangle(selected));
        if (draft is Rectangle drawing) e.Graphics.DrawRectangle(Pens.Gold, before.ImageRectangle(drawing));
    }

    /// <summary>保護兩張原圖，匯出與 Python 相同的五欄差異量測。</summary>
    private void ExportCsv()
    {
        if (result is null) throw new InvalidOperationException("請先完成比對。");
        string? path = Ui.SaveFile("CSV (*.csv)|*.csv", "AOI差異.csv", this);
        if (path is null) return;
        var rows = new List<IEnumerable<object?>> { new object?[] { "x", "y", "width", "height", "area" } };
        rows.AddRange(result.Items.Select(i => new object?[] { i.X, i.Y, i.Width, i.Height, i.Area }));
        Csv.Write(path, rows, Inputs());
        Status.Text = $"已匯出 {path}";
    }

    /// <summary>另存參考座標的差異標註，不覆寫來源。</summary>
    private void ExportImage()
    {
        if (result is null) throw new InvalidOperationException("請先完成比對。");
        string? path = Ui.SaveFile("PNG (*.png)|*.png", "AOI差異標註.png", this);
        if (path is null) return;
        ImageFiles.Save(result.Overlay, path, Inputs());
        Status.Text = $"已匯出 {path}";
    }

    /// <summary>取得此次分頁使用的原始圖路徑。</summary>
    private string[] Inputs() => new[] { referencePath, candidatePath }.OfType<string>().ToArray();

    /// <summary>釋放分頁擁有的來源與運算結果。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) { reference?.Dispose(); candidate?.Dispose(); result?.Dispose(); }
        base.Dispose(disposing);
    }
}
