using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace VisionWorkbench;

/// <summary>保存棋盤來源、解析度與細化角點；Issue 非空表示不參與校正。</summary>
internal sealed record CalibrationPhoto(string Path, Size? Size, PointF[]? Corners, string Issue = "");

/// <summary>保存一般針孔相機適用尺寸、依列攤平的 3×3 矩陣與畸變係數。</summary>
internal sealed record CalibrationParameters(Size Size, double[] CameraMatrix, double[] DistCoeffs);

/// <summary>保存相機參數、整體 RMS 及以來源路徑對應的逐張重投影 RMS。</summary>
internal sealed record CalibrationResult(CalibrationParameters Parameters, double Rms, IReadOnlyDictionary<string, double> Errors);

internal static class CalibrationCore
{
    /// <summary>偵測完整棋盤角點，依成功張數最多的解析度排除其他尺寸，同票採先到者。</summary>
    internal static IReadOnlyList<CalibrationPhoto> Inspect(IEnumerable<string> paths, Size board)
    {
        CheckBoard(board);
        var photos = new List<CalibrationPhoto>();
        foreach (string path in paths)
        {
            Size? size = null;
            try
            {
                using Bitmap bitmap = ImageFiles.Open(path);
                size = bitmap.Size;
                using NativeImage image = NativeImage.FromBitmap(bitmap);
                var xy = new float[board.Width * board.Height * 2];
                NativeVision.Check(DetectNative(image, board.Width, board.Height, xy, xy.Length, out int found));
                photos.Add(found != 0
                    ? new CalibrationPhoto(path, size, Enumerable.Range(0, xy.Length / 2).Select(i => new PointF(xy[i * 2], xy[i * 2 + 1])).ToArray())
                    : new CalibrationPhoto(path, size, null, "未找到完整棋盤內角點；請確認欄列數、清晰度與棋盤邊界"));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or ExternalException or InvalidOperationException)
            {
                photos.Add(new CalibrationPhoto(path, size, null, $"無法檢查影像：{error.Message}"));
            }
        }
        Size? selected = photos.Where(photo => photo.Issue.Length == 0).GroupBy(photo => photo.Size)
            .OrderByDescending(group => group.Count()).Select(group => group.Key).FirstOrDefault();
        return photos.Select(photo => photo.Issue.Length == 0 && photo.Size != selected
            ? photo with { Issue = $"解析度 {photo.Size!.Value.Width}×{photo.Size.Value.Height} 與採用的 {selected!.Value.Width}×{selected.Value.Height} 不同，已排除" }
            : photo).ToArray();
    }

    /// <summary>由至少五張同尺寸且非退化的棋盤照片估計內參與逐張像素 RMS。</summary>
    internal static CalibrationResult Calibrate(IReadOnlyList<CalibrationPhoto> photos, Size board, double square)
    {
        CheckBoard(board);
        if (!double.IsFinite(square) || square <= 0)
            throw new ArgumentException("棋盤格長須為有限的正數，並與實際棋盤使用相同單位。");
        CalibrationPhoto[] usable = photos.Where(photo => photo.Issue.Length == 0 && photo.Corners is not null).ToArray();
        if (usable.Length < 5)
            throw new ArgumentException("至少需要 5 張可用且不同視角的棋盤照片；建議拍攝 10–20 張。");
        Size size = usable[0].Size ?? throw new ArgumentException("校正照片缺少解析度。");
        if (size.Width <= 0 || size.Height <= 0 || usable.Any(photo => photo.Size != size))
            throw new ArgumentException("校正照片須具有相同解析度，請先重新檢查照片。");
        foreach (CalibrationPhoto photo in usable)
            CheckCorners(photo, board);
        float[] xy = usable.SelectMany(photo => Flatten(photo.Corners!)).ToArray();
        var matrix = new double[9];
        var coefficients = new double[5];
        var errors = new double[usable.Length];
        NativeVision.Check(SolveNative(xy, xy.Length, usable.Length, board.Width, board.Height, size.Width, size.Height,
            square, matrix, matrix.Length, coefficients, coefficients.Length, out int coefficientCount, out double rms, errors, errors.Length));
        var parameters = new CalibrationParameters(size, matrix, coefficients[..coefficientCount]);
        Validate(parameters);
        return new CalibrationResult(parameters, rms, usable.Select((photo, index) => (photo.Path, Error: errors[index]))
            .ToDictionary(item => item.Path, item => item.Error, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>在來源副本繪製角點，排除的異尺寸照片仍可查看偵測結果。</summary>
    internal static Bitmap DrawCorners(Bitmap bitmap, CalibrationPhoto photo, Size board)
    {
        CheckBoard(board);
        if (photo.Size is not null && bitmap.Size != photo.Size)
            throw new ArgumentException("預覽影像解析度與角點資料不同。");
        if (photo.Corners is not null)
            CheckCorners(photo, board);
        float[] xy = photo.Corners is null ? [] : Flatten(photo.Corners);
        using NativeImage image = NativeImage.FromBitmap(bitmap);
        NativeVision.Check(DrawNative(image, board.Width, board.Height, xy, xy.Length, out IntPtr output));
        using NativeImage drawn = NativeImage.Adopt(output);
        return drawn.ToBitmap();
    }

    /// <summary>驗證模型後以原矩陣去畸變，保留輸入尺寸並拒絕不同解析度。</summary>
    internal static Bitmap Undistort(Bitmap bitmap, CalibrationParameters parameters)
    {
        Validate(parameters);
        if (bitmap.Size != parameters.Size)
            throw new ArgumentException($"待校正影像須與參數解析度 {parameters.Size.Width}×{parameters.Size.Height} 相同。");
        using NativeImage image = NativeImage.FromBitmap(bitmap);
        NativeVision.Check(UndistortNative(image, parameters.Size.Width, parameters.Size.Height,
            parameters.CameraMatrix, parameters.CameraMatrix.Length, parameters.DistCoeffs, parameters.DistCoeffs.Length, out IntPtr output));
        using NativeImage corrected = NativeImage.Adopt(output);
        return corrected.ToBitmap();
    }

    /// <summary>驗證一般 OpenCV 零偏斜針孔模型，不接受非有限值或不支援的係數數量。</summary>
    internal static void Validate(CalibrationParameters parameters)
    {
        double[] matrix = parameters.CameraMatrix, coefficients = parameters.DistCoeffs;
        if (parameters.Size.Width <= 0 || parameters.Size.Height <= 0)
            throw new ArgumentException("影像尺寸須為兩個正整數，依序為寬、高。");
        if (matrix is null || matrix.Length != 9 || matrix.Any(value => !double.IsFinite(value)) ||
            matrix[0] <= 0 || matrix[4] <= 0 || matrix[1] != 0 || matrix[3] != 0 ||
            Math.Abs(matrix[6]) > 1e-12 || Math.Abs(matrix[7]) > 1e-12 || Math.Abs(matrix[8] - 1) > 1e-12)
            throw new ArgumentException("相機矩陣須為有效的 3×3 零偏斜針孔模型，焦距須為正數。");
        if (coefficients is null || coefficients.Length is not (4 or 5 or 8 or 12 or 14) || coefficients.Any(value => !double.IsFinite(value)))
            throw new ArgumentException("畸變係數須為 4、5、8、12 或 14 個有限數值的一維向量。");
    }

    /// <summary>讀取與 Python 相容的 version 1 UTF-8 JSON，拒絕重複、缺漏或額外欄位。</summary>
    internal static CalibrationParameters Load(string path)
    {
        try
        {
            string text = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(path));
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("參數檔須為 JSON 物件。");
            string[] fields = root.EnumerateObject().Select(property => property.Name).ToArray();
            if (fields.Distinct(StringComparer.Ordinal).Count() != fields.Length)
                throw new ArgumentException("參數檔含有重複欄位。");
            string[] expected = ["version", "size", "camera_matrix", "dist_coeffs"];
            if (fields.Length != expected.Length || expected.Any(field => !fields.Contains(field, StringComparer.Ordinal)) ||
                !root.GetProperty("version").TryGetInt32(out int version) || version != 1)
                throw new ArgumentException("參數檔格式或版本不符，請使用本工具匯出的 JSON。");
            JsonElement size = root.GetProperty("size"), matrix = root.GetProperty("camera_matrix");
            if (size.ValueKind != JsonValueKind.Array || size.GetArrayLength() != 2 ||
                !size[0].TryGetInt32(out int width) || !size[1].TryGetInt32(out int height))
                throw new ArgumentException("影像尺寸須為兩個正整數，依序為寬、高。");
            if (matrix.ValueKind != JsonValueKind.Array || matrix.GetArrayLength() != 3 ||
                matrix.EnumerateArray().Any(row => row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 3))
                throw new ArgumentException("相機矩陣須為 3×3 數值陣列。");
            var parameters = new CalibrationParameters(new Size(width, height),
                matrix.EnumerateArray().SelectMany(row => row.EnumerateArray().Select(Number)).ToArray(),
                ReadVector(root.GetProperty("dist_coeffs")));
            Validate(parameters);
            return parameters;
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new ArgumentException("參數檔須為有效的 UTF-8 JSON，並符合相機參數格式。", error);
        }
    }

    /// <summary>先驗證再原子寫出 Python 可重載的版本化 JSON，並保護來源圖片與載入參數。</summary>
    internal static void Save(string path, CalibrationParameters parameters, params string[] protectedPaths)
    {
        Validate(parameters);
        var document = new
        {
            version = 1,
            size = new[] { parameters.Size.Width, parameters.Size.Height },
            camera_matrix = Enumerable.Range(0, 3).Select(row => parameters.CameraMatrix[(row * 3)..(row * 3 + 3)]).ToArray(),
            dist_coeffs = parameters.DistCoeffs
        };
        OutputFile.Write(path, stream => JsonSerializer.Serialize(stream, document, new JsonSerializerOptions { WriteIndented = true }), protectedPaths);
    }

    /// <summary>只接受 JSON 的有限數值，拒絕布林與字串隱性轉型。</summary>
    private static double Number(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out double value) || !double.IsFinite(value))
            throw new ArgumentException("相機矩陣與畸變係數須為有限數值陣列。");
        return value;
    }

    /// <summary>讀取一維向量或只有一列或一欄的 OpenCV 係數陣列。</summary>
    private static double[] ReadVector(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
            throw new ArgumentException("畸變係數須為數值向量。");
        if (value[0].ValueKind != JsonValueKind.Array)
            return value.EnumerateArray().Select(Number).ToArray();
        int columns = value[0].GetArrayLength();
        if ((value.GetArrayLength() != 1 && columns != 1) ||
            value.EnumerateArray().Any(row => row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != columns))
            throw new ArgumentException("畸變係數須為一維向量。");
        return value.EnumerateArray().SelectMany(row => row.EnumerateArray().Select(Number)).ToArray();
    }

    /// <summary>確認內角點欄列數在 OpenCV 接受的範圍。</summary>
    private static void CheckBoard(Size board)
    {
        if (board.Width is < 3 or > 100 || board.Height is < 3 or > 100)
            throw new ArgumentException("棋盤內角點欄、列數須為 3–100 的整數。");
    }

    /// <summary>確認每張照片角點的數量、有限座標與來源尺寸相符。</summary>
    private static void CheckCorners(CalibrationPhoto photo, Size board)
    {
        if (photo.Corners is null || photo.Corners.Length != board.Width * board.Height)
            throw new ArgumentException($"{Path.GetFileName(photo.Path)} 的棋盤角點數量或形狀不符。");
        if (photo.Size is not Size size || photo.Corners.Any(point => !float.IsFinite(point.X) || !float.IsFinite(point.Y) ||
            point.X < 0 || point.Y < 0 || point.X >= size.Width || point.Y >= size.Height))
            throw new ArgumentException($"{Path.GetFileName(photo.Path)} 的棋盤角點超出影像範圍。");
    }

    /// <summary>依角點順序攤平 x、y，供 native C ABI 使用。</summary>
    private static float[] Flatten(IEnumerable<PointF> points) => points.SelectMany(point => new[] { point.X, point.Y }).ToArray();

    /// <summary>呼叫本機 OpenCV 的完整棋盤偵測與角點細化。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_calibration_detect", CallingConvention = CallingConvention.Cdecl)]
    private static extern int DetectNative(NativeImage image, int columns, int rows, [Out] float[] xy, int capacity, out int found);

    /// <summary>呼叫本機 OpenCV 在影像副本繪製棋盤角點。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_calibration_draw", CallingConvention = CallingConvention.Cdecl)]
    private static extern int DrawNative(NativeImage image, int columns, int rows, float[] xy, int count, out IntPtr output);

    /// <summary>呼叫本機 OpenCV 的視角驗證與相機校正。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_calibration_solve", CallingConvention = CallingConvention.Cdecl)]
    private static extern int SolveNative(float[] xy, int xyCount, int views, int columns, int rows, int width, int height,
        double square, [Out] double[] matrix, int matrixCount, [Out] double[] coefficients, int capacity,
        out int coefficientCount, out double rms, [Out] double[] errors, int errorsCount);

    /// <summary>呼叫本機 OpenCV 對同解析度影像去畸變。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_calibration_undistort", CallingConvention = CallingConvention.Cdecl)]
    private static extern int UndistortNative(NativeImage image, int width, int height, double[] matrix, int matrixCount,
        double[] coefficients, int coefficientCount, out IntPtr output);
}
