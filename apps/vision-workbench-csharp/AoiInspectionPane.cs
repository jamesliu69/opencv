using System.Globalization;

namespace VisionWorkbench;

/// <summary>使用多個 ROI、亮暗或差異分割及兩點標尺執行單張 AOI 檢測。</summary>
internal sealed class AoiInspectionPane : AoiPaneBase
{
    /// <summary>保存來源、配方檢區、標尺與目前結果；原圖生命週期由分頁管理。</summary>
    private Bitmap? reference, candidate, shown;
    private string? referencePath, candidatePath, recipePath;
    private readonly List<Rectangle> zones = [];
    private (Point First, Point Last)? ruler;
    private Point? origin, moving;
    private AoiResult? result;
    private bool loadingRecipe;
    private readonly Dictionary<string, TextBox> fields = [];
    private readonly ComboBox mode, alignment, morphology, gesture;
    private readonly TextBox knownLength;
    private readonly ImageView before, after;
    private readonly TabControl tabs;
    private readonly ListView table;
    private readonly Label sources, zoneLabel, measurement;

    /// <summary>建立與 Python 配方欄位對應的表單、ROI 與量測操作。</summary>
    internal AoiInspectionPane()
    {
        Hint("AOI 檢測與量測：在原圖預覽拖曳新增互不重疊的檢區，或切換兩點標尺。空檢區表示全圖；差異模式使用基準圖座標。");
        var files = Row();
        Button(files, "開啟基準圖", () => Open(true));
        Button(files, "開啟待測圖", () => Open(false));
        sources = Hint("尚未選擇影像");
        var choices = Row();
        mode = Choice(choices, "基準差異", "亮區", "暗區");
        alignment = Choice(choices, "整數平移", "小角度旋轉", "固定位置");
        morphology = Choice(choices, "無形態學", "開運算", "閉運算");
        var segmentation = Row();
        fields["threshold"] = Field(segmentation, "門檻 0–255", "30", 100);
        fields["min_area"] = Field(segmentation, "最小面積 px²", "20", 100);
        fields["kernel_size"] = Field(segmentation, "運算核（奇數）", "3", 100);
        var acceptance = Row();
        fields["min_count"] = Field(acceptance, "最少件數", "0", 100);
        fields["max_count"] = Field(acceptance, "最多件數／空白不限", "0", 100);
        fields["max_item_area"] = Field(acceptance, "面積上限／空白不限", "", 100);
        var calibration = Row();
        fields["pixels_per_mm"] = Field(calibration, "手動比例 px/mm", "", 145);
        knownLength = Field(calibration, "標尺實際長度 mm", "", 145);
        var tools = Row();
        gesture = Choice(tools, "新增檢區", "量測直線");
        Button(tools, "移除末區", RemoveZone);
        Button(tools, "清除檢區", () => { zones.Clear(); Changed(); });
        zoneLabel = Hint("檢區：全圖");
        measurement = Hint("尚未量測；比例留空時只顯示像素長度。");
        Button(Row(), "由標尺校正比例", Calibrate);
        var recipeCommands = Row();
        Button(recipeCommands, "載入配方", LoadRecipe);
        Button(recipeCommands, "另存配方", SaveRecipe);
        Button(recipeCommands, "執行檢測", Inspect);
        var exports = Row();
        Button(exports, "匯出標記圖", ExportImage);
        Button(exports, "匯出量測 CSV", ExportReport);
        Button(exports, "匯出標尺", ExportRuler);
        table = Table(("區", 30), ("X", 35), ("Y", 35), ("寬 px", 52), ("高 px", 52), ("px²", 58), ("mm²", 70));
        tabs = new TabControl { Dock = DockStyle.Fill };
        ContentPanel.Controls.Add(tabs);
        before = Preview(tabs, "原圖／檢區與標尺");
        after = Preview(tabs, "檢測標記");
        before.Cursor = Cursors.Cross;
        before.MouseDown += BeginGesture;
        before.MouseMove += MoveGesture;
        before.MouseUp += EndGesture;
        before.Paint += PaintTools;
        foreach (var field in fields.Values) field.TextChanged += (_, _) => Changed();
        foreach (var choice in new[] { mode, alignment, morphology }) choice.SelectedIndexChanged += (_, _) => Changed();
        gesture.SelectedIndexChanged += (_, _) => { origin = moving = null; before.Invalidate(); };
    }

    /// <summary>讀圖成功才替換來源；保留已設定 ROI 供跨樣本檢測。</summary>
    private void Open(bool first)
    {
        string? path = Ui.PickImage(this);
        if (path is null) return;
        Work($"正在載入 {Path.GetFileName(path)}…", () => ImageFiles.Open(path), image =>
        {
            if (first) { reference?.Dispose(); reference = image; referencePath = path; }
            else { candidate?.Dispose(); candidate = image; candidatePath = path; }
            sources.Text = $"基準：{referencePath ?? "—"}\n待測：{candidatePath ?? "—"}";
            Changed();
            tabs.SelectedIndex = 0;
            Status.Text = $"已載入 {Path.GetFileName(path)}";
        });
    }

    /// <summary>將介面欄位轉成與批次共用且已驗證的獨立配方。</summary>
    internal AoiRecipe CurrentRecipe()
    {
        var recipe = new AoiRecipe
        {
            Mode = mode.SelectedIndex switch { 1 => "bright", 2 => "dark", _ => "difference" },
            Alignment = alignment.SelectedIndex switch { 1 => "rigid", 2 => "none", _ => "translation" },
            Morphology = morphology.SelectedIndex switch { 1 => "open", 2 => "close", _ => "none" },
            Threshold = Integer(fields["threshold"]), MinArea = Integer(fields["min_area"]),
            MinCount = Integer(fields["min_count"]), MaxCount = OptionalInteger(fields["max_count"]),
            MaxItemArea = OptionalInteger(fields["max_item_area"]), KernelSize = Integer(fields["kernel_size"]),
            PixelsPerMm = Scale(fields["pixels_per_mm"]),
            Rois = zones.Select(r => new[] { r.X, r.Y, r.Width, r.Height }).ToArray()
        };
        recipe.Validate();
        return recipe;
    }

    /// <summary>撤下舊結果，依模式切換原圖座標，並重繪檢區和標尺。</summary>
    private void Changed()
    {
        if (loadingRecipe) return;
        bool hadResult = result is not null;
        result?.Dispose(); result = null;
        table.Items.Clear();
        after.SetImage(candidate);
        Bitmap? current = mode.SelectedIndex == 0 ? reference ?? candidate : candidate;
        if (!ReferenceEquals(shown, current))
        {
            shown = current;
            ruler = null; origin = moving = null;
            before.SetImage(current);
        }
        zoneLabel.Text = zones.Count == 0 ? "檢區：全圖" : string.Join("\n", zones.Select((r, i) => $"R{i + 1}：({r.X}, {r.Y}, {r.Width}, {r.Height})"));
        ShowLength();
        before.Invalidate();
        if (hadResult) Status.Text = "檢測設定已變更，請重新執行。";
    }

    /// <summary>從預覽拖曳建立檢區或直線，邊界座標維持原圖單位。</summary>
    private void BeginGesture(object? sender, MouseEventArgs e)
    {
        if (Busy || e.Button != MouseButtons.Left) return;
        origin = BoundaryPoint(before, e.Location);
        if (origin.HasValue) before.Capture = true;
    }

    /// <summary>顯示尚未提交的矩形或直線。</summary>
    private void MoveGesture(object? sender, MouseEventArgs e)
    {
        if (origin.HasValue && !Busy)
        {
            moving = BoundaryPoint(before, e.Location, true);
            before.Invalidate();
        }
    }

    /// <summary>拒絕重疊檢區；標尺接受水平、垂直與斜線。</summary>
    private void EndGesture(object? sender, MouseEventArgs e)
    {
        if (origin is not Point first) return;
        origin = moving = null;
        before.Capture = false;
        if (Busy || BoundaryPoint(before, e.Location, true) is not Point last) return;
        Try(() =>
        {
            if (gesture.SelectedIndex == 1)
            {
                if (first != last) ruler = (first, last);
                ShowLength();
            }
            else
            {
                var zone = DragRectangle(first, last);
                if (zone.Width <= 0 || zone.Height <= 0) return;
                if (zones.Any(r => Rectangle.Intersect(r, zone) is Rectangle overlap && overlap.Width > 0 && overlap.Height > 0))
                    throw new ArgumentException("檢區彼此重疊，請調整範圍。");
                zones.Add(zone);
                Changed();
            }
        });
        before.Invalidate();
    }

    /// <summary>在縮放後的預覽上重畫每個 ROI、標尺與拖曳草稿。</summary>
    private void PaintTools(object? sender, PaintEventArgs e)
    {
        using var pen = new Pen(Color.Turquoise, 2);
        for (int i = 0; i < zones.Count; i++)
        {
            var screen = before.ImageRectangle(zones[i]);
            e.Graphics.DrawRectangle(pen, screen);
            e.Graphics.DrawString($"R{i + 1}", Font, Brushes.Turquoise, screen.X + 3, screen.Y + 3);
        }
        if (ruler is { } line) DrawLine(e.Graphics, line.First, line.Last);
        if (origin is Point first && moving is Point last)
        {
            if (gesture.SelectedIndex == 1) DrawLine(e.Graphics, first, last);
            else e.Graphics.DrawRectangle(Pens.Gold, before.ImageRectangle(DragRectangle(first, last)));
        }
    }

    /// <summary>依影像矩形映射原圖兩點，再繪製可見標尺端點。</summary>
    private void DrawLine(Graphics graphics, Point first, Point last)
    {
        Point a = before.ImageRectangle(new Rectangle(first, Size.Empty)).Location;
        Point b = before.ImageRectangle(new Rectangle(last, Size.Empty)).Location;
        using var pen = new Pen(Color.Gold, 2);
        graphics.DrawLine(pen, a, b);
        graphics.FillEllipse(Brushes.Gold, a.X - 3, a.Y - 3, 6, 6);
        graphics.FillEllipse(Brushes.Gold, b.X - 3, b.Y - 3, 6, 6);
    }

    /// <summary>將標尺像素長度依目前 px/mm 換算，無效比例會留下明確提示。</summary>
    private void ShowLength()
    {
        if (ruler is not { } line) { measurement.Text = "尚未量測；比例留空時只顯示像素長度。"; return; }
        try
        {
            double pixels = AoiReports.Length(line.First, line.Last);
            double? scale = Scale(fields["pixels_per_mm"]);
            measurement.Text = $"標尺 {pixels:F2} px" + (scale.HasValue ? $"　{pixels / scale:F3} mm" : string.Empty);
        }
        catch (ArgumentException error) { measurement.Text = error.Message; }
    }

    /// <summary>使用標尺的已知實際毫米長度計算可儲存在配方的 px/mm。</summary>
    private void Calibrate()
    {
        if (ruler is not { } line) throw new ArgumentException("請先切換「量測直線」並拖曳兩點標尺。");
        if (!double.TryParse(knownLength.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double millimetres) ||
            !double.IsFinite(millimetres) || millimetres <= 0) throw new ArgumentException("實際長度須為正的有限毫米值。");
        double scale = AoiReports.Length(line.First, line.Last) / millimetres;
        if (scale is < 1e-9 or > 1e9) throw new ArgumentException("校正後比例超出支援範圍。");
        fields["pixels_per_mm"].Text = scale.ToString("G17", CultureInfo.InvariantCulture);
        Status.Text = "已依標尺設定 px/mm；請以實際校正標準確認比例。";
    }

    /// <summary>移除最後設定的 ROI，空清單自動回到全圖。</summary>
    private void RemoveZone()
    {
        if (zones.Count > 0) zones.RemoveAt(zones.Count - 1);
        Changed();
    }

    /// <summary>成功驗證整份 JSON 後才更新介面，保留已載入影像。</summary>
    private void LoadRecipe()
    {
        string? path = Ui.ChooseFile("AOI 配方 (*.json)|*.json", this);
        if (path is null) return;
        var recipe = AoiRecipe.Load(path);
        loadingRecipe = true;
        try
        {
            mode.SelectedIndex = recipe.Mode switch { "bright" => 1, "dark" => 2, _ => 0 };
            alignment.SelectedIndex = recipe.Alignment switch { "rigid" => 1, "none" => 2, _ => 0 };
            morphology.SelectedIndex = recipe.Morphology switch { "open" => 1, "close" => 2, _ => 0 };
            fields["threshold"].Text = recipe.Threshold.ToString(CultureInfo.InvariantCulture);
            fields["min_area"].Text = recipe.MinArea.ToString(CultureInfo.InvariantCulture);
            fields["kernel_size"].Text = recipe.KernelSize.ToString(CultureInfo.InvariantCulture);
            fields["min_count"].Text = recipe.MinCount.ToString(CultureInfo.InvariantCulture);
            fields["max_count"].Text = recipe.MaxCount?.ToString(CultureInfo.InvariantCulture) ?? "";
            fields["max_item_area"].Text = recipe.MaxItemArea?.ToString(CultureInfo.InvariantCulture) ?? "";
            fields["pixels_per_mm"].Text = recipe.PixelsPerMm?.ToString("G17", CultureInfo.InvariantCulture) ?? "";
            zones.Clear(); zones.AddRange(recipe.Rois.Select(r => new Rectangle(r[0], r[1], r[2], r[3])));
            recipePath = path;
        }
        finally { loadingRecipe = false; }
        Changed();
        Status.Text = $"已載入 {path}";
    }

    /// <summary>另存可供 Python 或批次頁重載的第 1 版配方。</summary>
    private void SaveRecipe()
    {
        var recipe = CurrentRecipe();
        string? path = Ui.SaveFile("AOI 配方 (*.json)|*.json", "AOI配方.json", this);
        if (path is null) return;
        recipe.Save(path, new[] { referencePath, candidatePath }.OfType<string>().ToArray());
        recipePath = path;
        Status.Text = $"已儲存 {path}";
    }

    /// <summary>以當下配方與影像副本進行檢測，完成後呈現真實量測與判定。</summary>
    private void Inspect()
    {
        var recipe = CurrentRecipe();
        if (candidate is null || (recipe.Mode == "difference" && reference is null)) throw new ArgumentException("請載入配方所需的影像。");
        Changed();
        var second = (Bitmap)candidate.Clone();
        var first = reference is null ? null : (Bitmap)reference.Clone();
        Work("正在檢測與量測…", () =>
        {
            using (first) using (second) return AoiEngine.Inspect(second, recipe, first);
        }, inspection =>
        {
            result = inspection;
            after.SetImage(inspection.Overlay);
            foreach (var item in inspection.Items)
                table.Items.Add(new ListViewItem([item.Roi.ToString(), item.X.ToString(), item.Y.ToString(), item.Width.ToString(), item.Height.ToString(), item.Area.ToString(), item.AreaMm2?.ToString("F3", CultureInfo.InvariantCulture) ?? "—"]));
            tabs.SelectedIndex = 1;
            Status.Text = $"{(inspection.Passed ? "OK" : "NG")}　{inspection.Items.Length} 個區域　{inspection.Note}";
        });
    }

    /// <summary>以安全輸出流程另存目前標記影像。</summary>
    private void ExportImage()
    {
        if (result is null) throw new InvalidOperationException("請先執行檢測。");
        string? path = Ui.SaveFile("PNG (*.png)|*.png", "AOI檢測標記.png", this);
        if (path is null) return;
        ImageFiles.Save(result.Overlay, path, Inputs());
        Status.Text = $"已匯出 {path}";
    }

    /// <summary>另存本次判定及像素、毫米量測。</summary>
    private void ExportReport()
    {
        if (result is null) throw new InvalidOperationException("請先執行檢測。");
        string? path = Ui.SaveFile("CSV (*.csv)|*.csv", "AOI量測.csv", this);
        if (path is null) return;
        AoiReports.Findings(path, result, Inputs());
        Status.Text = $"已匯出 {path}";
    }

    /// <summary>使用目前比例匯出兩點原圖座標與長度。</summary>
    private void ExportRuler()
    {
        if (ruler is not { } line) throw new InvalidOperationException("請先量測兩點標尺。");
        double? scale = Scale(fields["pixels_per_mm"]);
        string? path = Ui.SaveFile("CSV (*.csv)|*.csv", "AOI標尺.csv", this);
        if (path is null) return;
        AoiReports.Ruler(path, line.First, line.Last, scale, Inputs());
        Status.Text = $"已匯出 {path}";
    }

    /// <summary>保護目前載入的原始圖與配方不被報表或影像覆寫。</summary>
    private string[] Inputs() => new[] { referencePath, candidatePath, recipePath }.OfType<string>().ToArray();

    /// <summary>關閉分頁時釋放原圖與標註。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) { reference?.Dispose(); candidate?.Dispose(); result?.Dispose(); }
        base.Dispose(disposing);
    }
}
