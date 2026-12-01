using System.Runtime.InteropServices;

namespace VisionPro
{
    internal enum AdvancedShapeKind
    {
        Line    = 0,
        Circle  = 1,
        Ellipse = 2,
    }

    internal enum SegmentationPreviewStage
    {
        BinaryMask       = 0,
        FilteredMask     = 1,
        FilteredContours = 2,
    }

    /// <summary>前景像素數，以及最大物件的外框、中心及外輪廓特徵；無物件時各值為零。</summary>
    internal sealed record BlobAnalysis(int Count, int TotalAreaPx, int LargestAreaPx, int X, int Y, int Width, int Height, double CentroidX, double CentroidY, double PerimeterPx, double Circularity, double Rectangularity, double Solidity, double AspectRatio, int HoleCount);

    /// <summary>
    ///     原圖像素量測。線段 MajorPx 為投影長度、MinorPx 為零；圓形兩軸均為直徑。
    ///     橢圓為完整長短軸，角度為影像座標下的長軸方向 [0,180)，殘差為徑向 RMS。
    /// </summary>
    internal sealed record ShapeMeasurement(double CenterX, double CenterY, double MajorPx, double MinorPx, double AngleDegrees, double RmsErrorPx);

    /// <summary>逐像素 sRGB D65 CIE76 色差；不包含校色或對位。</summary>
    internal sealed record ColorDifference(double MeanDeltaE, double MaximumDeltaE);

    internal sealed record ContourDetails(int ContourCount, int HierarchyDepth, bool GeometryValid, bool AngleValid, int HullVertices, int ApproximationVertices, int DefectCount, double HullArea, double HullPerimeter, double CenterX, double CenterY, double Major, double Minor, double Angle, double MaximumDefectDepth);

    internal static class NativeAdvancedTools
    {
        /// <summary>輸出與實際量測共用分割條件的原圖尺寸 8-bit 遮罩或輪廓，呼叫端須釋放影像。</summary>
        internal static VisionImage PreviewSegmentation(VisionImage image, Roi? roi, double threshold, bool dark, int minimumArea, SegmentationPreviewStage stage, int maximumArea = int.MaxValue) => SegmentCandidates(image, roi, threshold, dark, minimumArea, maximumArea, out var _, stage);

        /// <summary>篩選候選元件並回傳帶一像素邊距的自動檢區；影像與座標皆維持原圖大小。</summary>
        internal static VisionImage SegmentCandidates(VisionImage image, Roi? roi, double threshold, bool dark, int minimumArea, int maximumArea, out Roi detectedRegion, SegmentationPreviewStage stage = SegmentationPreviewStage.FilteredMask)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;
            var region = GetRegion(image, roi);
            int status = AdvancedMethods.SegmentationPreview(image.Handle, in region, threshold, dark ? 1 : 0, minimumArea, maximumArea, (int)stage, out var detected, out ImageHandle handle);

            try
            {
                NativeMethods.Check(status);

                if(handle.IsInvalid)
                {
                    throw new InvalidDataException("原生分割預覽回傳無效影像。");
                }
                detectedRegion = new Roi(detected.X, detected.Y, detected.Width, detected.Height);
                return new VisionImage(handle);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        public static BlobAnalysis AnalyzeBlobs(VisionImage image, Roi? roi, double threshold, bool dark, int minimumArea)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;
            var region = GetRegion(image, roi);
            NativeMethods.Check(AdvancedMethods.Analyze(image.Handle, in region, threshold, dark ? 1 : 0, minimumArea, out var result));
            return new BlobAnalysis(result.Count, result.TotalAreaPx, result.LargestAreaPx, result.X, result.Y, result.Width, result.Height, result.CentroidX, result.CentroidY, result.PerimeterPx, result.Circularity, result.Rectangularity, result.Solidity, result.AspectRatio, result.HoleCount);
        }

        public static ShapeMeasurement MeasureShape(VisionImage image, Roi? roi, double threshold, bool dark, int minimumArea, AdvancedShapeKind kind)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;
            var region = GetRegion(image, roi);
            NativeMethods.Check(AdvancedMethods.Shape(image.Handle, in region, threshold, dark ? 1 : 0, minimumArea, (int)kind, out var result));
            return new ShapeMeasurement(result.CenterX, result.CenterY, result.MajorPx, result.MinorPx, result.AngleDegrees, result.RmsErrorPx);
        }

        public static ContourDetails AnalyzeContourDetails(VisionImage image, Roi? roi, double threshold, bool dark, int minimumArea)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;
            var region = GetRegion(image, roi);
            NativeMethods.Check(AdvancedMethods.ContourDetails(image.Handle, in region, threshold, dark ? 1 : 0, minimumArea, out var r));
            return new ContourDetails(r.ContourCount, r.HierarchyDepth, r.GeometryValid != 0, r.AngleValid != 0, r.HullVertices, r.ApproximationVertices, r.DefectCount, r.HullArea, r.HullPerimeter, r.CenterX, r.CenterY, r.Major, r.Minor, r.Angle, r.MaximumDefectDepth);
        }

        public static ColorDifference MeasureColorDifference(VisionImage candidate, VisionImage reference, Roi? roi)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            ArgumentNullException.ThrowIfNull(reference);
            _ = NativeInspector.AbiVersion;
            var region = GetRegion(candidate, roi);
            NativeMethods.Check(AdvancedMethods.Color(candidate.Handle, reference.Handle, in region, out var result));
            return new ColorDifference(result.MeanDeltaE, result.MaximumDeltaE);
        }

        private static NativeMethods.Rect GetRegion(VisionImage image, Roi? roi)
        {
            Roi region = roi ?? new Roi(0, 0, image.Width, image.Height);
            return new NativeMethods.Rect { X = region.X, Y = region.Y, Width = region.Width, Height = region.Height };
        }
    }

    internal static class AdvancedMethods
    {
        private const string Library = "VisionPro.Native.dll";

        /// <summary>由原生候選分割取得可釋放影像及原圖座標的自動檢區。</summary>
        [DllImport(Library, EntryPoint = "vp_segmentation_preview", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int SegmentationPreview(ImageHandle image, in NativeMethods.Rect roi, double threshold, int dark, int minimumArea, int maximumArea, int stage, out NativeMethods.Rect detectedRegion, out ImageHandle output);

        [DllImport(Library, EntryPoint = "vp_analyze_blobs", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Analyze(ImageHandle image, in NativeMethods.Rect roi, double threshold, int dark, int minimumArea, out BlobResult result);

        [DllImport(Library, EntryPoint = "vp_analyze_contour_details", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int ContourDetails(ImageHandle image, in NativeMethods.Rect roi, double threshold, int dark, int minimumArea, out ContourDetailResult result);

        [DllImport(Library, EntryPoint = "vp_measure_shape", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Shape(ImageHandle image, in NativeMethods.Rect roi, double threshold, int dark, int minimumArea, int kind, out ShapeResult result);

        [DllImport(Library, EntryPoint = "vp_color_difference", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Color(ImageHandle candidate, ImageHandle reference, in NativeMethods.Rect roi, out ColorResult result);

        [StructLayout(LayoutKind.Sequential)]
        internal struct BlobResult
        {
            public int    Count,     TotalAreaPx, LargestAreaPx, X,           Y,              Width,    Height, HoleCount;
            public double CentroidX, CentroidY,   PerimeterPx,   Circularity, Rectangularity, Solidity, AspectRatio;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ShapeResult
        {
            public double CenterX, CenterY, MajorPx, MinorPx, AngleDegrees, RmsErrorPx;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ContourDetailResult
        {
            public int    ContourCount, HierarchyDepth,        GeometryValid, AngleValid;
            public int    HullVertices, ApproximationVertices, DefectCount,   Reserved;
            public double HullArea,     HullPerimeter,         CenterX,       CenterY, Major, Minor, Angle, MaximumDefectDepth;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ColorResult
        {
            public double MeanDeltaE, MaximumDeltaE;
        }
    }
}
