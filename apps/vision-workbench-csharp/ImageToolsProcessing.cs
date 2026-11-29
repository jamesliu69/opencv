using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;

namespace VisionWorkbench;

/// <summary>描述處理器表單的數值限制；具名選項以清單索引傳給原生處理器。</summary>
internal sealed record ImageParameter(string Label, double Default, double Minimum, double Maximum,
    bool Integer = false, bool Odd = false, string[]? Choices = null);

/// <summary>以固定原生 ID 連接繁中選單與原生 OpenCV 處理。</summary>
internal sealed record OperationDefinition(int Id, string Category, string Title, params ImageParameter[] Parameters)
{
    /// <summary>讓選單直接顯示操作名稱。</summary>
    public override string ToString() => Title;
}

/// <summary>保存可套用至目前影像的操作與參數定義。</summary>
internal static class ImageToolsOperations
{
    /// <summary>依 OpenCV ThresholdTypes 的順序列出五種像素輸出規則。</summary>
    private static readonly ImageParameter ThresholdMode = new("門檻模式", 0, 0, 4, true,
        Choices: ["二值", "反向二值", "截斷", "低值歸零", "高值歸零"]);
    /// <summary>二值類模式命中時的亮度；截斷及歸零模式依原像素與門檻決定。</summary>
    private static readonly ImageParameter ThresholdMaximum = new("二值輸出亮度", 255, 1, 255, true);
    /// <summary>清單索引對應 ResizeInterpolation，尺寸與比例縮放共用。</summary>
    private static readonly ImageParameter ResizeMode = new("縮放插值", (int)ResizeInterpolation.Linear, 0, 6, true,
        Choices: ["最近鄰", "線性", "立方", "面積", "Lanczos4", "精確線性", "精確最近鄰"]);
    /// <summary>共用置中、奇數邊長的結構元素及套用次數。</summary>
    private static readonly ImageParameter[] MorphologyParameters =
    [
        new("核心奇數 1～99", 3, 1, 99, true, true),
        new("次數 1～20", 1, 1, 20, true),
        new("結構元素", 0, 0, 3, true, Choices: ["矩形", "十字", "橢圓", "菱形"])
    ];

    /// <summary>操作順序就是 NativeVision.Process 的 ABI 編號。</summary>
    internal static readonly OperationDefinition[] All =
    [
        new(0, "幾何", "拖曳裁切"),
        new(1, "幾何", "指定尺寸縮放", new("寬度 px", 640, 1, 16384, true), new("高度 px", 480, 1, 16384, true)),
        new(2, "幾何", "順時針 90°"), new(3, "幾何", "逆時針 90°"), new(4, "幾何", "旋轉 180°"),
        new(5, "幾何", "左右翻轉"), new(6, "幾何", "上下翻轉"),
        new(7, "色彩與明暗", "灰階"), new(8, "色彩與明暗", "反相"),
        new(9, "色彩與明暗", "亮度與對比", new("亮度 −255～255", 0, -255, 255), new("對比 0～5", 1, 0, 5)),
        new(10, "色彩與明暗", "Gamma 校正", new ImageParameter("Gamma 0.05～10", 1, .05, 10)),
        new(11, "平滑與邊緣", "Gaussian 模糊", new ImageParameter("核心奇數 3～99", 3, 3, 99, true, true)),
        new(12, "平滑與邊緣", "中值模糊", new ImageParameter("核心奇數 3～99", 3, 3, 99, true, true)),
        new(13, "平滑與邊緣", "Canny 邊緣", new("低門檻 0～255", 100, 0, 255), new("高門檻 0～255", 200, 0, 255)),
        new(14, "二值化", "固定門檻", new("門檻 0～255", 127, 0, 255), ThresholdMode, ThresholdMaximum),
        new(15, "二值化", "Otsu 自動門檻", ThresholdMode, ThresholdMaximum),
        new(16, "二值化", "自適應門檻", new("區塊奇數 3～99", 11, 3, 99, true, true),
            new("偏移 C −255～255", 2, -255, 255), new("自適應方法與模式", 0, 0, 3, true,
                Choices: ["Gaussian 二值", "平均值二值", "Gaussian 反向二值", "平均值反向二值"]), ThresholdMaximum),
        new(17, "形態學", "侵蝕", MorphologyParameters),
        new(18, "形態學", "膨脹", MorphologyParameters),
        new(19, "形態學", "開運算", MorphologyParameters),
        new(20, "形態學", "閉運算", MorphologyParameters),
        new(21, "形態學", "形態學梯度", MorphologyParameters),
        new(22, "形態學", "頂帽", MorphologyParameters),
        new(23, "形態學", "黑帽", MorphologyParameters),
        new((int)ImageOperation.Triangle, "二值化", "Triangle 自動門檻", ThresholdMode, ThresholdMaximum),
        new((int)ImageOperation.ResizeWithInterpolation, "幾何", "自訂插值縮放",
            new("寬度 px", 640, 1, 16384, true), new("高度 px", 480, 1, 16384, true), ResizeMode),
        new((int)ImageOperation.ResizeByRatio, "幾何", "依比例縮放",
            new("水平倍率", 1, 0.001, 16384), new("垂直倍率", 1, 0.001, 16384), ResizeMode)
    ];

    /// <summary>在呼叫原生橋接前驗證參數，裁切採用目前結果的原圖座標。</summary>
    internal static double[] Arguments(OperationDefinition operation, IReadOnlyList<double> values, Size size, Rectangle? roi)
    {
        if (operation.Id == 0)
        {
            if (roi is not Rectangle area || area.Width <= 0 || area.Height <= 0 || area.X < 0 || area.Y < 0
                || area.Right > size.Width || area.Bottom > size.Height)
                throw new ArgumentException("裁切前請先在右側結果圖拖曳有效選區。");
            return [area.X, area.Y, area.Width, area.Height];
        }
        if (values.Count != operation.Parameters.Length) throw new ArgumentException("操作參數數量不正確。");
        var arguments = new double[4];
        for (int i = 0; i < values.Count; i++)
        {
            var parameter = operation.Parameters[i];
            double value = values[i];
            if (!double.IsFinite(value) || value < parameter.Minimum || value > parameter.Maximum
                || parameter.Integer && value != Math.Truncate(value) || parameter.Odd && value % 2 != 1)
                throw new ArgumentException($"{parameter.Label} 須在有效範圍內{(parameter.Odd ? "，且須為奇數" : "")}。");
            arguments[i] = value;
        }
        if (((ImageOperation)operation.Id is ImageOperation.Resize or ImageOperation.ResizeWithInterpolation)
            && arguments[0] * arguments[1] > 40_000_000)
            throw new ArgumentException("縮放後不可超過 4,000 萬像素。");
        if (operation.Id == 13 && arguments[0] > arguments[1])
            throw new ArgumentException("Canny 低門檻不可大於高門檻。");
        return arguments;
    }
}

/// <summary>以整數分箱統計灰階或 RGB 通道，避免大量同值像素喪失精度。</summary>
internal sealed class ImageHistogram
{
    /// <summary>各通道依 Gray 或 R、G、B 順序保存 256 個亮度分箱。</summary>
    internal (string Name, long[] Bins)[] Channels { get; }

    /// <summary>保存一次完成、後續不再修改的通道統計。</summary>
    private ImageHistogram((string Name, long[] Bins)[] channels) => Channels = channels;

    /// <summary>先用 OpenCV 轉灰階，或保留 RGB 像素，再以鎖定緩衝區逐列統計。</summary>
    internal static ImageHistogram Calculate(Bitmap source, bool rgb)
    {
        using Bitmap image = rgb ? ImageToolsRaster.Clone(source) : NativeVision.Process(source, 7);
        var channels = rgb
            ? new[] { ("R", new long[256]), ("G", new long[256]), ("B", new long[256]) }
            : new[] { ("Gray", new long[256]) };
        var data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var row = new byte[checked(image.Width * 3)];
            for (int y = 0; y < image.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, checked(y * data.Stride)), row, 0, row.Length);
                for (int x = 0; x < row.Length; x += 3)
                {
                    if (rgb)
                    {
                        channels[0].Item2[row[x + 2]]++;
                        channels[1].Item2[row[x + 1]]++;
                        channels[2].Item2[row[x]]++;
                    }
                    else channels[0].Item2[row[x]]++;
                }
            }
        }
        finally { image.UnlockBits(data); }
        return new ImageHistogram(channels);
    }

    /// <summary>匯出標頭及全部 256 個亮度的整數像素數。</summary>
    internal IEnumerable<IEnumerable<object?>> Rows()
    {
        yield return new object?[] { "亮度" }.Concat(Channels.Select(channel => (object?)channel.Name));
        for (int value = 0; value < 256; value++)
            yield return new object?[] { value }.Concat(Channels.Select(channel => (object?)channel.Bins[value]));
    }
}

/// <summary>管理來源、目前結果及最近十步；處理與直方圖成功後才提交狀態。</summary>
internal sealed class ImageProcessingDocument : IDisposable
{
    /// <summary>目前結果之前的影像由文件獨占，移出十步範圍後立即釋放。</summary>
    private readonly List<Bitmap> _history = [];
    /// <summary>原圖與結果使用獨立像素，重設不會與後續處理共用可寫記憶體。</summary>
    internal Bitmap? Original { get; private set; }
    /// <summary>目前結果由文件獨占，成功替換後才加入歷程或釋放。</summary>
    internal Bitmap? Current { get; private set; }
    /// <summary>來源完整路徑交給共用匯出入口防止覆寫。</summary>
    internal string? SourcePath { get; private set; }
    /// <summary>與目前結果及選取通道模式一致的完整分箱。</summary>
    internal ImageHistogram? Histogram { get; private set; }
    /// <summary>目前可復原的成功操作數量，上限十步。</summary>
    internal int HistoryCount => _history.Count;

    /// <summary>完整複製及統計成功後才替換原有文件。</summary>
    internal void Load(Bitmap source, string? path, bool rgb)
    {
        Bitmap original = ImageToolsRaster.Clone(source);
        Bitmap? current = null;
        try
        {
            current = ImageToolsRaster.Clone(source);
            ImageHistogram counts = ImageHistogram.Calculate(current, rgb);
            Dispose();
            Original = original;
            Current = current;
            SourcePath = path;
            Histogram = counts;
        }
        catch { original.Dispose(); current?.Dispose(); throw; }
    }

    /// <summary>指出目前操作是否會產生單一全圖門檻值。</summary>
    internal static ThresholdMethod? GlobalThreshold(OperationDefinition operation) => operation.Id switch
    {
        (int)ImageOperation.Threshold => ThresholdMethod.Fixed,
        (int)ImageOperation.Otsu => ThresholdMethod.Otsu,
        (int)ImageOperation.Triangle => ThresholdMethod.Triangle,
        _ => null
    };

    /// <summary>套用操作並保存復原紀錄，若有全圖門檻則回傳實際值。</summary>
    internal double? Apply(OperationDefinition operation, IReadOnlyList<double> values, Rectangle? roi, bool rgb)
    {
        Bitmap source = Current ?? throw new InvalidOperationException("請先開啟影像。");
        double[] args = ImageToolsOperations.Arguments(operation, values, source.Size, roi);
        double? threshold = null;
        Bitmap result;
        if (GlobalThreshold(operation) is ThresholdMethod method)
        {
            var measured = CalculateThreshold(source, args, method, dryRun: false);
            threshold = measured.Threshold;
            result = measured.Image ?? throw new InvalidOperationException("門檻運算未回傳影像。");
        }
        else
        {
            result = NativeVision.Process(source, operation.Id, args[0], args[1], args[2], args[3]);
        }
        try
        {
            ImageHistogram counts = ImageHistogram.Calculate(result, rgb);
            _history.Add(source);
            Current = result;
            Histogram = counts;
            if (_history.Count > 10) { _history[0].Dispose(); _history.RemoveAt(0); }
        }
        catch { result.Dispose(); throw; }
        return threshold;
    }

    /// <summary>從目前結果取得全圖門檻，保留像素、直方圖與既有復原紀錄。</summary>
    internal double MeasureThreshold(OperationDefinition operation, IReadOnlyList<double> values)
    {
        Bitmap source = Current ?? throw new InvalidOperationException("請先開啟影像。");
        var method = GlobalThreshold(operation) ?? throw new ArgumentException("請選擇全圖門檻操作。", nameof(operation));
        double[] args = ImageToolsOperations.Arguments(operation, values, source.Size, roi: null);
        return CalculateThreshold(source, args, method, dryRun: true).Threshold;
    }

    /// <summary>依固定與自動門檻各自的表單欄位順序呼叫同一原生運算。</summary>
    private static (double Threshold, Bitmap? Image) CalculateThreshold(Bitmap source, double[] args, ThresholdMethod method, bool dryRun)
    {
        bool fixedValue = method == ThresholdMethod.Fixed;
        return NativeVision.ThresholdBitmap(source, fixedValue ? args[0] : 0,
            fixedValue ? args[2] : args[1], (ThresholdMode)(fixedValue ? args[1] : args[0]), method, dryRun);
    }

    /// <summary>重新統計通道模式，失敗時保留上次完整統計。</summary>
    internal void UpdateHistogram(bool rgb)
    {
        if (Current is not null) Histogram = ImageHistogram.Calculate(Current, rgb);
    }

    /// <summary>復原成功操作並釋放被取代的結果。</summary>
    internal void Undo(bool rgb)
    {
        if (_history.Count == 0) return;
        Bitmap previous = _history[^1];
        ImageHistogram counts = ImageHistogram.Calculate(previous, rgb);
        Current?.Dispose();
        Current = previous;
        _history.RemoveAt(_history.Count - 1);
        Histogram = counts;
    }

    /// <summary>清空成功步驟並從載入時的原圖重新開始。</summary>
    internal void Reset(bool rgb)
    {
        if (Original is null) return;
        Bitmap result = ImageToolsRaster.Clone(Original);
        try
        {
            ImageHistogram counts = ImageHistogram.Calculate(result, rgb);
            Current?.Dispose();
            foreach (Bitmap image in _history) image.Dispose();
            _history.Clear();
            Current = result;
            Histogram = counts;
        }
        catch { result.Dispose(); throw; }
    }

    /// <summary>釋放文件獨占的所有影像；可重複呼叫。</summary>
    public void Dispose()
    {
        Original?.Dispose(); Current?.Dispose();
        foreach (Bitmap image in _history) image.Dispose();
        _history.Clear();
        Original = Current = null;
        SourcePath = null;
        Histogram = null;
    }
}

/// <summary>替繪圖與統計建立不依賴來源壽命的 BGR 像素副本。</summary>
internal static class ImageToolsRaster
{
    /// <summary>轉為可使用 GDI+ 繪圖與原生橋接的 24 位元影像。</summary>
    internal static Bitmap Clone(Bitmap source)
    {
        var image = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        try { using var graphics = Graphics.FromImage(image); graphics.DrawImageUnscaled(source, 0, 0); return image; }
        catch { image.Dispose(); throw; }
    }
}

/// <summary>以 GDI+ 繪製目前結果的灰階或 RGB 整數直方圖。</summary>
internal sealed class ImageHistogramView : Control
{
    /// <summary>借用不可變的完整統計，切換結果時整批替換。</summary>
    private ImageHistogram? _histogram;

    /// <summary>啟用雙緩衝並提供輔助工具辨識的名稱。</summary>
    internal ImageHistogramView()
    {
        DoubleBuffered = true;
        BackColor = Color.White;
        AccessibleName = "目前結果的像素直方圖";
    }

    /// <summary>替換統計並要求重新繪圖。</summary>
    internal void SetHistogram(ImageHistogram? histogram) { _histogram = histogram; Invalidate(); }

    /// <summary>使用一致的縱軸比較各通道，保留完整 0～255 範圍。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_histogram is null || ClientSize.Width < 90 || ClientSize.Height < 55) return;
        var plot = new Rectangle(60, 12, ClientSize.Width - 76, ClientSize.Height - 38);
        long maximum = Math.Max(1, _histogram.Channels.Max(channel => channel.Bins.Max()));
        using var grid = new Pen(Color.FromArgb(225, 229, 236));
        for (int line = 0; line <= 4; line++)
            e.Graphics.DrawLine(grid, plot.Left, plot.Top + line * plot.Height / 4, plot.Right, plot.Top + line * plot.Height / 4);
        foreach (var channel in _histogram.Channels)
        {
            Color color = channel.Name switch { "R" => Color.Firebrick, "G" => Color.ForestGreen, "B" => Color.RoyalBlue, _ => Color.SlateGray };
            using var pen = new Pen(color, 1.5f);
            var points = new PointF[256];
            for (int value = 0; value < 256; value++)
                points[value] = new PointF(plot.Left + value * plot.Width / 255f,
                    plot.Bottom - (float)(channel.Bins[value] / (double)maximum * plot.Height));
            e.Graphics.DrawLines(pen, points);
        }
        using var brush = new SolidBrush(ForeColor);
        e.Graphics.DrawString(maximum.ToString("N0", CultureInfo.CurrentCulture), Font, brush, 1, plot.Top);
        e.Graphics.DrawString("0", Font, brush, plot.Left, plot.Bottom + 4);
        e.Graphics.DrawString("128", Font, brush, plot.Left + plot.Width / 2f - 12, plot.Bottom + 4);
        e.Graphics.DrawString("255", Font, brush, plot.Right - 24, plot.Bottom + 4);
    }
}
