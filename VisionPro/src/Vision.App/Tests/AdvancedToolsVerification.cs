using System;
using System.Buffers.Binary;
using System.IO;

namespace VisionPro;

/// <summary>獨立驗證 ABI2 進階工具的 managed struct、SafeHandle 與原圖座標。</summary>
internal static class AdvancedToolsVerification
{
    internal static void Run()
    {
        const int width = 40, height = 30, stride = width * 2 + 4;
        var pixels = new byte[height * stride];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            ushort value = (x >= 6 && x < 16 && y >= 8 && y < 14) ||
                (x >= 20 && x < 24 && y >= 20 && y < 23) ? (ushort)30001 : (ushort)30000;
            BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(y * stride + x * 2, 2), value);
        }
        using var image = NativeInspector.FromSamples(pixels, width, height, stride, PixelFormatKind.Mono16);
        var roi = new Roi(2, 3, 30, 25);
        var blob = NativeAdvancedTools.AnalyzeBlobs(image, roi, 30000.5, false, 2);
        Require(blob.Count == 2 && blob.TotalAreaPx == 72 && blob.LargestAreaPx == 60,
            "原生 Blob 計數／面積 marshaling 不符。");
        Require(blob.X == 6 && blob.Y == 8 && blob.Width == 10 && blob.Height == 6 && blob.HoleCount == 0,
            "原生 Blob 外框或孔洞 marshaling 不符。");
        Near(blob.CentroidX, 10.5); Near(blob.CentroidY, 10.5);
        Near(blob.PerimeterPx, 28);
        Near(blob.Circularity, 4 * Math.PI * 45 / (28 * 28));
        Near(blob.Rectangularity, 1); Near(blob.Solidity, 1); Near(blob.AspectRatio, 10.0 / 6);
        var detail = NativeAdvancedTools.AnalyzeContourDetails(image, roi, 30000.5, false, 2);
        Require(detail.ContourCount == 2 && detail.HierarchyDepth == 1 && detail.GeometryValid && detail.AngleValid &&
            detail.HullVertices == 4 && detail.ApproximationVertices == 4 && detail.DefectCount == 0,
            "原生輪廓階層／外框／凸包 marshaling 不符。");
        Near(detail.CenterX, 10.5); Near(detail.CenterY, 10.5);
        Near(detail.HullArea, 45); Near(detail.HullPerimeter, 28);
        Near(detail.Major, 9); Near(detail.Minor, 5); Near(detail.Angle, 0);
        Near(detail.MaximumDefectDepth, 0);
        Require(!NativeAdvancedTools.AnalyzeContourDetails(image, roi, 30001, false, 1).GeometryValid,
            "空輪廓不可產生量測值。");
        var empty = NativeAdvancedTools.AnalyzeBlobs(image, roi, 30001, false, 2);
        Require(empty.Count == 0 && empty.TotalAreaPx == 0 && empty.LargestAreaPx == 0 && empty.Width == 0,
            "無物件應回傳空結果。");
        ExpectInvalid(() => NativeAdvancedTools.MeasureShape(image, roi, 30000.5, false, 2,
            AdvancedShapeKind.Line));
        ExpectInvalid(() => NativeAdvancedTools.AnalyzeBlobs(image, new Roi(39, 0, 2, 2), 30000, false, 1));

        var linePixels = new byte[40 * 20];
        for (int x = 6; x <= 30; x++) linePixels[9 * 40 + x] = 255;
        using var line = NativeInspector.FromSamples(linePixels, 40, 20, 40, PixelFormatKind.Mono8);
        var fit = NativeAdvancedTools.MeasureShape(line, new Roi(2, 2, 36, 16), 100, false, 2,
            AdvancedShapeKind.Line);
        Near(fit.CenterX, 18); Near(fit.CenterY, 9); Near(fit.MajorPx, 24);
        Near(fit.MinorPx, 0); Near(fit.AngleDegrees, 0); Near(fit.RmsErrorPx, 0);
        ExpectInvalid(() => NativeAdvancedTools.MeasureShape(line, new Roi(6, 2, 30, 16), 100, false, 2,
            AdvancedShapeKind.Line));

        using var black = NativeInspector.FromSamples([0, 0, 0, 0, 0, 0], 2, 1, 6, PixelFormatKind.Bgr24);
        using var mixed = NativeInspector.FromSamples([0, 0, 0, 255, 255, 255], 2, 1, 6, PixelFormatKind.Bgr24);
        var color = NativeAdvancedTools.MeasureColorDifference(mixed, black, null);
        Near(color.MeanDeltaE, 50, 0.001);
        Near(color.MaximumDeltaE, 100, 0.001);
        Near(NativeAdvancedTools.MeasureColorDifference(mixed, black, new Roi(0, 0, 1, 1)).MeanDeltaE, 0);
        ExpectInvalid(() => NativeAdvancedTools.MeasureColorDifference(mixed, image, null));
    }

    private static void Near(double actual, double expected, double tolerance = 1e-6) =>
        Require(double.IsFinite(actual) && Math.Abs(actual - expected) <= tolerance,
            $"量測真值 {expected}，實際 {actual}，容許差 {tolerance}。");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static void ExpectInvalid(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException("無效原生工具輸入未被拒絕。");
    }
}
