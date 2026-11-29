using System.Drawing.Imaging;
using System.Text;

namespace VisionWorkbench;

internal static class WorkbenchVerification
{
    /// <summary>重用 Python 版測試的兩個固定 QR 圖樣，避免與待驗解碼器共用編碼器。</summary>
    private const string QrA = """
        111111100010101111111
        100000100000101000001
        101110101010001011101
        101110100000101011101
        101110100101101011101
        100000100111001000001
        111111101010101111111
        000000001010000000000
        111011111010111000100
        011110011111011111100
        111110100001001011111
        001010011111110100110
        101110111111001001000
        000000001000001110100
        111111101000100101110
        100000101000001101000
        101110101010101101111
        101110100011010011010
        101110101101011111001
        100000101001110110111
        111111101011011001001
        """;

    /// <summary>用在多碼圖及部分解碼驗收的第二個固定 QR 圖樣。</summary>
    private const string QrB = """
        111111101100101111111
        100000100100101000001
        101110101010101011101
        101110101001001011101
        101110101110001011101
        100000100000001000001
        111111101010101111111
        000000000110000000000
        111100101010010011101
        110100000010111110010
        011110100010101000011
        111001000010110011110
        101001111101000111001
        000000001010010010111
        111111100010011101001
        100000100001111100110
        101110100011001110011
        101110101000010100010
        101110101011010001000
        100000101001101010100
        111111101001100001110
        """;

    /// <summary>從實際 exe 呼叫各分頁的核心功能並記錄可重跑的結果。</summary>
    internal static int Run(string report, string? samples)
    {
        var results = new List<string>();
        var fixtures = Directory.CreateTempSubdirectory("影像工作台驗收-").FullName;
        Check(results, "Windows x64 與影像橋接", VerifyInterop);
        Check(results, "WinForms 工作分頁及影像座標", () => results.Add(VerifyTabs()));
        Check(results, "Unicode 輸入、CSV 與輸出保護", () => VerifyFiles(fixtures));
        Check(results, "QR 多碼、未解碼、壞檔與疊圖", () => VerifyQr(fixtures));
        Check(results, "AOI 配方、檢測、批次與報表", AoiSelfCheck.Run);
        Check(results, "OpenCV 輪廓、階層及幾何量測", ContourVerification.Run);
        Check(results, "影像處理與標註", ImageToolsSelfTest.Run);
        Check(results, "影像門檻及形態學的模式、像素與無效輸入", ImageToolsSelfTest.RunThresholdAndMorphology);
        Check(results, "OpenCV PNG 與 JPEG 編碼、像素及來源保護", () => VerifyImageEncoding(fixtures));
        Check(results, "OpenCV 16 位元、alpha、色序及讀取旗標", ImageReadVerification.Run);
        Check(results, "OpenCV 15 種原生深度的樣本往返", ImageReadVerification.VerifySampleDepths);
        Check(results, "OpenCV 原始 PNG 六種型別、alpha 往返及檔案保護", () => ImageReadVerification.RunOriginalPng(fixtures));
        Check(results, "OpenCV PNG 濾波、壓縮策略、緩衝及 1 位元黑白", PngEncodingVerification.Run);
        Check(results, "OpenCV 原生深度門檻、遮罩及只量測", RawThresholdVerification.Run);
        Check(results, "OpenCV 多深度形態學、錨點、邊界及 hit-or-miss", RawMorphologyVerification.Run);
        Check(results, "OpenCV 四種結構元素與空核心預設", RawMorphologyVerification.VerifyKernels);
        Check(results, "OpenCV 5 布林樣本及形態學", RawMorphologyVerification.VerifyBoolean);
        Check(results, "OpenCV 七種插值、縮放比例與原有指定尺寸", ResizeVerification.Run);
        Check(results, "影像處理自訂尺寸與倍率縮放的像素及復原", ResizeVerification.VerifyAdvancedDocument);
        Check(results, "OpenCV 原始樣本旋轉、翻轉與尺寸變化", OrientationVerification.Run);
        Check(results, "OpenCV 灰階、RGB 與透明色序轉換", ColorLayoutVerification.Run);
        Check(results, "OpenCV BGR565、BGR555、量化及單位元透明度", PackedColorVerification.Run);
        Check(results, "OpenCV HSV、HLS、全範圍色相及標記保護", HueColorVerification.Run);
        Check(results, "OpenCV XYZ、YCrCb、三通道 YUV 及演算法提示", ComponentColorVerification.Run);
        Check(results, "OpenCV 輪廓近似、凸包索引、旋轉矩形與極端整數", ContourGeometryVerification.Run);
        Check(results, "輪廓疊繪衍生幾何", ContourDerivedGeometryVerification.Run);
        Check(results, "輪廓矩與直線、橢圓擬合", ContourFeaturesVerification.Run);
        Check(results, "輪廓質心與擬合圖形", ContourFeatureDrawingVerification.Run);
        Check(results, "點線與封閉幾何、交點、布林運算及標註轉入", GeoVerification.Run);
        if (samples is not null)
        {
            Check(results, "棋盤校正、JSON 往返與去畸變", () => results.Add(CalibrationSelfCheck.Run(samples)));
        }

        File.WriteAllLines(report, results, new UTF8Encoding(true));
        return results.Any(line => line.StartsWith("FAIL", StringComparison.Ordinal)) ? 1 : 0;
    }

    /// <summary>逐項執行驗收，失敗時保留完整例外供排查。</summary>
    private static void Check(List<string> results, string name, Action verify)
    {
        try
        {
            verify();
            results.Add($"PASS {name}");
        }
        catch (Exception exception)
        {
            results.Add($"FAIL {name} {exception}");
        }
    }

    /// <summary>驗證原生橋接可往返像素並執行實際 OpenCV 影像變換。</summary>
    private static void VerifyInterop()
    {
        Require(Environment.Is64BitProcess, "預期 Windows x64 處理序。");
        using var bitmap = new Bitmap(17, 11, PixelFormat.Format24bppRgb);
        bitmap.SetPixel(2, 4, Color.FromArgb(16, 50, 128));
        using var handle = NativeImage.FromBitmap(bitmap);
        using var restored = handle.ToBitmap();
        Require(restored.GetPixel(2, 4).ToArgb() == bitmap.GetPixel(2, 4).ToArgb(), "原生影像往返應保留原像素。");
        using var inverted = NativeVision.Process(bitmap, 8);
        Require(inverted.GetPixel(2, 4).ToArgb() == Color.FromArgb(239, 205, 127).ToArgb(), "反相像素不符。");
        using var rotated = NativeVision.Process(bitmap, 2);
        Require(rotated.Size == new Size(11, 17), "旋轉後寬高應互換。");
        using var area = NativeVision.Process(bitmap, 0, 2, 4, 6, 5);
        Require(area.Size == new Size(6, 5) && area.GetPixel(0, 0).ToArgb() == restored.GetPixel(2, 4).ToArgb(),
            "裁切應使用來源像素座標。");
        Require(bitmap.GetPixel(2, 4).ToArgb() == restored.GetPixel(2, 4).ToArgb(), "處理不應改寫原圖。");
    }

    /// <summary>從實際 OpenCV 匯出入口驗證 PNG 無損、JPEG 參數、拒絕輸入與名稱保護。</summary>
    private static void VerifyImageEncoding(string fixtures)
    {
        using var image = new Bitmap(96, 64, PixelFormat.Format24bppRgb);
        Color background = Color.FromArgb(40, 100, 180);
        Color foreground = Color.FromArgb(210, 90, 60);
        using (var graphics = Graphics.FromImage(image))
        using (var brush = new SolidBrush(foreground))
        {
            graphics.Clear(background);
            graphics.FillRectangle(brush, 16, 16, 32, 32);
        }

        string rawPng = Path.Combine(fixtures, "編碼無壓縮.png");
        string compressedPng = Path.Combine(fixtures, "編碼壓縮.PNG");
        ImageFiles.SaveWithOpenCv(image, rawPng, 0, false);
        ImageFiles.SaveWithOpenCv(image, compressedPng, 9, false);
        Require(new FileInfo(compressedPng).Length < new FileInfo(rawPng).Length, "PNG 壓縮設定應影響輸出。");
        using (var decoded = new Bitmap(compressedPng))
        {
            Require(decoded.Size == image.Size && decoded.RawFormat.Guid == ImageFormat.Png.Guid, "PNG 格式及尺寸應一致。");
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                    Require(decoded.GetPixel(x, y).ToArgb() == image.GetPixel(x, y).ToArgb(), "PNG 應逐像素保真。");
        }

        string baseline = Path.Combine(fixtures, "基線 JPEG.jpeg");
        string progressive = Path.Combine(fixtures, "漸進 JPEG.jpg");
        string lowQuality = Path.Combine(fixtures, "低品質 JPEG.jpg");
        ImageFiles.SaveWithOpenCv(image, baseline, 100, false);
        ImageFiles.SaveWithOpenCv(image, progressive, 95, true);
        ImageFiles.SaveWithOpenCv(image, lowQuality, 0, false);
        using (var decoded = new Bitmap(lowQuality))
            Require(decoded.Size == image.Size && new FileInfo(lowQuality).Length < new FileInfo(baseline).Length,
                "最低 JPEG 品質應能解碼，且此測試圖應比最高品質小。");
        Require(File.ReadAllBytes(baseline).AsSpan().IndexOf(new byte[] { 0xff, 0xc0 }) >= 0
            && File.ReadAllBytes(progressive).AsSpan().IndexOf(new byte[] { 0xff, 0xc2 }) >= 0, "JPEG 應依選項使用基線或漸進掃描。");
        using (var decoded = new Bitmap(progressive))
        {
            Require(decoded.RawFormat.Guid == ImageFormat.Jpeg.Guid && decoded.Size == image.Size, "JPEG 格式及尺寸應一致。");
            foreach (Point point in new[] { new Point(2, 2), new Point(25, 25) })
            {
                Color expected = image.GetPixel(point.X, point.Y);
                Color actual = decoded.GetPixel(point.X, point.Y);
                Require(Math.Abs(expected.R - actual.R) <= 4 && Math.Abs(expected.G - actual.G) <= 4
                    && Math.Abs(expected.B - actual.B) <= 4, "JPEG 平坦色塊應在像素容差內。");
            }
        }

        string invalid = Path.Combine(fixtures, "錯誤參數.png");
        foreach (var (path, level, isProgressive) in new[] { (invalid, -1, false), (invalid, 10, false),
            (invalid, 3, true), (Path.ChangeExtension(invalid, ".jpg"), 101, false), (Path.ChangeExtension(invalid, ".tga"), 3, false) })
        {
            try { ImageFiles.SaveWithOpenCv(image, path, level, isProgressive); }
            catch (ArgumentException) when (!File.Exists(path)) { continue; }
            throw new InvalidOperationException("錯誤的編碼選項必須被拒絕，且不得建立輸出。");
        }
        byte[] before = File.ReadAllBytes(rawPng);
        try
        {
            ImageFiles.SaveWithOpenCv(image, rawPng, 9, false, rawPng);
            throw new InvalidOperationException("OpenCV 編碼不得覆寫來源影像。");
        }
        catch (IOException error) when (error.Message == "請選擇其他輸出路徑，以免覆寫來源。"
            && File.ReadAllBytes(rawPng).SequenceEqual(before)) { }
    }

    /// <summary>用實際 WinForms 視窗逐一切換分頁並驗證拖曳座標映射。</summary>
    private static string VerifyTabs()
    {
        using var form = new MainForm();
        form.Size = form.MinimumSize;
        form.Show();
        Application.DoEvents();
        string[] expected = ["QR 批次解碼", "AOI 影像差異", "單相機校正", "影像處理",
            "影像標註", "AOI 檢測量測", "AOI 批次報表", "幾何圖形運算", "AOI 輪廓分析"];
        Require(form.Workspaces.TabPages.Cast<TabPage>().Select(page => page.Text).SequenceEqual(expected),
            "工作台分頁名稱或順序不符。");
        var clickPoints = Enumerable.Range(0, expected.Length).Select(index =>
        {
            Rectangle header = form.Workspaces.GetTabRect(index);
            var center = new Point(header.Left + header.Width / 2, header.Top + header.Height / 2);
            Point client = form.PointToClient(form.Workspaces.PointToScreen(center));
            return $"{client.X},{client.Y}";
        }).ToArray();
        for (int index = 0; index < expected.Length; index++)
        {
            form.Workspaces.SelectedIndex = index;
            Application.DoEvents();
            var pane = form.Workspaces.TabPages[index].Controls[0];
            Require(pane.Visible && pane.Width > 0 && pane.Height > 0, $"分頁 {expected[index]} 尚未顯示。");
        }

        using var bitmap = new Bitmap(200, 100);
        using var imageView = new ImageView { Size = new Size(400, 400) };
        imageView.SetImage(bitmap);
        Require(imageView.ImagePoint(new Point(200, 200)) == new Point(100, 50), "畫面中央應映射至原圖中央。");
        Require(imageView.ImagePoint(new Point(200, 50)) is null, "留白範圍不得當成檢區起點。");
        Require(imageView.ImageBoundaryPoint(new Point(450, 350), clamp: true) == new Point(200, 100),
            "裁切矩形應能包含最後一列及最後一欄。");
        Require(imageView.ImageRectangle(new Rectangle(10, 20, 30, 40)) == new Rectangle(20, 140, 60, 80),
            "疊圖位置換算不符。");

        var busyPage = new TabPage();
        using var busyPane = new BusyTestPane();
        busyPage.Controls.Add(busyPane);
        form.Workspaces.TabPages.Add(busyPage);
        form.Close();
        Require(form.Visible && form.Workspaces.SelectedTab == busyPage, "背景作業進行中應留在主視窗。");
        busyPane.Finish();
        form.Close();
        Require(form.IsDisposed, "背景作業完成後應可正常關閉。");
        return "TAB-POINTS " + string.Join(' ', clickPoints);
    }

    /// <summary>驗證中文路徑、公式逸出及輸出到輸入同一路徑時會拒絕。</summary>
    private static void VerifyFiles(string fixtures)
    {
        string source = Path.Combine(fixtures, "原圖.png");
        using var bitmap = new Bitmap(4, 3);
        bitmap.SetPixel(2, 1, Color.Green);
        ImageFiles.Save(bitmap, source);
        using var reopened = ImageFiles.Open(source);
        Require(reopened.GetPixel(2, 1).ToArgb() == Color.Green.ToArgb(), "PNG 應保留像素。");
        string alpha = Path.Combine(fixtures, "半透明.png");
        using var transparent = new Bitmap(4, 3, PixelFormat.Format32bppArgb);
        transparent.SetPixel(2, 1, Color.FromArgb(80, 24, 96, 120));
        ImageFiles.Save(transparent, alpha);
        using var opaque = ImageFiles.Open(alpha);
        Require(opaque.GetPixel(2, 1).ToArgb() == Color.FromArgb(24, 96, 120).ToArgb(),
            "PNG 解碼應沿用 OpenCV 的 RGB，忽略透明度。");
        string rotated = Path.Combine(fixtures, "EXIF 方向.jpg");
        using var jpeg = new MemoryStream();
        bitmap.Save(jpeg, ImageFormat.Jpeg);
        byte[] encoded = jpeg.ToArray();
        byte[] orientation =
        [
            0xFF, 0xE1, 0x00, 0x22, 0x45, 0x78, 0x69, 0x66, 0, 0, 0x49, 0x49, 0x2A, 0, 8, 0, 0, 0,
            1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0
        ];
        File.WriteAllBytes(rotated, [.. encoded.AsSpan(0, 2), .. orientation, .. encoded.AsSpan(2)]);
        using var oriented = ImageFiles.Open(rotated);
        Require(oriented.Size == new Size(3, 4), "JPEG 解碼應套用 EXIF 方向。");
        byte[] original = File.ReadAllBytes(source);
        bool rejected = false;
        try
        {
            ImageFiles.Save(bitmap, source, source);
        }
        catch (IOException)
        {
            rejected = true;
        }

        Require(rejected && original.SequenceEqual(File.ReadAllBytes(source)), "覆寫輸入檔時應保護來源。");
        string report = Path.Combine(fixtures, "CSV 公式.csv");
        Csv.Write(report, [["欄位", "數值"], ["=2+2", -5], ["甲,乙", 17], ["＝2+2", 5]]);
        Require(File.ReadAllBytes(report).AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }),
            "CSV 應有 UTF-8 BOM。");
        Require(File.ReadAllLines(report).SequenceEqual(new[] { "欄位,數值", "'=2+2,-5", "\"甲,乙\",17", "'＝2+2,5" }),
            "CSV 應轉義可能執行的公式並保留負數。");
        using (var locked = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Require(OutputFile.SamePath(source, @"\\?\" + source),
                "Windows 路徑別名應識別成同一個受保護影像。");
            Csv.Write(report, [["鎖定的來源檔案依然能保留在報表"]], source);
        }

        Require(File.ReadAllText(report).Contains("鎖定的來源檔案", StringComparison.Ordinal),
            "來源遭其他程序鎖定時，既有批次報表仍應可更新。");
    }

    /// <summary>用同一組固定圖檢查標準 QR 解碼、錯誤和批次輸出。</summary>
    private static void VerifyQr(string fixtures)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixtures, "QR 影像")).FullName;
        using var single = new Bitmap(232, 232, PixelFormat.Format24bppRgb);
        using (var drawing = Graphics.FromImage(single))
        {
            drawing.Clear(Color.White);
            DrawQr(drawing, QrA, 0, 0);
        }

        using var multiple = new Bitmap(584, 312, PixelFormat.Format24bppRgb);
        using (var drawing = Graphics.FromImage(multiple))
        {
            drawing.Clear(Color.White);
            DrawQr(drawing, QrA, 40, 40);
            DrawQr(drawing, QrB, 312, 40);
        }

        using var blank = new Bitmap(240, 240, PixelFormat.Format24bppRgb);
        using (var drawing = Graphics.FromImage(blank))
        {
            drawing.Clear(Color.White);
        }

        File.WriteAllText(Path.Combine(folder, "0_壞檔.png"), "Not a PNG.");
        ImageFiles.Save(single, Path.Combine(folder, "1_單碼.png"));
        ImageFiles.Save(multiple, Path.Combine(folder, "2_多碼.JPG"));
        ImageFiles.Save(blank, Path.Combine(folder, "3_空白.jpeg"));

        var results = QrScanner.ScanFolder(folder).ToArray();
        Require(results.Length == 4, "QR 批次應留下包含錯誤的逐檔結果。");
        Require(results[0].Status == "read_error", $"損壞影像應回報 read_error，實際 {results[0].Status}。");
        Require(results[1].Hits.Single().Text == "VISION-QR-A", "單碼內容不符。");
        Require(results[2].Hits.Select(hit => hit.Text).Order().SequenceEqual(new[] { "VISION-QR-A", "VISION-QR-B" }),
            "多碼圖應解出兩個固定內容。");
        Require(results[2].Hits.All(hit => hit.Corners.Length == 4) && results[3].Hits.Count == 0,
            "多碼須保留四角，空白圖須維持無碼。");
        using var overlay = QrScanner.Annotate(multiple, results[2]);
        Require(overlay.Size == multiple.Size, "定位標記圖應與來源同尺寸。");
        string report = Path.Combine(fixtures, "QR 報表.csv");
        QrScanner.Export(report, results);
        Require(File.ReadAllText(report).Contains("VISION-QR-B", StringComparison.Ordinal), "報表應包含解碼內容。");
    }

    /// <summary>將固定的黑白模組放大，每個模組保持整數像素。</summary>
    private static void DrawQr(Graphics graphics, string modules, int left, int top)
    {
        string[] rows = modules.Split('\n', StringSplitOptions.TrimEntries);
        const int scale = 8;
        const int quiet = 4;
        for (int y = 0; y < rows.Length; y++)
        {
            for (int x = 0; x < rows[y].Length; x++)
            {
                if (rows[y][x] == '1')
                {
                    graphics.FillRectangle(Brushes.Black, left + (x + quiet) * scale, top + (y + quiet) * scale, scale, scale);
                }
            }
        }
    }

    /// <summary>在觀察結果不符時回報具體的驗收條件。</summary>
    private static void Require(bool result, string message)
    {
        if (!result)
        {
            throw new InvalidOperationException(message);
        }
    }

    /// <summary>在關閉測試中模擬背景作業尚未完成的分頁。</summary>
    private sealed class BusyTestPane : UserControl, IWorkbenchActivity
    {
        /// <summary>保留測試分頁的背景工作狀態。</summary>
        private bool busy = true;

        /// <summary>讓主視窗依測試設定決定是否攔下關閉。</summary>
        bool IWorkbenchActivity.IsBusy => busy;

        /// <summary>將測試分頁切換為背景工作已完成。</summary>
        internal void Finish() => busy = false;
    }
}
