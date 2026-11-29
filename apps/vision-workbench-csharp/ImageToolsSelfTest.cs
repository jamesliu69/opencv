namespace VisionWorkbench;

/// <summary>以實際處理文件與 GDI+ 重繪驗證兩頁核心邏輯，不開啟檔案對話框。</summary>
internal static class ImageToolsSelfTest
{
    /// <summary>供工作台共用自我檢查入口執行參數、直方圖、復原及標註測試。</summary>
    internal static void Run()
    {
        RunProcessing(); RunAnnotations();
    }

    /// <summary>檢查參數拒絕、RGB／灰階分箱、串接、十步復原及失敗不改動文件。</summary>
    internal static void RunProcessing()
    {
        Require(ImageToolsOperations.All.Select(operation => operation.Id).SequenceEqual(Enumerable.Range(0, 27)), "既有及新增原生操作編號");
        Reject(() => ImageToolsOperations.Arguments(ImageToolsOperations.All[11], [2], new Size(3, 1), null));
        Reject(() => ImageToolsOperations.Arguments(ImageToolsOperations.All[13], [200, 100], new Size(3, 1), null));
        Reject(() => ImageToolsOperations.Arguments(ImageToolsOperations.All[10], [double.NaN], new Size(3, 1), null));
        Reject(() => ImageToolsOperations.Arguments(ImageToolsOperations.All[1], [10000, 10000], new Size(3, 1), null));
        Reject(() => ImageToolsOperations.Arguments(ImageToolsOperations.All[0], [], new Size(3, 1), new Rectangle(2, 0, 2, 1)));
        Reject(() => ImageToolsOperations.Arguments(ImageToolsOperations.All[17], [3, 1.5, 0], new Size(3, 1), null));
        using var image = new Bitmap(3, 1);
        image.SetPixel(0, 0, Color.Blue); image.SetPixel(1, 0, Color.Lime); image.SetPixel(2, 0, Color.Red);
        ImageHistogram rgb = ImageHistogram.Calculate(image, true);
        Require(rgb.Channels.Select(channel => channel.Name).SequenceEqual(["R", "G", "B"]), "RGB 通道順序");
        Require(rgb.Channels.All(channel => channel.Bins[255] == 1 && channel.Bins[0] == 2), "RGB 精確分箱");
        ImageHistogram gray = ImageHistogram.Calculate(image, false);
        Require(gray.Channels.Length == 1 && gray.Channels[0].Bins[29] == 1
            && gray.Channels[0].Bins[150] == 1 && gray.Channels[0].Bins[76] == 1, "OpenCV 灰階分箱");
        Require(gray.Rows().Count() == 257, "CSV 標頭與 256 亮度列");
        using var document = new ImageProcessingDocument();
        document.Load(image, null, false);
        document.Apply(ImageToolsOperations.All[0], [], new Rectangle(1, 0, 2, 1), false);
        document.Apply(ImageToolsOperations.All[7], [], null, false);
        Require(document.Current?.Size == new Size(2, 1) && document.Current.GetPixel(0, 0).R == 150, "裁切後串接灰階");
        document.Undo(false);
        Require(document.Current?.GetPixel(0, 0).ToArgb() == Color.Lime.ToArgb(), "復原至裁切後彩色像素");
        document.Reset(false);
        Require(document.Current?.Size == image.Size && document.HistoryCount == 0, "還原原圖並清空步驟");
        for (int step = 0; step < 12; step++) document.Apply(ImageToolsOperations.All[8], [], null, false);
        Require(document.HistoryCount == 10, "僅保留最近十步");
        Bitmap? previous = document.Current;
        Reject(() => document.Apply(ImageToolsOperations.All[12], [4], null, false));
        Require(ReferenceEquals(previous, document.Current) && document.HistoryCount == 10, "無效操作保留結果與歷程");
        for (int step = 0; step < 10; step++) document.Undo(false);
        Require(document.HistoryCount == 0 && document.Current?.GetPixel(0, 0).ToArgb() == Color.Blue.ToArgb(), "十步復原的像素");
        Require(image.GetPixel(0, 0).ToArgb() == Color.Blue.ToArgb()
            && document.Original?.GetPixel(0, 0).ToArgb() == Color.Blue.ToArgb(), "原圖從未改寫");
    }

    /// <summary>用可預期的小影像驗證門檻、結構元素及形態學的所有新增選項。</summary>
    internal static void RunThresholdAndMorphology()
    {
        using var document = new ImageProcessingDocument();
        using var strip = new Bitmap(7, 1);
        byte[] levels = [0, 0, 0, 0, 0, 127, 255];
        for (int x = 0; x < levels.Length; x++) strip.SetPixel(x, 0, Color.FromArgb(levels[x], levels[x], levels[x]));
        byte[][] fixedRows = [
            [0, 0, 0, 0, 0, 0, 201], [201, 201, 201, 201, 201, 201, 0],
            [0, 0, 0, 0, 0, 127, 127], [0, 0, 0, 0, 0, 0, 255], [0, 0, 0, 0, 0, 127, 0]
        ];
        for (int mode = 0; mode < fixedRows.Length; mode++)
        {
            document.Load(strip, null, false);
            Require(document.MeasureThreshold(ImageToolsOperations.All[14], [127, mode, 201]) == 127
                && document.Apply(ImageToolsOperations.All[14], [127, mode, 201], null, false) == 127,
                "固定門檻量測與套用須回傳相同數值");
            Require(Enumerable.Range(0, levels.Length).Select(x => document.Current!.GetPixel(x, 0).R)
                .SequenceEqual(fixedRows[mode]), $"固定門檻模式 {mode} 的精確像素");
        }
        strip.SetPixel(5, 0, Color.Black);
        foreach (var (operation, threshold) in new[] { (15, (byte)0), (24, (byte)2) })
        {
            byte[] high = [201, 0, threshold, 255, 0];
            for (int mode = 0; mode < high.Length; mode++)
            {
                document.Load(strip, null, false);
                var before = document.Current;
                var histogram = document.Histogram;
                var definition = ImageToolsOperations.All[operation];
                Require(document.MeasureThreshold(definition, [mode, 201]) == threshold
                    && ReferenceEquals(before, document.Current) && ReferenceEquals(histogram, document.Histogram)
                    && document.HistoryCount == 0, "只量測門檻保留影像、直方圖及歷程");
                Require(document.Apply(definition, [mode, 201], null, false) == threshold, "自動門檻套用回傳實際數值");
                Require(document.Current!.Size == strip.Size
                    && Enumerable.Range(0, 6).All(x => document.Current.GetPixel(x, 0).R == (mode == 1 ? 201 : 0))
                    && document.Current.GetPixel(6, 0).R == high[mode], $"自動門檻 {operation} 模式 {mode} 的精確像素");
                var processed = document.Current;
                _ = document.MeasureThreshold(definition, [mode, 201]);
                Require(ReferenceEquals(processed, document.Current) && document.HistoryCount == 1,
                    "量測後應保留已存在的復原步驟");
                document.Undo(false);
                Require(ReferenceEquals(before, document.Current), "量測後仍能復原至前一張影像");
            }
        }
        using var spot = new Bitmap(9, 9);
        using (Graphics graphics = Graphics.FromImage(spot)) graphics.Clear(Color.Black);
        spot.SetPixel(4, 4, Color.White);
        Reject(() => document.MeasureThreshold(ImageToolsOperations.All[16], [3, 0, 0, 201]));
        for (int mode = 0; mode < 4; mode++)
        {
            document.Load(spot, null, false);
            document.Apply(ImageToolsOperations.All[16], [3, 0, mode, 201], null, false);
            bool inverse = mode is 2 or 3;
            Require(document.Current!.GetPixel(0, 0).R == (inverse ? 201 : 0)
                && document.Current.GetPixel(4, 4).R == (inverse ? 0 : 201), $"自適應模式 {mode} 的背景與亮點");
            document.Apply(ImageToolsOperations.All[16], [3, 1, mode, 201], null, false);
            Require(document.HistoryCount == 2, "可串接自適應門檻");
        }
        using var nearSpot = new Bitmap(spot);
        nearSpot.SetPixel(3, 3, Color.FromArgb(20, 20, 20));
        foreach (int method in new[] { 0, 1 })
        {
            document.Load(nearSpot, null, false);
            document.Apply(ImageToolsOperations.All[16], [3, 10, method, 201], null, false);
            Require(document.Current!.GetPixel(3, 3).R == (method == 0 ? 201 : 0), $"Gaussian 與平均值方法 {method} 可區分");
        }
        int[] areas = [25, 9, 17, 13];
        for (int shape = 0; shape < areas.Length; shape++)
        {
            foreach (var (operation, whitePixels) in new[] { (17, 0), (18, areas[shape]), (19, 0),
                (20, 1), (21, areas[shape]), (22, 1), (23, 0) })
            {
                document.Load(spot, null, false);
                document.Apply(ImageToolsOperations.All[operation], [5, 1, shape], null, false);
                Require(document.Current!.Size == spot.Size && document.Histogram!.Channels[0].Bins[255] == whitePixels,
                    $"形態學 {operation} 結構 {shape} 的白像素數");
                document.Undo(false);
                Require(document.Histogram!.Channels[0].Bins[255] == 1 && spot.GetPixel(4, 4).ToArgb() == Color.White.ToArgb(),
                    "形態學可復原並保留來源亮點");
            }
        }
        Reject(() => document.Apply(ImageToolsOperations.All[21], [5, 1, 4], null, false));
        Reject(() => document.Apply(ImageToolsOperations.All[14], [127, 1.5, 255], null, false));
        Reject(() => document.Apply(ImageToolsOperations.All[16], [4, 0, 1, 255], null, false));
        document.Load(spot, null, false);
        document.Apply(ImageToolsOperations.All[18], [3, 2, 0], null, false);
        Require(document.Histogram!.Channels[0].Bins[255] == 25 && document.Current!.GetPixel(2, 2).R == 255
            && document.Current.GetPixel(1, 2).R == 0, "矩形膨脹兩次的範圍");
        using var legacyThreshold = NativeVision.Process(strip, 14, 127);
        using var legacyAdaptive = NativeVision.Process(spot, 16, 3, 0);
        using var legacyDilation = NativeVision.Process(spot, 18, 3, 1);
        Require(legacyThreshold.GetPixel(6, 0).R == 255 && legacyAdaptive.GetPixel(4, 4).R == 255
            && legacyDilation.GetPixel(3, 3).R == 255, "未指定新增參數的橋接呼叫沿用 255 亮度與矩形核");
        try
        {
            using var invalid = NativeVision.Process(spot, 18, 3, 1, 4);
            throw new InvalidOperationException("原生橋接接受了無效結構元素。");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("kernel shape", StringComparison.Ordinal)) { }
    }

    /// <summary>檢查所有圖形及中文的像素重繪、不可變座標、清除復原與重做分支。</summary>
    internal static void RunAnnotations()
    {
        Reject(() => ImageAnnotationDocument.CreateBlank(0, 10));
        Reject(() => ImageAnnotationDocument.CreateBlank(10000, 10000));
        using Bitmap original = ImageAnnotationDocument.CreateBlank(160, 120);
        var shapes = new[]
        {
            new ImageAnnotation(ImageAnnotationTool.Freehand, [new(5, 5), new(15, 15)], Color.Blue, 2),
            new ImageAnnotation(ImageAnnotationTool.Line, [new(20, 5), new(40, 20)], Color.Lime, 2),
            new ImageAnnotation(ImageAnnotationTool.Arrow, [new(45, 5), new(65, 20)], Color.Red, 2),
            new ImageAnnotation(ImageAnnotationTool.Rectangle, [new(70, 5), new(95, 30)], Color.FromArgb(220, 40, 20), 2, true),
            new ImageAnnotation(ImageAnnotationTool.Ellipse, [new(100, 5), new(125, 30)], Color.Yellow, 2),
            new ImageAnnotation(ImageAnnotationTool.Polygon, [new(130, 5), new(155, 5), new(145, 30)], Color.Magenta, 2, true),
            new ImageAnnotation(ImageAnnotationTool.Text, [new(5, 50)], Color.White, 2, text: "繁體中文\n第二行")
        };
        foreach (ImageAnnotation shape in shapes)
        {
            using var single = new ImageAnnotationDocument(original);
            single.Add(shape);
            using Bitmap rendered = single.Render();
            Require(HasColoredPixel(rendered), $"{shape.Tool} 產生原圖尺寸像素");
        }
        using var document = new ImageAnnotationDocument(original);
        foreach (ImageAnnotation shape in shapes) document.Add(shape);
        using (Bitmap rendered = document.Render())
        {
            Require(rendered.Size == original.Size, "匯出維持原圖尺寸");
            Require(rendered.GetPixel(80, 15).ToArgb() == Color.FromArgb(220, 40, 20).ToArgb(), "矩形內部填色");
            Require(rendered.GetPixel(145, 15).ToArgb() == Color.Magenta.ToArgb(), "多邊形內部填色");
        }
        Require(!HasColoredPixel(original), "標註不會修改原始像素");
        document.Clear(); Require(document.Annotations.Count == 0, "清除全部標註");
        document.Undo(); Require(document.Annotations.Count == 7, "清除可復原");
        document.Redo(); Require(document.Annotations.Count == 0, "清除可重做");
        document.Undo(); document.Undo(); document.Add(shapes[0]);
        Require(!document.CanRedo && document.Annotations.Count == 7, "新增分支清除重做歷程");
        var points = new[] { new Point(1, 1), new Point(3, 3) };
        var copied = new ImageAnnotation(ImageAnnotationTool.Line, points, Color.Red, 1);
        points[0] = new Point(99, 99);
        Require(copied.Points[0] == new Point(1, 1), "提交座標不受外部修改");
        Reject(() => document.Add(new ImageAnnotation(ImageAnnotationTool.Polygon, [new(1, 1), new(2, 2)], Color.Red, 1)));
        Reject(() => document.Add(new ImageAnnotation(ImageAnnotationTool.Line, [new(1, 1), new(2, 2)], Color.Red, 0)));
    }

    /// <summary>以小型測試影像逐像素判斷圖形或中文是否確實寫入。</summary>
    private static bool HasColoredPixel(Bitmap image)
    {
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                if ((image.GetPixel(x, y).ToArgb() & 0xffffff) != 0) return true;
        return false;
    }

    /// <summary>驗證無效輸入在執行原生操作或配置大影像之前被拒絕。</summary>
    private static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("影像工具自我檢查失敗：無效輸入未被拒絕。");
    }

    /// <summary>以可辨識訊息回報核心行為的反例。</summary>
    private static void Require(bool condition, string behavior)
    {
        if (!condition) throw new InvalidOperationException($"影像工具自我檢查失敗：{behavior}。");
    }
}
