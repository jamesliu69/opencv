using System.Diagnostics;
using System.Globalization;

namespace VisionPro
{
    internal sealed record AiEvaluationSample(string RelativePath,  string Sha256,         int ExpectedClass, int PredictedClass, double Score, double ElapsedMs);
    internal sealed record AiConfusionCell(int       ExpectedClass, int    PredictedClass, int Count);

    internal sealed record AiEvaluationReport(Guid ModelId, int ModelVersion, string ManifestSha256, AiTaskKind TaskKind, double? MaximumAnomalyScore, IReadOnlyList<string> Labels, IReadOnlyList<AiEvaluationSample> Samples, IReadOnlyList<AiConfusionCell> Confusion)
    {
        internal int     Correct       { get => Samples.Count(s => s.ExpectedClass == s.PredictedClass); }
        internal double? Accuracy      { get => Samples.Count == 0 ? null : (double)Correct / Samples.Count; }
        internal double? MeanElapsedMs { get => Samples.Count == 0 ? null : Samples.Average(s => s.ElapsedMs); }
        internal double? MaxElapsedMs  { get => Samples.Count == 0 ? null : Samples.Max(s => s.ElapsedMs); }

        internal double? P95ElapsedMs
        {
            get
            {
                if(Samples.Count == 0)
                {
                    return null;
                }
                var times = Samples.Select(s => s.ElapsedMs).Order().ToArray();
                return times[(int)Math.Ceiling(times.Length * .95) - 1];
            }
        }
    }

    /// <summary>
    ///     Image-level ground-truth evaluation on a separately supplied, explicitly labelled
    ///     local dataset. No automatic threshold fitting, training, device access or data upload.
    ///     Dataset root contains class-index folders (0,1,...), each containing images only.
    /// </summary>
    internal static class AiModelEvaluation
    {
        internal const int  MaximumSamples      = 1000;
        private const  long MaximumDatasetBytes = 4L * 1024 * 1024 * 1024;

        internal static AiEvaluationReport Evaluate(AiModelRepository repository, AiModelVersion model, string datasetRoot, bool independentDatasetConfirmed, double? maximumAnomalyScore, CancellationToken token = default(CancellationToken))
        {
            if(!independentDatasetConfirmed)
            {
                throw new InvalidOperationException("須確認獨立測試樣本、人工真值標籤及本機合法使用權利。");
            }
            token.ThrowIfCancellationRequested();

            if(model.Settings.TaskKind is not (AiTaskKind.Classification or AiTaskKind.AnomalyDetection))
            {
                throw new InvalidDataException("影像級混淆矩陣只適用分類與 scalar 異常偵測；不以影像級標籤冒充物件或像素級真值。");
            }

            if(model.Settings.TaskKind == AiTaskKind.AnomalyDetection)
            {
                AiClassifier.ValidateThreshold(maximumAnomalyScore ?? throw new ArgumentException("缺少異常分數門檻。"));
            }
            else if(maximumAnomalyScore is not null)
            {
                throw new ArgumentException("分類評估使用 argmax，不接受異常分數門檻。");
            }

            if(repository.Load(model.Id, model.Version) != model)
            {
                throw new InvalidDataException("評估模型版本或 manifest 已變更。");
            }
            string root = Path.GetFullPath(datasetRoot);
            RequirePlain(root, directory: true);
            string[]                       labels = model.Settings.Labels;
            List<(string Path, int Label)> paths  = new();

            foreach(string folder in Directory.EnumerateFileSystemEntries(root))
            {
                token.ThrowIfCancellationRequested();
                RequirePlain(folder, directory: true);
                string name = Path.GetFileName(folder);

                if(!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index < 0 || index >= labels.Length || name != index.ToString(CultureInfo.InvariantCulture))
                {
                    throw new InvalidDataException("測試資料夾名稱必須為模型類別 index（0、1…）。");
                }
                bool hasFile = false;

                foreach(string path in Directory.EnumerateFileSystemEntries(folder))
                {
                    token.ThrowIfCancellationRequested();
                    RequirePlain(path, directory: false);
                    string ext = Path.GetExtension(path).ToLowerInvariant();

                    if(ext is not (".png" or ".bmp" or ".jpg" or ".jpeg" or ".pgm" or ".ppm" or ".tif" or ".tiff"))
                    {
                        throw new InvalidDataException("獨立測試集包含非支援影像檔案。");
                    }
                    paths.Add((path, index));
                    hasFile = true;

                    if(paths.Count > MaximumSamples)
                    {
                        throw new InvalidDataException($"測試集最多 {MaximumSamples} 張；不允許靜默截斷。");
                    }
                }

                if(!hasFile)
                {
                    throw new InvalidDataException("測試集包含空類別資料夾。");
                }
            }

            if(paths.Count == 0)
            {
                throw new InvalidDataException("沒有測試樣本。");
            }
            List<AiEvaluationSample> samples = new(paths.Count);
            HashSet<string>          hashes  = new(StringComparer.Ordinal);
            long                     total   = 0;

            foreach((string Path, int Label) item in paths.OrderBy(p => p.Label).ThenBy(p => p.Path, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                RequirePlain(item.Path, directory: false);
                byte[] bytes;

                using(FileStream input = new(item.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if(input.Length is <= 0 or > RecipeRepository.MaxEncodedBytes)
                    {
                        throw new InvalidDataException("測試影像大小無效。");
                    }
                    total = checked(total + input.Length);

                    if(total > MaximumDatasetBytes)
                    {
                        throw new InvalidDataException("測試資料集超過 4 GiB。");
                    }
                    bytes = new byte[(int)input.Length];

                    for(int offset = 0; offset < bytes.Length;)
                    {
                        token.ThrowIfCancellationRequested();
                        int count = input.Read(bytes, offset, Math.Min(65536, bytes.Length - offset));

                        if(count == 0)
                        {
                            throw new EndOfStreamException("測試影像讀取不完整。");
                        }
                        offset += count;
                    }
                }
                string hash = ResultFileCodec.Hash(bytes);

                if(!hashes.Add(hash))
                {
                    throw new InvalidDataException("測試集包含內容相同的影像（可能重複計數或標籤衝突）。");
                }
                token.ThrowIfCancellationRequested();
                using VisionImage image = NativeInspector.Open(bytes);
                Stopwatch         watch = Stopwatch.StartNew();
                int               predicted;
                double            score;

                if(model.Settings.TaskKind == AiTaskKind.AnomalyDetection)
                {
                    AiAnomalyScore anomaly = AiClassifier.ScoreAnomaly(repository, model, image, token);
                    score     = anomaly.Score;
                    predicted = AiAnomalyRules.IsAccepted(anomaly, maximumAnomalyScore!.Value) ? 0 : 1;
                }
                else
                {
                    AiClassification classification = AiClassifier.Predict(repository, model, image, token);
                    score     = classification.Confidence;
                    predicted = classification.ClassIndex;
                }
                token.ThrowIfCancellationRequested();
                samples.Add(new AiEvaluationSample(Path.GetRelativePath(root, item.Path).Replace('\\', '/'), hash, item.Label, predicted, score, watch.Elapsed.TotalMilliseconds));
            }
            token.ThrowIfCancellationRequested();
            AiConfusionCell[] confusion = samples.GroupBy(x => (x.ExpectedClass, x.PredictedClass)).OrderBy(g => g.Key.ExpectedClass).ThenBy(g => g.Key.PredictedClass).Select(g => new AiConfusionCell(g.Key.ExpectedClass, g.Key.PredictedClass, g.Count())).ToArray();
            return new AiEvaluationReport(model.Id, model.Version, model.ManifestSha256, model.Settings.TaskKind, maximumAnomalyScore, Array.AsReadOnly(labels), samples.AsReadOnly(), Array.AsReadOnly(confusion));
        }

        internal static void RequirePlain(string path, bool directory)
        {
            for(string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current), directory = true)
            {
                FileAttributes attributes = File.GetAttributes(current);

                if((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 || (attributes & FileAttributes.Directory) != 0 != directory)
                {
                    throw new InvalidDataException("測試集禁止非一般檔案、子層資料夾與 reparse point。");
                }
            }
        }
    }
}
