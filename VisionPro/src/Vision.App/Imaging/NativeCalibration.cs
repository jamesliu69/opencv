using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace VisionPro;

internal sealed record CalibrationModel(int Width, int Height, int Columns, int Rows, double SquareMillimeters,
    double[] Matrix, double[] Distortion, double Rms, double[] ViewErrors);
internal sealed record CalibrationCapture(string Path, string Sha256, PointF[] Corners);
internal sealed record CalibrationFit(CalibrationModel Model, CalibrationCapture[] Captures)
{
    internal CalibrationSample[] Samples => Captures.Select((c, i) =>
        new CalibrationSample(System.IO.Path.GetFileName(c.Path), c.Sha256, Model.ViewErrors[i])).ToArray();
}

/// <summary>Offline pinhole calibration; residuals are pixels, not a measurement accuracy guarantee.</summary>
internal static class NativeCalibration
{
    internal const int MaximumViews = 100;

    internal static CalibrationFit SolveFiles(IReadOnlyList<string> paths, int columns, int rows,
        double squareMillimeters, CancellationToken token = default, IProgress<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        CheckBoard(columns, rows);
        if (paths.Count is < 5 or > MaximumViews)
            throw new ArgumentException("需要 5–100 張不同視角的棋盤影像。");
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        var captures = new List<CalibrationCapture>(paths.Count);
        int width = 0, height = 0;
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            string full = Path.GetFullPath(path);
            progress?.Report($"偵測 {captures.Count + 1}/{paths.Count}：{Path.GetFileName(full)}");
            byte[] bytes = ReadImage(full);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (!hashes.Add(hash)) throw new InvalidDataException("影像內容重複：" + Path.GetFileName(full));
            using var image = NativeInspector.Open(bytes);
            if (captures.Count == 0) (width, height) = (image.Width, image.Height);
            if (image.Width != width || image.Height != height)
                throw new InvalidDataException("棋盤影像解析度不同：" + Path.GetFileName(full));
            PointF[] corners = Detect(image, columns, rows)
                ?? throw new InvalidDataException("無法偵測完整棋盤內角點：" + Path.GetFileName(full));
            captures.Add(new CalibrationCapture(full, hash, corners));
        }
        token.ThrowIfCancellationRequested();
        progress?.Report("求解相機矩陣、畸變及重投影誤差…");
        var model = Solve(captures.Select(c => c.Corners).ToArray(), columns, rows, width, height, squareMillimeters);
        token.ThrowIfCancellationRequested();
        return new CalibrationFit(model, captures.ToArray());
    }

    internal static byte[] ReadImage(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > RecipeRepository.MaxEncodedBytes)
            throw new InvalidDataException("影像檔案大小無效：" + Path.GetFileName(path));
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    internal static PointF[]? Detect(VisionImage image, int columns, int rows)
    {
        CheckImage(image);
        CheckBoard(columns, rows);
        var xy = new float[checked(columns * rows * 2)];
        NativeMethods.Check(CalibrationMethods.Detect(image.Handle, columns, rows, xy, xy.Length, out int found));
        if (found == 0) return null;
        if (found != 1) throw new InvalidDataException("原生棋盤偵測狀態無效。");
        var corners = new PointF[xy.Length / 2];
        for (int i = 0; i < corners.Length; i++) corners[i] = new PointF(xy[2 * i], xy[2 * i + 1]);
        CheckPoints(corners, columns, rows, image.Width, image.Height);
        return corners;
    }

    internal static VisionImage Draw(VisionImage image, int columns, int rows, PointF[] corners)
    {
        CheckImage(image);
        CheckBoard(columns, rows);
        CheckPoints(corners, columns, rows, image.Width, image.Height);
        var xy = Flatten([corners], columns, rows, image.Width, image.Height);
        int status = CalibrationMethods.Draw(image.Handle, columns, rows, xy, xy.Length, out ImageHandle handle);
        return Adopt(status, handle);
    }

    internal static CalibrationModel Solve(IReadOnlyList<PointF[]> views, int columns, int rows,
        int width, int height, double squareMillimeters)
    {
        ArgumentNullException.ThrowIfNull(views);
        _ = NativeInspector.AbiVersion;
        CheckBoard(columns, rows);
        CheckSize(width, height);
        if (views.Count < 5 || views.Count > MaximumViews)
            throw new ArgumentException("需要 5–100 張不同視角的棋盤影像。", nameof(views));
        if (!double.IsFinite(squareMillimeters) || squareMillimeters <= 0 || squareMillimeters > 100000)
            throw new ArgumentOutOfRangeException(nameof(squareMillimeters));
        float[] xy = Flatten(views, columns, rows, width, height);
        var matrix = new double[9];
        var distortion = new double[14];
        var errors = new double[views.Count];
        NativeMethods.Check(CalibrationMethods.Solve(xy, xy.Length, views.Count, columns, rows, width, height,
            squareMillimeters, matrix, matrix.Length, distortion, distortion.Length, out int count, out double rms,
            errors, errors.Length));
        if (count != 5) throw new InvalidDataException("原生校正係數長度不符。");
        var model = new CalibrationModel(width, height, columns, rows, squareMillimeters,
            matrix, distortion[..count], rms, errors);
        Validate(model);
        return model;
    }

    internal static VisionImage Undistort(VisionImage image, CalibrationModel model)
    {
        CheckImage(image);
        Validate(model);
        if (image.Width != model.Width || image.Height != model.Height)
            throw new InvalidDataException("影像解析度與校正版本不符。");
        int status = CalibrationMethods.Undistort(image.Handle, model.Width, model.Height,
            model.Matrix, model.Matrix.Length, model.Distortion, model.Distortion.Length, out ImageHandle handle);
        return Adopt(status, handle);
    }

    internal static void Validate(CalibrationModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        CheckBoard(model.Columns, model.Rows);
        CheckSize(model.Width, model.Height);
        if (!double.IsFinite(model.SquareMillimeters) || model.SquareMillimeters <= 0 || model.SquareMillimeters > 100000 ||
            model.Matrix is not { Length: 9 } || model.Distortion is not { Length: 5 } ||
            model.ViewErrors is null || model.ViewErrors.Length is < 5 or > MaximumViews ||
            !model.Matrix.All(double.IsFinite) || !model.Distortion.All(double.IsFinite) ||
            model.Matrix[0] <= 0 || model.Matrix[4] <= 0 || model.Matrix[1] != 0 || model.Matrix[3] != 0 ||
            Math.Abs(model.Matrix[6]) > 1e-12 || Math.Abs(model.Matrix[7]) > 1e-12 || Math.Abs(model.Matrix[8] - 1) > 1e-12 ||
            !double.IsFinite(model.Rms) || model.Rms < 0 || model.ViewErrors.Any(e => !double.IsFinite(e) || e < 0))
            throw new InvalidDataException("校正模型格式或數值無效。");
        double combined = Math.Sqrt(model.ViewErrors.Average(e => e * e));
        if (!double.IsFinite(combined) || Math.Abs(combined - model.Rms) > Math.Max(0.001, model.Rms * 0.001))
            throw new InvalidDataException("整體與逐張 RMS 不一致。");
    }

    private static VisionImage Adopt(int status, ImageHandle handle)
    {
        try
        {
            NativeMethods.Check(status);
            if (handle.IsInvalid) throw new InvalidDataException("原生校正未傳回有效影像。");
            return new VisionImage(handle);
        }
        catch { handle.Dispose(); throw; }
    }

    private static void CheckImage(VisionImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        _ = NativeInspector.AbiVersion;
        if (image.BitDepth != 8) throw new ArgumentException("校正只接受原始 8-bit 灰階或 BGR 影像。");
        CheckSize(image.Width, image.Height);
    }

    private static void CheckBoard(int columns, int rows)
    {
        if (columns is < 3 or > 100 || rows is < 3 or > 100)
            throw new ArgumentException("棋盤內角點欄列數須介於 3–100。");
    }

    private static void CheckSize(int width, int height)
    {
        if (width is < 1 or > 16384 || height is < 1 or > 16384 || (long)width * height > 40000000)
            throw new ArgumentException("校正影像尺寸無效。");
    }

    private static void CheckPoints(PointF[] corners, int columns, int rows, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(corners);
        if (corners.Length != columns * rows ||
            corners.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y) ||
                p.X < 0 || p.Y < 0 || p.X >= width || p.Y >= height))
            throw new InvalidDataException("棋盤角點數量或座標無效。");
    }

    private static float[] Flatten(IReadOnlyList<PointF[]> views, int columns, int rows, int width, int height)
    {
        var xy = new float[checked(views.Count * columns * rows * 2)];
        int offset = 0;
        foreach (var corners in views)
        {
            CheckPoints(corners, columns, rows, width, height);
            foreach (PointF corner in corners) { xy[offset++] = corner.X; xy[offset++] = corner.Y; }
        }
        return xy;
    }
}

internal static class CalibrationMethods
{
    private const string Library = "VisionPro.Native.dll";

    [DllImport(Library, EntryPoint = "vw_calibration_detect", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int Detect(ImageHandle image, int columns, int rows, [Out] float[] xy, int capacity, out int found);

    [DllImport(Library, EntryPoint = "vw_calibration_draw", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int Draw(ImageHandle image, int columns, int rows, [In] float[] xy, int count, out ImageHandle output);

    [DllImport(Library, EntryPoint = "vw_calibration_solve", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int Solve([In] float[] xy, int xyCount, int views, int columns, int rows, int width, int height,
        double square, [Out] double[] matrix, int matrixCount, [Out] double[] distortion, int distortionCapacity,
        out int distortionCount, out double rms, [Out] double[] errors, int errorsCount);

    [DllImport(Library, EntryPoint = "vw_calibration_undistort", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int Undistort(ImageHandle image, int width, int height, [In] double[] matrix, int matrixCount,
        [In] double[] distortion, int distortionCount, out ImageHandle output);
}
