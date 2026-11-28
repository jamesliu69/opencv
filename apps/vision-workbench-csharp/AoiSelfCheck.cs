using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;

namespace VisionWorkbench;

/// <summary>以合成影像驗證 AOI 原生判定、配方互通、報表及來源保護。</summary>
internal static class AoiSelfCheck
{
    /// <summary>從正常核心入口執行可重跑且不需要相機或顯示器的檢查。</summary>
    internal static void Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"workbench-aoi-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            Segmentation();
            Registration();
            RecipesAndBatch(directory);
            using var difference = new AoiDifferencePane();
            using var inspection = new AoiInspectionPane();
            using var batch = new AoiBatchPane();
            Assert(inspection.CurrentRecipe().Alignment == "translation", "UI defaults");
            Console.WriteLine("AOI self-check passed: segmentation, registration, recipe v1, batch, CSV, charts, source protection, panes.");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>確認亮暗分割、ROI、真實面積、毫米換算及形態學開運算。</summary>
    private static void Segmentation()
    {
        using var image = new Bitmap(100, 100, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(image))
        {
            graphics.Clear(Color.Black);
            graphics.FillRectangle(Brushes.White, 5, 10, 10, 20);
            graphics.FillRectangle(Brushes.White, 40, 60, 30, 15);
        }
        var recipe = new AoiRecipe { Mode = "bright", Threshold = 100, MinArea = 4, MinCount = 2, MaxCount = 2,
            PixelsPerMm = 2, Rois = [[2, 4, 28, 31], [35, 40, 55, 50]] };
        string before = Pixels(image);
        using (var result = AoiEngine.Inspect(image, recipe))
        {
            Assert(result.Passed && result.Items.Length == 2, "bright count");
            Assert(result.Items[0] == new AoiFinding(1, 5, 10, 10, 20, 200, 2), "first component");
            Assert(result.Items[1] == new AoiFinding(2, 40, 60, 30, 15, 450, 2), "second component");
            Assert(result.Items[0].WidthMm == 5 && result.Items[0].HeightMm == 10 && result.Items[0].AreaMm2 == 50, "metric dimensions");
        }
        Assert(Pixels(image) == before, "source unchanged");
        Assert(AoiReports.Length(Point.Empty, new Point(3, 4)) == 5, "ruler length");
        using var darkImage = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(darkImage)) { graphics.Clear(Color.White); graphics.FillRectangle(Brushes.Black, 4, 6, 8, 9); }
        using (var dark = AoiEngine.Inspect(darkImage, new AoiRecipe { Mode = "dark", Threshold = 127, MinArea = 1, MaxCount = 1 }))
            Assert(dark.Passed && dark.Items.Single().Area == 72, "dark component");
        using var noise = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(noise)) { graphics.Clear(Color.Black); graphics.FillRectangle(Brushes.White, 10, 10, 4, 4); }
        noise.SetPixel(2, 2, Color.White);
        using (var opened = AoiEngine.Inspect(noise, new AoiRecipe { Mode = "bright", Threshold = 100, MinArea = 1, MaxCount = 1, Morphology = "open" }))
            Assert(opened.Passed && opened.Items.Single().Area == 16, "morphological opening");
        using (var rejected = AoiEngine.Inspect(image, new AoiRecipe { Mode = "bright", Threshold = 100, MinArea = 4, MaxCount = null, MaxItemArea = 300 }))
            Assert(!rejected.Passed, "area acceptance");
    }

    /// <summary>確認整數平移、差異門檻、ROI 裁切、色彩通道及小角度配準。</summary>
    private static void Registration()
    {
        using var reference = Texture();
        using var shifted = Shift(reference, 7, -5);
        string original = Pixels(reference);
        using (var normal = AoiEngine.Compare(reference, shifted, null, 0, 1))
            Assert(normal.Items.Length == 0 && normal.Dx == 7 && normal.Dy == -5 && normal.Response >= .8, "exact translation");
        using var damaged = (Bitmap)reference.Clone();
        for (int y = 70; y < 90; y++)
            for (int x = 90; x < 110; x++)
            {
                Color pixel = damaged.GetPixel(x, y);
                damaged.SetPixel(x, y, Color.FromArgb(pixel.R, pixel.G, pixel.B ^ 128));
            }
        using var moved = Shift(damaged, 7, -5);
        using (var defect = AoiEngine.Compare(reference, moved, null, 40, 1))
            Assert(defect.Items.Single() == new AoiFinding(1, 90, 70, 20, 20, 400, null), "color defect reference coordinates");
        using (var clipped = AoiEngine.Compare(reference, moved, new Rectangle(100, 80, 50, 50), 40, 1))
            Assert(clipped.Items.Single() == new AoiFinding(1, 100, 80, 10, 10, 100, null), "ROI clipped pixel area");
        using (var threshold = AoiEngine.Compare(reference, moved, null, 128, 1)) Assert(threshold.Items.Length == 0, "strict threshold");
        using (var minimum = AoiEngine.Compare(reference, moved, null, 40, 401)) Assert(minimum.Items.Length == 0, "minimum area");
        using (var inspection = AoiEngine.Inspect(moved, new AoiRecipe { Rois = [[16, 16, 224, 224]], Threshold = 40, MinArea = 1 }, reference))
            Assert(!inspection.Passed && inspection.Items.Single().Area == 400, "inspection translation");
        Throws(() => { using var result = AoiEngine.Inspect(shifted, new AoiRecipe { Rois = [[0, 0, 224, 224]] }, reference); }, "invalid alignment border");
        using var blank = new Bitmap(32, 32);
        Throws(() => { using var result = AoiEngine.Compare(blank, blank, null, 20, 1); }, "blank alignment rejected");
        using var rotated = new Bitmap(256, 256);
        using (var graphics = Graphics.FromImage(rotated))
        {
            graphics.Clear(Color.Black);
            graphics.InterpolationMode = InterpolationMode.Bilinear;
            graphics.TranslateTransform(128 + 5, 128 - 3);
            graphics.RotateTransform(2);
            graphics.TranslateTransform(-128, -128);
            graphics.DrawImage(reference, 0, 0, 256, 256);
        }
        using (var rigid = AoiEngine.Inspect(rotated, new AoiRecipe { Alignment = "rigid", Rois = [[24, 24, 208, 208]], Threshold = 65, MinArea = 20 }, reference))
            Assert(rigid.Passed && rigid.Note.Contains("ECC", StringComparison.Ordinal), "rigid alignment");
        using (var fixedPosition = AoiEngine.Inspect(moved, new AoiRecipe { Alignment = "none", Threshold = 20, MinArea = 20 }, reference))
            Assert(!fixedPosition.Passed && fixedPosition.Note.Contains("固定", StringComparison.Ordinal), "fixed position");
        Assert(Pixels(reference) == original, "reference source unchanged");
    }

    /// <summary>確認配方可重載、單檔失敗不阻斷批次、CSV 保留明細與輸出防覆寫。</summary>
    private static void RecipesAndBatch(string directory)
    {
        string folder = Path.Combine(directory, "來源"); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "0損毀.png"), "broken");
        using var image = new Bitmap(80, 72);
        using (var graphics = Graphics.FromImage(image)) graphics.Clear(Color.Black);
        ImageFiles.Save(image, Path.Combine(folder, "1無缺陷.png"));
        using (var graphics = Graphics.FromImage(image)) graphics.FillRectangle(Brushes.White, 25, 20, 10, 8);
        ImageFiles.Save(image, Path.Combine(folder, "2單區.png"));
        using (var graphics = Graphics.FromImage(image)) graphics.FillRectangle(Brushes.White, 45, 35, 6, 6);
        ImageFiles.Save(image, Path.Combine(folder, "3兩區.png"));
        using var small = new Bitmap(20, 20);
        ImageFiles.Save(small, Path.Combine(folder, "4尺寸不合.png"));
        var recipe = new AoiRecipe { Mode = "bright", Rois = [[10, 10, 60, 50]], Threshold = 127, MinArea = 4, PixelsPerMm = 2 };
        string recipePath = Path.Combine(directory, "配方.json"); recipe.Save(recipePath);
        var reloaded = AoiRecipe.Load(recipePath);
        Assert(reloaded.Mode == "bright" && reloaded.Rois[0].SequenceEqual(recipe.Rois[0]) && reloaded.PixelsPerMm == 2, "recipe v1 roundtrip");
        foreach (string invalid in new[] { "{\"version\":1,\"threshold\":true}", "{\"version\":1,\"threshold\":20,\"threshold\":10}", "{\"version\":1,\"unknown\":1}", "{\"version\":2}", "{}" })
        {
            string bad = Path.Combine(directory, "bad.json"); File.WriteAllText(bad, invalid);
            Throws(() => AoiRecipe.Load(bad), "invalid recipe");
        }
        Throws(() => new AoiRecipe { Rois = [[0, 0, 5, 5], [4, 4, 5, 5]] }.Validate(), "overlapping ROI");
        var sources = ImageFiles.Folder(folder).ToDictionary(p => p, p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
        var results = AoiBatch.Inspect(folder, recipe, Path.Combine(directory, "unused.png"));
        Assert(results.Select(r => r.Status).SequenceEqual(new[] { "Error", "OK", "NG", "NG", "Error" }), "batch outcomes");
        Assert(results[2].Items.Single() == new AoiFinding(1, 25, 20, 10, 8, 80, 2), "batch coordinates");
        string summary = Path.Combine(directory, "summary.csv"), details = Path.Combine(directory, "details.csv");
        AoiBatch.ExportSummary(summary, results, recipePath);
        AoiBatch.ExportDetails(details, results, recipePath);
        Assert(File.ReadAllText(summary).Contains("總面積_mm2", StringComparison.Ordinal) && File.ReadAllText(details).Contains(",80,5,4,20,", StringComparison.Ordinal), "CSV metric rows");
        using var preview = AoiBatch.Preview(results[2], recipe, null);
        using var areaChart = AoiCharts.Draw(results, false);
        using var countChart = AoiCharts.Draw(results, true);
        Assert(areaChart.Width == 1000 && countChart.Height == 600, "chart size");
        ImageFiles.Save(areaChart, Path.Combine(directory, "area.png"));
        ImageFiles.Save(countChart, Path.Combine(directory, "count.png"));
        foreach (string path in sources.Keys.Append(recipePath))
        {
            Throws(() => AoiBatch.ExportSummary(path, results, recipePath), "summary source overwrite");
            Throws(() => AoiBatch.ExportDetails(path, results, recipePath), "details source overwrite");
        }
        Throws(() => ImageFiles.Save(preview, results[2].Path, results.Select(r => r.Path).ToArray()), "overlay source overwrite");
        Assert(sources.All(p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p.Key))) == p.Value), "batch sources unchanged");
        using (var changed = new Bitmap(80, 72)) ImageFiles.Save(changed, results[2].Path);
        Throws(() => { using var stale = AoiBatch.Preview(results[2], recipe, null); }, "changed-source preview");
        AoiReports.Ruler(Path.Combine(directory, "ruler.csv"), Point.Empty, new Point(3, 4), 2);
        Assert(File.ReadAllText(Path.Combine(directory, "ruler.csv")).Contains("0,0,3,4,5,2.5,2", StringComparison.Ordinal), "ruler CSV");
        string lockedFolder = Path.Combine(directory, "鎖定來源"); Directory.CreateDirectory(lockedFolder);
        using var texture = Texture();
        string referencePath = Path.Combine(directory, "基準圖.png"); ImageFiles.Save(texture, referencePath);
        string lockedPath = Path.Combine(lockedFolder, "1locked.png"); ImageFiles.Save(texture, lockedPath);
        ImageFiles.Save(texture, Path.Combine(lockedFolder, "2good.png"));
        using (var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var lockedResults = AoiBatch.Inspect(lockedFolder, new AoiRecipe(), referencePath);
            Assert(lockedResults.Select(r => r.Status).SequenceEqual(new[] { "Error", "OK" }), "locked image does not stop following file");
        }
    }

    /// <summary>建立有多方向紋理的固定合成樣本，讓配準不依賴外部圖片。</summary>
    private static Bitmap Texture()
    {
        var image = new Bitmap(256, 256, PixelFormat.Format24bppRgb);
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
            {
                int value = (int)(115 + 37 * Math.Sin(x / 7.0) + 31 * Math.Cos(y / 11.0) + 24 * Math.Sin((x + y) / 17.0));
                image.SetPixel(x, y, Color.FromArgb(value, value, value));
            }
        using var graphics = Graphics.FromImage(image);
        graphics.FillEllipse(Brushes.White, 35, 42, 28, 38);
        graphics.FillRectangle(Brushes.Black, 155, 140, 50, 25);
        graphics.DrawLine(Pens.White, 30, 200, 210, 50);
        return image;
    }

    /// <summary>用整數像素建立已知位移，空缺邊界填黑。</summary>
    private static Bitmap Shift(Bitmap source, int dx, int dy)
    {
        var image = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(image);
        graphics.Clear(Color.Black);
        graphics.DrawImageUnscaled(source, dx, dy);
        return image;
    }

    /// <summary>以固定順序比較像素，確認原生運算沒有修改來源。</summary>
    private static string Pixels(Bitmap image)
    {
        using var stream = new MemoryStream(); image.Save(stream, ImageFormat.Png);
        return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }

    /// <summary>檢查條件未成立時停止自檢並標示對應情境。</summary>
    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException($"AOI self-check failed: {name}");
    }

    /// <summary>錯誤設定與來源覆寫都必須明確拒絕。</summary>
    private static void Throws(Action action, string name)
    {
        try { action(); }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or System.Text.Json.JsonException or System.Runtime.InteropServices.ExternalException) { return; }
        throw new InvalidOperationException($"AOI self-check expected rejection: {name}");
    }
}
