using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VisionWorkbench;

/// <summary>保存與 Python 第 1 版 JSON 相同的檢測欄位與原圖矩形。</summary>
internal sealed class AoiRecipe
{
    public int Version { get; init; } = 1;
    public string Mode { get; init; } = "difference";
    public int[][] Rois { get; init; } = [];
    public int Threshold { get; init; } = 30;
    public int MinArea { get; init; } = 20;
    public int MinCount { get; init; }
    public int? MaxCount { get; init; } = 0;
    public int? MaxItemArea { get; init; }
    public double? PixelsPerMm { get; init; }
    public string Morphology { get; init; } = "none";
    public int KernelSize { get; init; } = 3;
    public string Alignment { get; init; } = "translation";

    /// <summary>共用 snake_case 與未知欄位拒絕規則，防止載入時默默忽略設定。</summary>
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    /// <summary>驗證型別以外的配方限制，並禁止多個 ROI 共享像素。</summary>
    internal void Validate()
    {
        if (Version != 1) throw new ArgumentException("配方版本須為 1。");
        if (Mode is not ("difference" or "bright" or "dark")) throw new ArgumentException("配方檢測模式無效。");
        if (Alignment is not ("none" or "translation" or "rigid")) throw new ArgumentException("配方對齊設定無效。");
        if (Morphology is not ("none" or "open" or "close")) throw new ArgumentException("配方形態學設定無效。");
        if (Threshold is < 0 or > 255 || MinArea < 1 || MinCount < 0 || MaxCount < MinCount ||
            MaxItemArea < MinArea || KernelSize is < 3 or > 31 || KernelSize % 2 == 0)
            throw new ArgumentException("門檻、面積、件數或運算核欄位無效；上限留空表示不限。");
        if (PixelsPerMm is double scale && (!double.IsFinite(scale) || scale is < 1e-9 or > 1e9))
            throw new ArgumentException("比例須為 10⁻⁹ 至 10⁹ 之間的 px/mm 數值。");
        if (Rois is null) throw new ArgumentException("檢區須為矩形陣列。");
        for (int i = 0; i < Rois.Length; i++)
        {
            var roi = Rois[i];
            if (roi is null || roi.Length != 4 || roi[0] < 0 || roi[1] < 0 || roi[2] < 1 || roi[3] < 1 ||
                (long)roi[0] + roi[2] > int.MaxValue || (long)roi[1] + roi[3] > int.MaxValue)
                throw new ArgumentException("檢區須包含有效的 X、Y、寬、高。");
            for (int j = 0; j < i; j++)
            {
                var other = Rois[j];
                if (Math.Max(roi[0], other[0]) < Math.Min((long)roi[0] + roi[2], (long)other[0] + other[2]) &&
                    Math.Max(roi[1], other[1]) < Math.Min((long)roi[1] + roi[3], (long)other[1] + other[3]))
                    throw new ArgumentException("檢區彼此重疊，請移除重疊範圍以避免重複計數。");
            }
        }
    }

    /// <summary>以嚴格數值解析第 1 版 JSON，拒絕重複欄位或遺漏的版本。</summary>
    internal static AoiRecipe Load(string path)
    {
        string text = File.ReadAllText(path);
        using var document = JsonDocument.Parse(text);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException("配方須為 JSON 物件。");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
            if (!names.Add(property.Name)) throw new ArgumentException($"配方包含重複欄位：{property.Name}");
        if (!document.RootElement.TryGetProperty("version", out var version) ||
            !version.TryGetInt32(out int number) || number != 1) throw new ArgumentException("配方版本須為 1。");
        var recipe = JsonSerializer.Deserialize<AoiRecipe>(text, JsonOptions) ?? throw new ArgumentException("配方不可為空。");
        recipe.Validate();
        return recipe;
    }

    /// <summary>以共用原子輸出流程保存配方，並保護正在使用的來源檔。</summary>
    internal void Save(string path, params string[] sources)
    {
        Validate();
        OutputFile.Write(path, stream => JsonSerializer.Serialize(stream, this, JsonOptions), sources);
    }
}

/// <summary>保存檢區序號、原圖外框、真實連通像素面積及可選毫米比例。</summary>
internal sealed record AoiFinding(int Roi, int X, int Y, int Width, int Height, int Area, double? PixelsPerMm)
{
    internal double? WidthMm => Width / PixelsPerMm;
    internal double? HeightMm => Height / PixelsPerMm;
    internal double? AreaMm2 => Area / (PixelsPerMm * PixelsPerMm);
}

/// <summary>擁有一次檢測的標註影像，並保存不可變的判定與量測。</summary>
internal sealed record AoiResult(Bitmap Overlay, bool Passed, AoiFinding[] Items, string Note, int Dx, int Dy, double Response) : IDisposable
{
    /// <summary>結束顯示或匯出後釋放標註像素。</summary>
    public void Dispose() => Overlay.Dispose();
}

/// <summary>以固定 ABI 呼叫自建 OpenCV C++ 橋接，不依賴 OpenCvSharp。</summary>
internal static class AoiEngine
{
    /// <summary>與原生矩形及連通元件的整數欄位順序保持一致。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { internal int X, Y, Width, Height; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFinding { internal int Roi, X, Y, Width, Height, Area; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeOptions
    {
        internal int Mode, Alignment, Threshold, MinArea, MinCount, MaxCount, MaxItemArea, Morphology, KernelSize;
    }

    [DllImport(NativeVision.Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int vw_aoi_inspect(SafeHandle candidate, SafeHandle reference, in NativeOptions options,
        [In] NativeRect[] rois, int roiCount, out IntPtr result);
    [DllImport(NativeVision.Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int vw_aoi_compare(SafeHandle reference, SafeHandle candidate,
        [In] NativeRect[]? roi, int threshold, int minArea, out IntPtr result);
    [DllImport(NativeVision.Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int vw_aoi_info(IntPtr result, out int count, out int passed, out int dx, out int dy, out double response);
    [DllImport(NativeVision.Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int vw_aoi_findings(IntPtr result, [Out] NativeFinding[] values, int capacity);
    [DllImport(NativeVision.Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int vw_aoi_overlay(IntPtr result, out IntPtr image);
    [DllImport(NativeVision.Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr vw_aoi_note(IntPtr result);
    [DllImport(NativeVision.Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void vw_aoi_release(IntPtr result);

    /// <summary>依配方執行分割、配準與判定，輸出影像的所有權交給結果。</summary>
    internal static AoiResult Inspect(Bitmap candidate, AoiRecipe recipe, Bitmap? reference = null)
    {
        recipe.Validate();
        if (recipe.Mode == "difference" && reference is null) throw new ArgumentException("基準差異模式需要基準圖。");
        using var second = NativeImage.FromBitmap(candidate);
        using var first = reference is null ? null : NativeImage.FromBitmap(reference);
        var options = new NativeOptions
        {
            Mode = recipe.Mode switch { "bright" => 1, "dark" => 2, _ => 0 },
            Alignment = recipe.Alignment switch { "translation" => 1, "rigid" => 2, _ => 0 },
            Threshold = recipe.Threshold, MinArea = recipe.MinArea, MinCount = recipe.MinCount,
            MaxCount = recipe.MaxCount ?? -1, MaxItemArea = recipe.MaxItemArea ?? -1,
            Morphology = recipe.Morphology switch { "open" => 1, "close" => 2, _ => 0 }, KernelSize = recipe.KernelSize
        };
        var rois = recipe.Rois.Select(roi => new NativeRect { X = roi[0], Y = roi[1], Width = roi[2], Height = roi[3] }).ToArray();
        NativeVision.Check(vw_aoi_inspect(second, first ?? second, options, rois, rois.Length, out var result));
        return Read(result, recipe.PixelsPerMm);
    }

    /// <summary>以差異頁的單 ROI 裁切規則補償整數平移，保留 BGR 任一通道差異。</summary>
    internal static AoiResult Compare(Bitmap reference, Bitmap candidate, Rectangle? roi, int threshold, int minArea)
    {
        using var first = NativeImage.FromBitmap(reference);
        using var second = NativeImage.FromBitmap(candidate);
        NativeRect[]? rectangle = roi is Rectangle r ? [new NativeRect { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height }] : null;
        NativeVision.Check(vw_aoi_compare(first, second, rectangle, threshold, minArea, out var result));
        return Read(result, null);
    }

    /// <summary>先複製原生量測與影像，再無條件釋放結果容器。</summary>
    private static AoiResult Read(IntPtr handle, double? scale)
    {
        try
        {
            NativeVision.Check(vw_aoi_info(handle, out int count, out int passed, out int dx, out int dy, out double response));
            var values = new NativeFinding[count];
            NativeVision.Check(vw_aoi_findings(handle, values, count));
            string note = Marshal.PtrToStringUTF8(vw_aoi_note(handle)) ?? string.Empty;
            var items = values.Select(v => new AoiFinding(v.Roi, v.X, v.Y, v.Width, v.Height, v.Area, scale)).ToArray();
            NativeVision.Check(vw_aoi_overlay(handle, out var image));
            using var overlay = NativeImage.Adopt(image);
            return new AoiResult(overlay.ToBitmap(), passed != 0, items, note, dx, dy, response);
        }
        finally { vw_aoi_release(handle); }
    }
}

/// <summary>批次只保留檔名、量測與錯誤，避免每張圖片都佔用記憶體。</summary>
internal sealed record AoiBatchResult(string Path, string Status, int[][] Rois, AoiFinding[] Items, string Note = "", string Error = "");

/// <summary>由單張檢測核心處理整個資料夾，統一產生 CSV 與選圖標註。</summary>
internal static class AoiBatch
{
    /// <summary>逐檔處理 PNG/JPEG 並保留 Error 列；差異模式排除基準圖。</summary>
    internal static AoiBatchResult[] Inspect(string folder, AoiRecipe recipe, string? referencePath = null)
    {
        recipe.Validate();
        if (recipe.Mode == "difference" && referencePath is null) throw new ArgumentException("差異配方需要選擇基準圖。");
        using var reference = recipe.Mode == "difference" ? ImageFiles.Open(referencePath!) : null;
        var results = new List<AoiBatchResult>();
        foreach (string path in ImageFiles.Folder(folder))
        {
            try
            {
                if (reference is not null && OutputFile.SamePath(path, referencePath!)) continue;
                using var image = ImageFiles.Open(path);
                using var result = AoiEngine.Inspect(image, recipe, reference);
                results.Add(new(path, result.Passed ? "OK" : "NG", recipe.Rois, result.Items, result.Note));
            }
            catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
            {
                results.Add(new(path, "Error", recipe.Rois, [], Error: $"{System.IO.Path.GetFileName(path)}：{error.Message}"));
            }
        }
        return results.ToArray();
    }

    /// <summary>重新計算選取檔，拒絕將已變更影像的標註配上舊量測資料。</summary>
    internal static Bitmap Preview(AoiBatchResult item, AoiRecipe recipe, string? referencePath)
    {
        if (item.Status == "Error") throw new ArgumentException(item.Error);
        using var candidate = ImageFiles.Open(item.Path);
        using var reference = recipe.Mode == "difference" ? ImageFiles.Open(referencePath ?? throw new ArgumentException("差異配方需要選擇基準圖。")) : null;
        using var result = AoiEngine.Inspect(candidate, recipe, reference);
        if ((result.Passed ? "OK" : "NG") != item.Status || result.Note != item.Note || !result.Items.SequenceEqual(item.Items))
            throw new InvalidOperationException("來源影像的檢測結果已改變，請重新執行批次。");
        return (Bitmap)result.Overlay.Clone();
    }

    /// <summary>逐檔輸出狀態、件數、總面積與錯誤；失敗不視為零缺陷。</summary>
    internal static void ExportSummary(string path, IReadOnlyList<AoiBatchResult> results, params string[] sources)
    {
        var rows = new List<IEnumerable<object?>>
        {
            new object?[] { "檔案路徑", "狀態", "區域數", "總面積_px2", "總面積_mm2", "ROI_xywh_空陣列表示全圖", "判定說明", "錯誤" }
        };
        foreach (var item in results)
            rows.Add(new object?[] { item.Path, item.Status, item.Status == "Error" ? null : item.Items.Length,
                item.Status == "Error" ? null : item.Items.Sum(i => (long)i.Area),
                item.Items.Length > 0 && item.Items.All(i => i.AreaMm2.HasValue) ? item.Items.Sum(i => i.AreaMm2) : null,
                JsonSerializer.Serialize(item.Rois), item.Note, item.Error });
        Csv.Write(path, rows, results.Select(i => i.Path).Concat(sources).ToArray());
    }

    /// <summary>逐區域保留座標與公制量測，無區域或 Error 仍輸出一列。</summary>
    internal static void ExportDetails(string path, IReadOnlyList<AoiBatchResult> results, params string[] sources)
    {
        var rows = new List<IEnumerable<object?>>
        {
            new object?[] { "檔案路徑", "狀態", "區域序號", "ROI序號", "X_px", "Y_px", "寬_px", "高_px", "面積_px2", "寬_mm", "高_mm", "面積_mm2", "ROI_xywh_空陣列表示全圖", "判定說明", "錯誤" }
        };
        foreach (var result in results)
        {
            for (int i = 0; i < Math.Max(1, result.Items.Length); i++)
            {
                var item = result.Items.ElementAtOrDefault(i);
                rows.Add(new object?[] { result.Path, result.Status, item is null ? null : i + 1,
                    item?.Roi, item?.X, item?.Y, item?.Width, item?.Height, item?.Area, item?.WidthMm, item?.HeightMm, item?.AreaMm2,
                    JsonSerializer.Serialize(result.Rois), result.Note, result.Error });
            }
        }
        Csv.Write(path, rows, results.Select(i => i.Path).Concat(sources).ToArray());
    }
}

/// <summary>匯出單張檢測與兩點標尺，欄位順序與 Python 工作台相同。</summary>
internal static class AoiReports
{
    /// <summary>保留零缺陷的 OK/NG 判定，面積使用連通像素而非外框。</summary>
    internal static void Findings(string path, AoiResult result, params string[] sources)
    {
        var rows = new List<IEnumerable<object?>>
        {
            new object?[] { "判定", "檢區", "X", "Y", "寬(px)", "高(px)", "面積(px²)", "寬(mm)", "高(mm)", "面積(mm²)", "說明" }
        };
        string verdict = result.Passed ? "OK" : "NG";
        foreach (var item in result.Items)
            rows.Add(new object?[] { verdict, item.Roi, item.X, item.Y, item.Width, item.Height, item.Area,
                item.WidthMm, item.HeightMm, item.AreaMm2, result.Note });
        if (result.Items.Length == 0) rows.Add(new object?[] { verdict, null, null, null, null, null, 0, null, null, null, result.Note });
        Csv.Write(path, rows, sources);
    }

    /// <summary>由原圖座標計算兩點間直線像素距離。</summary>
    internal static double Length(Point first, Point last) => Math.Sqrt(Math.Pow(last.X - (double)first.X, 2) + Math.Pow(last.Y - (double)first.Y, 2));

    /// <summary>輸出標尺兩端、像素距離及可選毫米比例。</summary>
    internal static void Ruler(string path, Point first, Point last, double? scale, params string[] sources)
    {
        if (scale.HasValue && (!double.IsFinite(scale.Value) || scale is < 1e-9 or > 1e9)) throw new ArgumentException("比例須為正的有限 px/mm 數值。");
        double pixels = Length(first, last);
        Csv.Write(path, new object?[][]
        {
            ["起點 X", "起點 Y", "終點 X", "終點 Y", "長度(px)", "長度(mm)", "比例(px/mm)"],
            [first.X, first.Y, last.X, last.Y, pixels, pixels / scale, scale]
        }, sources);
    }
}
