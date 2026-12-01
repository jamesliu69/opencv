using System.Buffers.Binary;

namespace VisionPro
{
    /// <summary>獨立驗證 ABI2 進階工具的 managed struct、SafeHandle 與原圖座標。</summary>
    internal static class AdvancedToolsVerification
    {
        /// <summary>以已知像素真值驗證進階量測、候選階段預覽及無效輸入拒絕。</summary>
        internal static void Run()
        {
            const int width  = 40, height = 30, stride = width * 2 + 4;
            var       pixels = new byte[height * stride];

            for(int y = 0; y < height; y++)
                for(int x = 0; x < width; x++)
                {
                    ushort value = (x >= 6 && x < 16 && y >= 8 && y < 14) || (x >= 20 && x < 24 && y >= 20 && y < 23) ? (ushort)30001 : (ushort)30000;
                    BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(y * stride + x * 2, 2), value);
                }
            using var image = NativeInspector.FromSamples(pixels, width, height, stride, PixelFormatKind.Mono16);
            var       roi   = new Roi(2, 3, 30, 25);
            var       blob  = NativeAdvancedTools.AnalyzeBlobs(image, roi, 30000.5, false, 2);
            Require(blob.Count == 2 && blob.TotalAreaPx == 72 && blob.LargestAreaPx == 60,                                            "原生 Blob 計數／面積 marshaling 不符。");
            Require(blob.X     == 6 && blob.Y           == 8  && blob.Width         == 10 && blob.Height == 6 && blob.HoleCount == 0, "原生 Blob 外框或孔洞 marshaling 不符。");
            Near(blob.CentroidX,      10.5);
            Near(blob.CentroidY,      10.5);
            Near(blob.PerimeterPx,    28);
            Near(blob.Circularity,    4 * Math.PI * 45 / (28 * 28));
            Near(blob.Rectangularity, 1);
            Near(blob.Solidity,       1);
            Near(blob.AspectRatio,    10.0 / 6);
            var detail = NativeAdvancedTools.AnalyzeContourDetails(image, roi, 30000.5, false, 2);
            Require(detail.ContourCount == 2 && detail.HierarchyDepth == 1 && detail.GeometryValid && detail.AngleValid && detail.HullVertices == 4 && detail.ApproximationVertices == 4 && detail.DefectCount == 0, "原生輪廓階層／外框／凸包 marshaling 不符。");
            Near(detail.CenterX,            10.5);
            Near(detail.CenterY,            10.5);
            Near(detail.HullArea,           45);
            Near(detail.HullPerimeter,      28);
            Near(detail.Major,              9);
            Near(detail.Minor,              5);
            Near(detail.Angle,              0);
            Near(detail.MaximumDefectDepth, 0);
            Require(!NativeAdvancedTools.AnalyzeContourDetails(image, roi, 30001, false, 1).GeometryValid, "空輪廓不可產生量測值。");
            var empty = NativeAdvancedTools.AnalyzeBlobs(image, roi, 30001, false, 2);
            Require(empty.Count == 0 && empty.TotalAreaPx == 0 && empty.LargestAreaPx == 0 && empty.Width == 0, "無物件應回傳空結果。");
            ExpectInvalid(() => NativeAdvancedTools.MeasureShape(image, roi, 30000.5, false, 2, AdvancedShapeKind.Line));
            ExpectInvalid(() => NativeAdvancedTools.AnalyzeBlobs(image, new Roi(39, 0, 2, 2), 30000, false, 1));

            using(var filtered = NativeAdvancedTools.SegmentCandidates(image, roi, 30000.5, false, 2, 20, out var automatic))
            {
                Require(filtered.Width == width && filtered.Height == height && filtered.BitDepth == 8 && filtered.Channels == 1 && automatic == new Roi(19, 19, 6, 5), "候選篩選影像或自動 ROI 不符。");
                var qualified = NativeAdvancedTools.AnalyzeBlobs(filtered, automatic, 127, false, 2);
                Require(qualified.Count == 1 && qualified.TotalAreaPx == 12 && qualified.X == 20 && qualified.Y == 20, "候選篩選未沿用原圖座標或面積上下限。");
            }

            foreach(var stage in Enum.GetValues<SegmentationPreviewStage>())
            {
                using var preview    = NativeAdvancedTools.PreviewSegmentation(image, roi, 30000.5, false, 2, stage, 20);
                var       foreground = NativeAdvancedTools.AnalyzeBlobs(preview, null, 127, false, 1);
                Require(foreground.TotalAreaPx == (stage == SegmentationPreviewStage.BinaryMask ? 72 : stage == SegmentationPreviewStage.FilteredMask ? 12 : 10), "候選階段預覽像素真值不符。");
            }
            ExpectInvalid(() => NativeAdvancedTools.PreviewSegmentation(image, roi, 30000.5, false, 2, (SegmentationPreviewStage)99).Dispose());
            var tool               = new InspectionTool(Guid.NewGuid(), "候選面積", ToolKind.BlobAnalysis, true, roi, 30000, 2, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { AutomaticRoi = true, Advanced = new AdvancedLimits(AdvancedMetric.TotalArea, false, 12, 12, 12) { CandidateMaximumArea = 20 } };
            var measuredCandidates = ToolExecutor.Execute(image, null, tool, false);
            Require(measuredCandidates.Passed && measuredCandidates.Overlay is null && measuredCandidates.Measurements!.Single(m => m.Name == "總面積").Value == 12, "自動 ROI 與候選篩選未接到工具執行或非預覽仍產生疊圖。");

            foreach(var stage in Enum.GetValues<SegmentationPreviewStage>())
            {
                var       preview = ToolExecutor.Execute(image, null, tool, true, previewStage: stage);
                using var overlay = preview.Overlay;
                Require(preview.Passed && overlay is not null && overlay.Width == width && overlay.Height == height && overlay.GetPixel(20, 20).R == 255 && overlay.GetPixel(6, 8).R == (stage == SegmentationPreviewStage.BinaryMask ? 255 : 0), "執行階段預覽與同次量測不符。");
            }
            ExpectInvalid(() => ToolExecutor.Execute(image, null, tool with { Regions = [roi, roi] }, true,  previewStage: SegmentationPreviewStage.BinaryMask));
            ExpectInvalid(() => ToolExecutor.Execute(image, null, tool,                               false, previewStage: SegmentationPreviewStage.BinaryMask));
            var ambiguousShape = tool with { Kind = ToolKind.LineFit, Advanced = new AdvancedLimits(AdvancedMetric.Major, false, 5, 0, 100) };
            ExpectInvalid(() => ToolExecutor.Execute(image, null, ambiguousShape, false));
            var failedPreview = ToolExecutor.Execute(image, null, ambiguousShape, true, previewStage: SegmentationPreviewStage.FilteredContours);

            using(failedPreview.Overlay)
                Require(!failedPreview.Passed && failedPreview.StatusOverride == InspectionStatus.ERROR && failedPreview.Note.Contains("exactly one qualifying component", StringComparison.Ordinal) && failedPreview.Overlay is not null, "形狀量測 ERROR 未保留錯誤訊息與真實輪廓預覽。");
            var linePixels = new byte[40 * 20];

            for(int x = 6; x <= 30; x++)
                linePixels[9 * 40 + x] = 255;
            using var line = NativeInspector.FromSamples(linePixels, 40, 20, 40, PixelFormatKind.Mono8);
            var       fit  = NativeAdvancedTools.MeasureShape(line, new Roi(2, 2, 36, 16), 100, false, 2, AdvancedShapeKind.Line);
            Near(fit.CenterX,      18);
            Near(fit.CenterY,      9);
            Near(fit.MajorPx,      24);
            Near(fit.MinorPx,      0);
            Near(fit.AngleDegrees, 0);
            Near(fit.RmsErrorPx,   0);
            ExpectInvalid(() => NativeAdvancedTools.MeasureShape(line, new Roi(6, 2, 30, 16), 100, false, 2, AdvancedShapeKind.Line));
            using var black = NativeInspector.FromSamples([0, 0, 0, 0, 0, 0],       2, 1, 6, PixelFormatKind.Bgr24);
            using var mixed = NativeInspector.FromSamples([0, 0, 0, 255, 255, 255], 2, 1, 6, PixelFormatKind.Bgr24);
            var       color = NativeAdvancedTools.MeasureColorDifference(mixed, black, null);
            Near(color.MeanDeltaE,                                                                         50,  0.001);
            Near(color.MaximumDeltaE,                                                                      100, 0.001);
            Near(NativeAdvancedTools.MeasureColorDifference(mixed, black, new Roi(0, 0, 1, 1)).MeanDeltaE, 0);
            ExpectInvalid(() => NativeAdvancedTools.MeasureColorDifference(mixed, image, null));
        }

        private static void Near(double actual, double expected, double tolerance = 1e-6) => Require(double.IsFinite(actual) && Math.Abs(actual - expected) <= tolerance, $"量測真值 {expected}，實際 {actual}，容許差 {tolerance}。");

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException(message);
            }
        }

        private static void ExpectInvalid(Action action)
        {
            try
            {
                action();
            }
            catch(InvalidDataException)
            {
                return;
            }
            throw new InvalidDataException("無效原生工具輸入未被拒絕。");
        }
    }
}
