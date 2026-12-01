using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace VisionPro
{
    internal sealed record AiDetectedObject(int ClassIndex, string Label, double Confidence, RectangleF Bounds);

    internal sealed record AiDetectionResult(AiDetectedObject[] Objects, double ElapsedMs)
    {
        internal int       ClassCount { get; init; }
        internal Rectangle Region     { get; init; }
    }

    internal sealed record AiSegmentationResult(int Width, int Height, Rectangle Region, int[] ClassIndices, float[] Confidences, double ElapsedMs)
    {
        internal int ClassCount   { get; init; }
        internal int UnknownCount { get => ClassIndices.Count(c => c == -1); }
    }

    internal static partial class AiClassifier
    {
        internal static AiDetectionResult Detect(AiModelRepository repository, AiModelVersion model, VisionImage candidate, CancellationToken token, Roi? region = null, double confidenceThreshold = 0.5, double nmsThreshold = 0.45)
        {
            Rectangle crop    = NativeRegion(candidate, region, token);
            using var preview = NativeInspector.Preview(candidate);
            return Detect(repository, model, preview, token, crop, confidenceThreshold, nmsThreshold);
        }

        internal static AiDetectionResult Detect(AiModelRepository repository, AiModelVersion model, Bitmap candidate, CancellationToken token, Rectangle? region = null, double confidenceThreshold = 0.5, double nmsThreshold = 0.45)
        {
            if(model.Settings.TaskKind != AiTaskKind.ObjectDetection)
            {
                throw new InvalidDataException("模型任務不是物件偵測。");
            }
            ValidateThreshold(confidenceThreshold);
            ValidateThreshold(nmsThreshold);
            var       watch = Stopwatch.StartNew();
            Rectangle crop  = region ?? new Rectangle(0, 0, candidate.Width, candidate.Height);
            (float[] values, AiModelShape _) = RunTensor(repository, model, candidate, token, crop);
            AiDetectedObject[] objects = DecodeDetections(values, model.Settings, crop, confidenceThreshold, nmsThreshold, token);
            token.ThrowIfCancellationRequested();
            return new AiDetectionResult(objects, watch.Elapsed.TotalMilliseconds) { Region = crop, ClassCount = model.Settings.Labels.Length };
        }

        internal static AiSegmentationResult Segment(AiModelRepository repository, AiModelVersion model, VisionImage candidate, CancellationToken token, Roi? region = null, double confidenceThreshold = 0.5)
        {
            Rectangle    crop    = NativeRegion(candidate, region, token);
            using Bitmap preview = NativeInspector.Preview(candidate);
            return Segment(repository, model, preview, token, crop, confidenceThreshold);
        }

        internal static AiSegmentationResult Segment(AiModelRepository repository, AiModelVersion model, Bitmap candidate, CancellationToken token, Rectangle? region = null, double confidenceThreshold = 0.5)
        {
            if(model.Settings.TaskKind != AiTaskKind.SemanticSegmentation)
            {
                throw new InvalidDataException("模型任務不是語意分割。");
            }
            ValidateThreshold(confidenceThreshold);
            Stopwatch watch = Stopwatch.StartNew();
            Rectangle crop  = region ?? new Rectangle(0, 0, candidate.Width, candidate.Height);
            (float[] values, AiModelShape shape) = RunTensor(repository, model, candidate, token, crop);
            (int[] indices, float[] confidences) = DecodeSegmentation(values, shape, model.Settings.OutputKind, confidenceThreshold, token);
            token.ThrowIfCancellationRequested();
            return new AiSegmentationResult(shape.OutputWidth, shape.OutputHeight, crop, indices, confidences, watch.Elapsed.TotalMilliseconds) { ClassCount = shape.Classes };
        }

        private static Rectangle NativeRegion(VisionImage candidate, Roi? region, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            if(candidate.BitDepth != 8)
            {
                throw new InvalidDataException("AI 目前僅支援 8-bit 影像，禁止隱含降位元。");
            }

            if(region is not null && !region.Fits(candidate.Width, candidate.Height))
            {
                throw new InvalidDataException("AI ROI 超出影像邊界。");
            }
            return region is null ? new Rectangle(0, 0, candidate.Width, candidate.Height) : new Rectangle(region.X, region.Y, region.Width, region.Height);
        }

        internal static void ValidateThreshold(double value)
        {
            if(!double.IsFinite(value) || value is < 0 or > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "AI 門檻須介於 0 與 1。");
            }
        }

        // [1,N,6]: x1,y1,x2,y2 are model input pixel edges, score is a probability,
        // class is an integer index. An all-zero row is padding; no YOLO heuristics.
        internal static AiDetectedObject[] DecodeDetections(float[] values, AiModelSettings settings, Rectangle crop, double confidenceThreshold, double nmsThreshold, CancellationToken token)
        {
            settings.Validate();
            ValidateThreshold(confidenceThreshold);
            ValidateThreshold(nmsThreshold);

            if(settings.TaskKind != AiTaskKind.ObjectDetection || values.Length % 6 != 0 || values.Length is < 6 or > 24576 || crop.Width <= 0 || crop.Height <= 0)
            {
                throw new InvalidDataException("物件偵測 tensor 或 ROI 無效。");
            }
            string[]               labels     = settings.Labels;
            List<AiDetectedObject> candidates = new();

            for(int i = 0; i < values.Length; i += 6)
            {
                token.ThrowIfCancellationRequested();
                ReadOnlySpan<float> row = values.AsSpan(i, 6);
                float               x1  = row[0], y1 = row[1], x2 = row[2], y2 = row[3], score = row[4], cls = row[5];

                if(!float.IsFinite(x1) || !float.IsFinite(y1) || !float.IsFinite(x2) || !float.IsFinite(y2) || !float.IsFinite(score) || !float.IsFinite(cls) || score is < 0 or > 1 || cls < 0 || cls >= labels.Length || cls != MathF.Truncate(cls))
                {
                    throw new InvalidDataException("偵測列含無效座標、信心值或類別索引。");
                }

                if(x1 == 0 && y1 == 0 && x2 == 0 && y2 == 0 && score == 0 && cls == 0)
                {
                    continue;
                }

                if(x2 <= x1 || y2 <= y1)
                {
                    throw new InvalidDataException("偵測框須滿足 x2 > x1、y2 > y1。");
                }

                if(score == 0 || score < confidenceThreshold)
                {
                    continue;
                }
                float left  = Math.Clamp(x1, 0, settings.Width), top    = Math.Clamp(y1, 0, settings.Height);
                float right = Math.Clamp(x2, 0, settings.Width), bottom = Math.Clamp(y2, 0, settings.Height);

                if(right <= left || bottom <= top)
                {
                    continue;
                }
                float MapX(float value) => (float)(crop.X + (double)value / settings.Width  * crop.Width);
                float MapY(float value) => (float)(crop.Y + (double)value / settings.Height * crop.Height);
                candidates.Add(new AiDetectedObject((int)cls, labels[(int)cls], score, RectangleF.FromLTRB(MapX(left), MapY(top), MapX(right), MapY(bottom))));
            }
            List<AiDetectedObject> kept = new();

            // OrderByDescending is stable; equal scores retain original output row order.
            foreach(AiDetectedObject candidate in candidates.OrderByDescending(c => c.Confidence))
            {
                token.ThrowIfCancellationRequested();

                if(!kept.Any(existing => existing.ClassIndex == candidate.ClassIndex && IoU(existing.Bounds, candidate.Bounds) > nmsThreshold))
                {
                    kept.Add(candidate);
                }
            }
            return kept.ToArray();
        }

        private static double IoU(RectangleF a, RectangleF b)
        {
            RectangleF overlap      = RectangleF.Intersect(a, b);
            double     intersection = (double)overlap.Width * overlap.Height;

            if(intersection <= 0)
            {
                return 0;
            }
            return intersection / ((double)a.Width * a.Height + (double)b.Width * b.Height - intersection);
        }

        // Channel-major output [1,C,H,W]; argmax; ties choose lowest index.
        // A pixel below threshold has class -1; confidence is still the actual maximum.
        internal static (int[] Indices, float[] Confidences) DecodeSegmentation(float[] values, AiModelShape shape, AiOutputKind kind, double threshold, CancellationToken token)
        {
            ValidateThreshold(threshold);

            if(shape.TaskKind != AiTaskKind.SemanticSegmentation || shape.Classes is < 2 or > 4096 || shape.OutputWidth is < 1 or > 2048 || shape.OutputHeight is < 1 or > 2048 || (long)shape.Classes * shape.OutputWidth * shape.OutputHeight > 16_777_216 || !Enum.IsDefined(kind))
            {
                throw new InvalidDataException("語意分割規格無效。");
            }
            int plane = checked(shape.OutputWidth * shape.OutputHeight);

            if(values.Length != (long)plane * shape.Classes)
            {
                throw new InvalidDataException("語意分割 tensor 大小不符。");
            }
            int[]   indices     = new int[plane];
            float[] confidences = new float[plane];

            for(int i = 0; i < plane; i++)
            {
                if((i & 1023) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }
                float  max   = float.NegativeInfinity;
                int    index = 0;
                double sum   = 0;

                for(int c = 0; c < shape.Classes; c++)
                {
                    float value = values[c * plane + i];

                    if(!float.IsFinite(value) || (kind == AiOutputKind.Probabilities && value is < 0 or > 1))
                    {
                        throw new InvalidDataException("語意分割分數含非有限值或無效機率。");
                    }

                    if(value > max)
                    {
                        max   = value;
                        index = c;
                    }

                    if(kind == AiOutputKind.Probabilities)
                    {
                        sum += value;
                    }
                }
                double confidence;

                if(kind == AiOutputKind.Logits)
                {
                    for(int c = 0; c < shape.Classes; c++)
                    {
                        sum += Math.Exp((double)values[c * plane + i] - max);
                    }
                    confidence = 1 / sum;
                }
                else
                {
                    if(Math.Abs(sum - 1) > 0.001)
                    {
                        throw new InvalidDataException("語意分割每個像素的機率總和須接近 1。");
                    }
                    confidence = max;
                }
                indices[i]     = confidence >= threshold ? index : -1;
                confidences[i] = (float)confidence;
            }
            return (indices, confidences);
        }
    }

    internal static class AiSpatialRules
    {
        internal static bool DetectionCount(AiDetectionResult result, int classIndex, int min, int max)
        {
            if(classIndex < 0 || classIndex >= result.ClassCount || min < 0 || (max != -1 && max < min))
            {
                throw new ArgumentException("偵測類別或數量允收範圍無效（max=-1 為無上限）。");
            }
            int count = result.Objects.Count(o => o.ClassIndex == classIndex);
            return count >= min && (max == -1 || count <= max);
        }

        internal static double Coverage(AiSegmentationResult result, int classIndex)
        {
            if(classIndex < 0 || classIndex >= result.ClassCount || result.Width <= 0 || result.Height <= 0 || result.ClassIndices.Length != (long)result.Width * result.Height)
            {
                throw new ArgumentException("分割類別或遮罩尺寸無效。");
            }
            return (double)result.ClassIndices.Count(c => c == classIndex) / result.ClassIndices.Length;
        }

        // Unknown pixels never silently count as acceptable background. Coverage uses all grid cells.
        internal static bool SegmentationCoverage(AiSegmentationResult result, int classIndex, double min, double max)
        {
            AiClassifier.ValidateThreshold(min);
            AiClassifier.ValidateThreshold(max);

            if(max < min)
            {
                throw new ArgumentException("分割面積比例允收範圍無效。");
            }
            double coverage = Coverage(result, classIndex);
            return result.UnknownCount == 0 && coverage >= min && coverage <= max;
        }

        internal static Bitmap RenderDetection(VisionImage candidate, AiDetectionResult result)
        {
            if(result.Region.Width <= 0 || result.Region.Height <= 0 || !new Rectangle(0, 0, candidate.Width, candidate.Height).Contains(result.Region))
            {
                throw new InvalidDataException("偵測疊圖 ROI 不在來源影像範圍內。");
            }
            Bitmap image = NativeInspector.Preview(candidate);

            try
            {
                using Graphics   graphics   = Graphics.FromImage(image);
                using Pen        pen        = new(Color.LimeGreen, 2);
                using Font       font       = new(FontFamily.GenericSansSerif, 10, FontStyle.Bold, GraphicsUnit.Pixel);
                using SolidBrush background = new(Color.FromArgb(210, 0, 0, 0));
                using SolidBrush text       = new(Color.White);

                foreach(AiDetectedObject item in result.Objects)
                {
                    RectangleF box = item.Bounds;
                    graphics.DrawRectangle(pen, box.X, box.Y, Math.Max(0, box.Width - 1), Math.Max(0, box.Height - 1));
                    string label = $"{item.Label} {item.Confidence:P1}";
                    SizeF  size  = graphics.MeasureString(label, font);
                    float  y     = Math.Max(0, box.Y - size.Height);
                    graphics.FillRectangle(background, box.X, y, size.Width, size.Height);
                    graphics.DrawString(label, font, text, box.X, y);
                }
                return image;
            }
            catch
            {
                image.Dispose();
                throw;
            }
        }

        internal static Bitmap RenderSegmentation(VisionImage candidate, AiSegmentationResult result)
        {
            Bitmap image = NativeInspector.Preview(candidate);

            try
            {
                BlendMask(image, result);
                return image;
            }
            catch
            {
                image.Dispose();
                throw;
            }
        }

        internal static void BlendMask(Bitmap image, AiSegmentationResult result)
        {
            Rectangle roi = result.Region;

            if(roi.Width <= 0 || roi.Height <= 0 || !new Rectangle(0, 0, image.Width, image.Height).Contains(roi) || result.Width <= 0 || result.Height <= 0 || result.ClassIndices.Length != (long)result.Width * result.Height || result.ClassIndices.Any(c => c < -1 || c >= result.ClassCount))
            {
                throw new InvalidDataException("分割遮罩或 ROI 無效。");
            }
            Color[] colors = new Color[result.ClassCount];

            for(int i = 0; i < colors.Length; i++)
            {
                colors[i] = ClassColor(i);
            }
            Color      unknown = Color.Magenta;
            BitmapData data    = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);

            try
            {
                byte[] row = new byte[checked(image.Width * 3)];

                for(int y = roi.Top; y < roi.Bottom; y++)
                {
                    int    maskY   = (int)((long)(y - roi.Top) * result.Height / roi.Height);
                    IntPtr address = IntPtr.Add(data.Scan0, checked(y * data.Stride));
                    Marshal.Copy(address, row, 0, row.Length);

                    for(int x = roi.Left; x < roi.Right; x++)
                    {
                        int   maskX = (int)((long)(x - roi.Left) * result.Width / roi.Width);
                        int   cls   = result.ClassIndices[maskY * result.Width + maskX];
                        Color color = cls < 0 ? unknown : colors[cls];
                        int   p     = x                            * 3;
                        row[p]     = (byte)((row[p]     + color.B) / 2);
                        row[p + 1] = (byte)((row[p + 1] + color.G) / 2);
                        row[p + 2] = (byte)((row[p + 2] + color.R) / 2);
                    }
                    Marshal.Copy(row, 0, address, row.Length);
                }
            }
            finally
            {
                image.UnlockBits(data);
            }
        }

        internal static Color ClassColor(int index)
        {
            if(index < 0)
            {
                return Color.Magenta;
            }

            // An odd multiplier permutes all 4096 12-bit indices; no duplicate RGB
            // colors within the supported class range and magenta remains reserved.
            int code = (index * 2357 + 0x75e) & 4095;
            return Color.FromArgb(48 + ((code >> 8) & 15) * 12, 48 + ((code >> 4) & 15) * 12, 48 + (code & 15) * 12);
        }
    }
}
