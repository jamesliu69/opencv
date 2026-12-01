using System.Diagnostics;

namespace VisionPro
{
    internal sealed record AiAnomalyScore(double Score, double ElapsedMs);

    internal static partial class AiClassifier
    {
        internal static AiAnomalyScore ScoreAnomaly(AiModelRepository repository, AiModelVersion model, VisionImage candidate, CancellationToken token, Roi? region = null)
        {
            var       watch   = Stopwatch.StartNew();
            Rectangle crop    = NativeRegion(candidate, region, token);
            using var preview = NativeInspector.Preview(candidate);
            var       result  = ScoreAnomaly(repository, model, preview, token, crop);
            return result with { ElapsedMs = watch.Elapsed.TotalMilliseconds };
        }

        internal static AiAnomalyScore ScoreAnomaly(AiModelRepository repository, AiModelVersion model, Bitmap candidate, CancellationToken token, Rectangle? region = null)
        {
            if(model.Settings.TaskKind != AiTaskKind.AnomalyDetection)
            {
                throw new InvalidDataException("模型任務不是異常偵測。");
            }
            var watch = Stopwatch.StartNew();
            (float[] values, AiModelShape _) = RunTensor(repository, model, candidate, token, region);

            if(values.Length != 1 || !float.IsFinite(values[0]) || values[0] is < 0 or > 1)
            {
                throw new InvalidDataException("異常分數須為單一有限 [0,1] float32 數值，不自動截斷或轉換。");
            }
            token.ThrowIfCancellationRequested();
            return new AiAnomalyScore(values[0], watch.Elapsed.TotalMilliseconds);
        }
    }

    internal static class AiAnomalyRules
    {
        internal static bool IsAccepted(AiAnomalyScore result, double maximumScore)
        {
            AiClassifier.ValidateThreshold(maximumScore);

            if(!double.IsFinite(result.Score) || result.Score is < 0 or > 1)
            {
                throw new InvalidDataException("異常分數超出契約。");
            }
            return result.Score <= maximumScore;
        }

        internal static Bitmap Render(VisionImage candidate, AiAnomalyScore result, double maximumScore, Roi? region = null)
        {
            bool accepted = IsAccepted(result, maximumScore);

            if(region is not null && !region.Fits(candidate.Width, candidate.Height))
            {
                throw new InvalidDataException("異常偵測 ROI 超出影像。");
            }
            Bitmap image = NativeInspector.Preview(candidate);

            try
            {
                using Graphics graphics = Graphics.FromImage(image);
                using Pen      pen      = new(accepted ? Color.LimeGreen : Color.OrangeRed, 2);
                Roi            roi      = region ?? new Roi(0, 0, candidate.Width, candidate.Height);
                graphics.DrawRectangle(pen, roi.X, roi.Y, roi.Width - 1, roi.Height - 1);
                return image;
            }
            catch
            {
                image.Dispose();
                throw;
            }
        }
    }
}
