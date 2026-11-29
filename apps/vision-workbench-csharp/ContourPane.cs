using System.Drawing.Drawing2D;
using System.Globalization;

namespace VisionWorkbench;

/// <summary>從照片擷取輪廓，查看階層、面積、周長及原圖座標。</summary>
internal sealed class ContourPane : AoiPaneBase
{
    /// <summary>同時保留原圖預覽及與其對應的 OpenCV 灰階樣本。</summary>
    private sealed record Source(string Path, Bitmap Picture, NativeImage Gray) : IDisposable
    {
        /// <summary>釋放本頁持有的原圖及灰階矩陣。</summary>
        public void Dispose()
        {
            Picture.Dispose();
            Gray.Dispose();
        }
    }

    /// <summary>持有同一次運算的輪廓、量測、衍生頂點及可匯出的原尺寸疊圖。</summary>
    private sealed record Analysis(ContourResult[] Contours, ContourPoint[][] Derived, ContourOverlayMode OverlayMode,
        ContourFeatureResult[] Features, ContourFitMode FitMode, ContourFitSettings FitSettings,
        bool ShowCentroid, Bitmap Overlay) : IDisposable
    {
        /// <summary>釋放已完成運算的疊圖。</summary>
        public void Dispose() => Overlay.Dispose();
    }

    /// <summary>完成載入或輪廓查找後才採用的新結果。</summary>
    private Source? _source;
    private Analysis? _analysis;
    /// <summary>分開保留原圖與輪廓預覽，設定變更後清除舊輪廓。</summary>
    private readonly TabControl _previews = new() { Dock = DockStyle.Fill };
    private readonly ImageView _original, _overlay;
    /// <summary>顯示目前檔名與原圖尺寸。</summary>
    private readonly Label _imageName;
    /// <summary>指定前景閾值、提取階層及邊界點簡化方式。</summary>
    private readonly TextBox _threshold;
    private readonly ComboBox _foreground, _retrieval, _approximation, _overlayMode, _fitMode, _lineDistance;
    /// <summary>只在封閉簡化模式使用的最大邊界誤差。</summary>
    private readonly TextBox _epsilon;
    /// <summary>直線穩健距離及其 M-estimator 誤差參數。</summary>
    private readonly TextBox _lineParam, _lineReps, _lineAeps;
    private readonly CheckBox _showCentroid;
    /// <summary>以虛擬資料列顯示完整結果，避免同時建立數千個表格控制項。</summary>
    private readonly ListView _table;
    /// <summary>依來源與結果啟用擷取及匯出。</summary>
    private readonly Button _find, _savePng, _saveCsv;

    /// <summary>建立標準分頁、提取設定、統計表和安全輸出按鈕。</summary>
    internal ContourPane()
    {
        Hint("從灰階門檻取得輪廓。面積是輪廓所圍的幾何面積。各層輪廓分開量測。");
        Button(Row(), "開啟輪廓影像", OpenImage);
        _imageName = Hint("尚未開啟影像");
        var segmentation = Row();
        _threshold = Field(segmentation, "輪廓門檻 0–255", "127", 95);
        _foreground = LabeledChoice(segmentation, "輪廓前景", "亮區 > 門檻", "暗區 ≤ 門檻");
        var extraction = Row();
        _retrieval = LabeledChoice(extraction, "輪廓階層", "外輪廓", "平面清單", "兩層階層", "樹狀階層",
            "連結列 LinkRuns", "平面清單（無階層）", "連結列（無階層）");
        _approximation = LabeledChoice(extraction, "輪廓簡化", "全部邊界點", "線段端點", "TC89 L1", "TC89 KCOS");
        _retrieval.SelectedIndex = (int)ContourRetrieval.Tree;
        _approximation.SelectedIndex = (int)ContourApproximation.Simple - 1;
        var geometry = Row();
        _overlayMode = LabeledChoice(geometry, "輪廓幾何疊繪", "只有原始輪廓", "凸包", "封閉簡化", "最小旋轉框");
        _epsilon = Field(geometry, "封閉簡化 epsilon px", "2", 95);
        _epsilon.Enabled = false;
        var fitting = Row();
        _fitMode = LabeledChoice(fitting, "輪廓擬合", "無", "直線擬合", "橢圓（標準）", "橢圓（AMS）", "橢圓（Direct）");
        _lineDistance = LabeledChoice(fitting, "直線距離", "L1", "L2", "L12", "Fair", "Welsch", "Huber");
        _lineDistance.SelectedIndex = 1;
        _showCentroid = new CheckBox { Text = "顯示輪廓質心", AutoSize = true, AccessibleName = "顯示輪廓質心", Margin = new Padding(4, 16, 2, 2) };
        fitting.Controls.Add(_showCentroid);
        var lineParameters = Row();
        _lineParam = Field(lineParameters, "直線距離參數", "0", 62);
        _lineReps = Field(lineParameters, "直線 r 刻度", "0.01", 62);
        _lineAeps = Field(lineParameters, "直線角度刻度", "0.01", 62);
        UpdateFitControls();
        _find = Button(Row(), "擷取輪廓", Find);
        var export = Row();
        _savePng = Button(export, "匯出輪廓 PNG", SavePng);
        _saveCsv = Button(export, "匯出輪廓 CSV", SaveCsv);
        _table = Table(("編號", 39), ("父輪廓", 59), ("面積 px²", 78), ("周長 px", 79), ("點數", 59),
            ("質心 X", 65), ("質心 Y", 65), ("擬合狀態", 170));
        _table.VirtualMode = true;
        _table.AccessibleName = "輪廓量測結果";
        _table.RetrieveVirtualItem += ReadRow;
        ContentPanel.Controls.Add(_previews);
        _original = Preview(_previews, "原始影像");
        _overlay = Preview(_previews, "輪廓疊圖");
        Hint("青色是無父層的輪廓，橘色是子輪廓；衍生幾何以綠色、洋紅或黃色顯示。LinkRuns 依本版 OpenCV 回傳平面清單。CSV 保留原始輪廓，並附所選幾何的原圖頂點。");
        _threshold.TextChanged += (_, _) => InvalidateAnalysis();
        _foreground.SelectedIndexChanged += (_, _) => InvalidateAnalysis();
        _retrieval.SelectedIndexChanged += (_, _) =>
        {
            _approximation.Enabled = !UseLinkRuns;
            if (UseLinkRuns) _approximation.SelectedIndex = (int)ContourApproximation.Simple - 1;
            InvalidateAnalysis();
        };
        _approximation.SelectedIndexChanged += (_, _) => InvalidateAnalysis();
        _overlayMode.SelectedIndexChanged += (_, _) =>
        {
            _epsilon.Enabled = _overlayMode.SelectedIndex == (int)ContourOverlayMode.ClosedApproximation;
            InvalidateAnalysis();
        };
        _epsilon.TextChanged += (_, _) =>
        {
            if (_overlayMode.SelectedIndex == (int)ContourOverlayMode.ClosedApproximation) InvalidateAnalysis();
        };
        _fitMode.SelectedIndexChanged += (_, _) =>
        {
            UpdateFitControls();
            InvalidateAnalysis();
        };
        _lineDistance.SelectedIndexChanged += (_, _) => InvalidateFitAnalysis();
        _lineParam.TextChanged += (_, _) => InvalidateFitAnalysis();
        _lineReps.TextChanged += (_, _) => InvalidateFitAnalysis();
        _lineAeps.TextChanged += (_, _) => InvalidateFitAnalysis();
        _showCentroid.CheckedChanged += (_, _) => InvalidateAnalysis();
        UpdateButtons();
    }

    /// <summary>兩個連結列選項使用 OpenCV 的 LinkRuns，後者只傳回輪廓。</summary>
    private bool UseLinkRuns => _retrieval.SelectedIndex is 4 or 6;

    /// <summary>依擬合選項啟用相關的距離與 M-estimator 參數。</summary>
    private void UpdateFitControls()
    {
        bool line = _fitMode.SelectedIndex == (int)ContourFitMode.Line;
        _lineDistance.Enabled = _lineParam.Enabled = _lineReps.Enabled = _lineAeps.Enabled = line;
    }

    /// <summary>直線參數變更時清除使用舊設定的分析結果。</summary>
    private void InvalidateFitAnalysis()
    {
        if (_fitMode.SelectedIndex == (int)ContourFitMode.Line) InvalidateAnalysis();
    }

    /// <summary>為原生下拉選單保留可見及輔助工具可讀的欄名。</summary>
    private ComboBox LabeledChoice(Control row, string label, params string[] items)
    {
        var column = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        column.Controls.Add(new Label { Text = label, AutoSize = true });
        ComboBox choice = Choice(column, items);
        choice.AccessibleName = label;
        choice.Width = 145;
        row.Controls.Add(column);
        return choice;
    }

    /// <summary>只在成功解碼後替換影像，寫檔與分析皆使用同一次讀取的來源。</summary>
    private void OpenImage()
    {
        string? path = Ui.PickImage(this);
        if (path is null) return;
        Work("正在讀取輪廓影像…", () => LoadSource(path), loaded =>
        {
            _source?.Dispose();
            _source = loaded;
            _imageName.Text = $"{Path.GetFileName(path)} · {loaded.Picture.Width} × {loaded.Picture.Height} px";
            _original.SetImage(loaded.Picture);
            InvalidateAnalysis();
            Status.Text = "影像已載入，可擷取輪廓。";
        });
    }

    /// <summary>讀取檔案一次，讓原圖及灰階分析共用同一份資料和影像方向。</summary>
    private static Source LoadSource(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        NativeImage gray = NativeVision.DecodeRaw(bytes, ImageReadMode.Grayscale);
        try
        {
            ImageSampleLayout layout = gray.Layout;
            if (layout.Width > 16_384 || layout.Height > 16_384 || (long)layout.Width * layout.Height > 40_000_000)
                throw new ArgumentException("輪廓輸入單邊不可超過 16384，且不可超過 4,000 萬像素。");
            return new Source(path, NativeVision.Decode(bytes), gray);
        }
        catch
        {
            gray.Dispose();
            throw;
        }
    }

    /// <summary>清除不再對應設定的輪廓並停用匯出。</summary>
    private void InvalidateAnalysis()
    {
        _table.VirtualListSize = 0;
        _analysis?.Dispose();
        _analysis = null;
        _overlay.SetImage(null);
        _previews.SelectedIndex = 0;
        UpdateButtons();
        if (_source is not null) Status.Text = "請依目前設定擷取輪廓。";
    }

    /// <summary>依現有來源及結果更新運算與匯出按鈕。</summary>
    private void UpdateButtons()
    {
        _find.Enabled = _source is not null;
        _savePng.Enabled = _saveCsv.Enabled = _analysis is not null;
    }

    /// <summary>讀取固定門檻並在背景以 OpenCV 擷取輪廓與量測。</summary>
    private void Find()
    {
        if (_source is not Source source) return;
        int cutoff = Integer(_threshold);
        if (cutoff is < 0 or > 255) throw new ArgumentException("輪廓門檻須在 0 至 255 之間。");
        var mode = _foreground.SelectedIndex == 0 ? ThresholdMode.Binary : ThresholdMode.BinaryInverse;
        bool linkRuns = UseLinkRuns;
        bool hierarchy = _retrieval.SelectedIndex < 5;
        var retrieval = linkRuns ? ContourRetrieval.CComp :
            hierarchy ? (ContourRetrieval)_retrieval.SelectedIndex : ContourRetrieval.List;
        var approximation = (ContourApproximation)(_approximation.SelectedIndex + 1);
        var overlayMode = (ContourOverlayMode)_overlayMode.SelectedIndex;
        double epsilon = overlayMode == ContourOverlayMode.ClosedApproximation ? ReadEpsilon() : 0;
        var fitMode = (ContourFitMode)_fitMode.SelectedIndex;
        ContourDistance distance = ReadDistance();
        double param = fitMode == ContourFitMode.Line ? ReadLineParameter(_lineParam) : 0;
        double reps = fitMode == ContourFitMode.Line ? ReadLineParameter(_lineReps) : 0.01;
        double aeps = fitMode == ContourFitMode.Line ? ReadLineParameter(_lineAeps) : 0.01;
        bool showCentroid = _showCentroid.Checked;
        Work("正在擷取與量測輪廓…", () => Analyze(source, cutoff, mode, retrieval, approximation, linkRuns, hierarchy,
            overlayMode, epsilon, fitMode, distance, param, reps, aeps, showCentroid), value =>
        {
            _analysis?.Dispose();
            _analysis = value;
            _table.VirtualListSize = value.Contours.Length;
            _table.Invalidate();
            _overlay.SetImage(value.Overlay);
            _previews.SelectedIndex = 1;
            string summary = hierarchy ?
                $"{value.Contours.Length} 個輪廓，{value.Contours.Count(item => item.Parent < 0)} 個無父層。" :
                $"{value.Contours.Length} 個輪廓（未計算階層）。";
            if (fitMode != ContourFitMode.None)
            {
                int complete = value.Features.Count(item => item.FitStatus == "完成");
                int unavailable = value.Features.Length - complete;
                summary += $" {FitModeName(fitMode)}：{complete} 個完成，{unavailable} 個無法擬合。";
            }
            Status.Text = summary;
            UpdateButtons();
        });
    }

    /// <summary>從灰階樣本產生獨立前景遮罩，原圖及來源樣本保持原樣。</summary>
    private static Analysis Analyze(Source source, int cutoff, ThresholdMode mode,
        ContourRetrieval retrieval, ContourApproximation approximation, bool linkRuns, bool hierarchy,
        ContourOverlayMode overlayMode, double epsilon, ContourFitMode fitMode, ContourDistance distance,
        double param, double reps, double aeps, bool showCentroid)
    {
        using var mask = NativeVision.ThresholdRaw(source.Gray, cutoff, 255, mode).Image
            ?? throw new InvalidOperationException("無法建立輪廓遮罩。");
        ContourResult[] contours = hierarchy
            ? ContourAnalysis.Find(mask, retrieval, approximation, linkRuns: linkRuns)
            : ContourAnalysis.FindWithoutHierarchy(mask, retrieval, approximation, linkRuns: linkRuns);
        ContourPoint[][] derived = contours.Select(contour =>
            ContourDerivedGeometry.Create(contour.Points, overlayMode, epsilon)).ToArray();
        ContourFeatureResult[] features = contours.Select(contour =>
            ContourFeatureAnalysis.Analyze(contour.Points, fitMode, distance, param, reps, aeps)).ToArray();
        var overlay = (Bitmap)source.Picture.Clone();
        try
        {
            using var graphics = Graphics.FromImage(overlay);
            graphics.SmoothingMode = SmoothingMode.None;
            using var outer = new Pen(Color.Cyan);
            using var inner = new Pen(Color.Orange);
            using var outerPoint = new SolidBrush(Color.Cyan);
            using var innerPoint = new SolidBrush(Color.Orange);
            Color derivedColor = overlayMode switch
            {
                ContourOverlayMode.ConvexHull => Color.Lime,
                ContourOverlayMode.ClosedApproximation => Color.Magenta,
                ContourOverlayMode.MinimumAreaRectangle => Color.Yellow,
                _ => Color.Transparent
            };
            using var derivedPen = new Pen(derivedColor);
            using var derivedPoint = new SolidBrush(derivedColor);
            using var fitLinePen = new Pen(Color.LimeGreen);
            using var fitEllipsePen = new Pen(Color.DodgerBlue);
            using var centroidPen = new Pen(Color.HotPink);
            for (int index = 0; index < contours.Length; index++)
            {
                ContourResult contour = contours[index];
                Pen pen = contour.Parent < 0 ? outer : inner;
                Point[] points = contour.Points as Point[] ?? contour.Points.ToArray();
                if (points.Length >= 3) graphics.DrawPolygon(pen, points);
                else if (points.Length == 2) graphics.DrawLine(pen, points[0], points[1]);
                else if (points.Length == 1)
                    graphics.FillRectangle(contour.Parent < 0 ? outerPoint : innerPoint, points[0].X, points[0].Y, 1, 1);

                DrawDerived(graphics, derivedPen, derivedPoint, derived[index]);
                ContourFeatureResult feature = features[index];
                if (feature.Line is ContourFittedLine line)
                    ContourFitDrawing.DrawLine(graphics, line, overlay.Size, fitLinePen);
                if (feature.Ellipse is ContourRotatedRect ellipse)
                    ContourFitDrawing.DrawEllipse(graphics, ellipse, fitEllipsePen);
                if (showCentroid && feature.Centroid is ContourPoint centroid)
                    ContourFitDrawing.DrawCentroid(graphics, centroid, centroidPen, 4);
            }
            return new Analysis(contours, derived, overlayMode, features, fitMode,
                new ContourFitSettings(fitMode, distance, param, reps, aeps), showCentroid, overlay);
        }
        catch
        {
            overlay.Dispose();
            throw;
        }
    }

    /// <summary>只組合目前可見的量測列，編號與 CSV 一樣從零起算。</summary>
    private void ReadRow(object? sender, RetrieveVirtualItemEventArgs args)
    {
        int index = args.ItemIndex;
        if (_analysis is not Analysis current || (uint)index >= current.Contours.Length)
        {
            args.Item = new ListViewItem("");
            return;
        }
        ContourResult item = current.Contours[index];
        ContourFeatureResult feature = current.Features[index];
        args.Item = new ListViewItem([Number(index), item.Parent < 0 ? "—" : Number(item.Parent),
            Number(item.Area), Number(item.Perimeter), Number(item.Points.Count),
            feature.Centroid is ContourPoint centroid ? Number(centroid.X) : "—",
            feature.Centroid is ContourPoint center ? Number(center.Y) : "—", feature.FitStatus]);
    }

    /// <summary>以固定文化顯示編號及面積，避免地區設定改變數字判讀。</summary>
    private static string Number(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>顯示目前所選擬合的使用者可讀名稱。</summary>
    private static string FitModeName(ContourFitMode mode) => mode switch
    {
        ContourFitMode.Line => "直線擬合",
        ContourFitMode.EllipseStandard => "橢圓標準擬合",
        ContourFitMode.EllipseAms => "橢圓 AMS 擬合",
        ContourFitMode.EllipseDirect => "橢圓 Direct 擬合",
        _ => "無擬合"
    };

    /// <summary>明確映射 OpenCV 支援的直線距離，略過本版不支援的 DIST_C。</summary>
    private ContourDistance ReadDistance() => _lineDistance.SelectedItem?.ToString() switch
    {
        "L1" => ContourDistance.L1,
        "L2" => ContourDistance.L2,
        "L12" => ContourDistance.L12,
        "Fair" => ContourDistance.Fair,
        "Welsch" => ContourDistance.Welsch,
        "Huber" => ContourDistance.Huber,
        _ => throw new ArgumentException("請選擇有效的直線距離類型。")
    };

    /// <summary>驗證並讀取非負有限的直線距離或收斂刻度。</summary>
    private static double ReadLineParameter(TextBox field)
    {
        if (!double.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
            !double.IsFinite(value) || value < 0 || value >= float.MaxValue)
            throw new ArgumentException($"{field.AccessibleName}須為可由 Float32 表示的有限非負數值。");
        return value;
    }

    /// <summary>只允許有限且符合 OpenCV epsilon 範圍的封閉輪廓簡化誤差。</summary>
    private double ReadEpsilon()
    {
        if (!double.TryParse(_epsilon.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double epsilon) ||
            !double.IsFinite(epsilon) || epsilon is < 0 or >= 1e30)
            throw new ArgumentException("封閉簡化 epsilon 須為 0 至小於 1e30 的有限數值。");
        return epsilon;
    }

    /// <summary>以選定幾何的原圖座標繪出封閉線段或退化點。</summary>
    private static void DrawDerived(Graphics graphics, Pen pen, Brush point, ContourPoint[] vertices)
        => ContourOverlayDrawing.Draw(graphics, pen, point, vertices);

    /// <summary>將原尺寸的輪廓疊圖寫至獨立路徑。</summary>
    private void SavePng() => SaveResult("PNG 影像|*.png", "輪廓疊圖.png",
        (path, source, result) => ImageFiles.Save(result.Overlay, path, source.Path));

    /// <summary>匯出輪廓量測和原始點座標，保留父子及同層索引。</summary>
    private void SaveCsv() => SaveResult("CSV 檔案|*.csv", "輪廓量測.csv",
        (path, source, result) => Csv.Write(path,
            ContourCsv.Rows(result.Contours, result.Derived, result.OverlayMode, result.Features,
                result.FitMode, result.FitSettings), source.Path));

    /// <summary>使用共用另存入口，在寫出期間保留當前來源及分析結果。</summary>
    private void SaveResult(string filter, string filename, Action<string, Source, Analysis> write)
    {
        if (_source is not Source source || _analysis is not Analysis result) return;
        string? path = Ui.SaveFile(filter, filename, this);
        if (path is null) return;
        if (!string.Equals(Path.GetExtension(path), Path.GetExtension(filename), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"請使用 {Path.GetExtension(filename)} 副檔名。");
        Work("正在匯出輪廓結果…", () => { write(path, source, result); return path; },
            file => Status.Text = $"已匯出 {Path.GetFileName(file)}。");
    }

    /// <summary>釋放輪廓分頁保留的來源影像、灰階與疊圖。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _source?.Dispose();
            _analysis?.Dispose();
        }
        base.Dispose(disposing);
    }
}
