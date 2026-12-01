using System.Security.Cryptography;

namespace VisionPro
{
    /// <summary>使用原生檢測規則對標記樣本執行可重現的門檻訓練與獨立驗證。</summary>
    internal static class SampleTrainer
    {
        internal const          int             MaxPerLabel = 200;
        private static readonly HashSet<string> Extensions  = new(StringComparer.OrdinalIgnoreCase) { ".png", ".bmp", ".jpg", ".jpeg", ".pgm", ".ppm" };

        internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

        internal static Dataset ReadDataset(string goodFolder, string badFolder, IEnumerable<string> excludedHashes, CancellationToken token, IProgress<string>? progress = null)
        {
            var seen    = new HashSet<string>(excludedHashes, StringComparer.Ordinal);
            var samples = new List<Sample>();
            Scan(goodFolder, true);
            Scan(badFolder,  false);
            return new Dataset(samples.ToArray());

            void Scan(string directory, bool good)
            {
                token.ThrowIfCancellationRequested();

                if(!Directory.Exists(directory))
                {
                    throw new DirectoryNotFoundException(directory);
                }
                string label = good ? "良品" : "不良品";

                // Enumerate with an explicit upper bound before sorting. Do not silently drop samples.
                var files = Directory.EnumerateFiles(directory).Where(x => Extensions.Contains(Path.GetExtension(x))).Take(MaxPerLabel + 1).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();

                if(files.Length == 0)
                {
                    throw new InvalidDataException($"{label}資料夾沒有支援的影像：{directory}");
                }

                if(files.Length > MaxPerLabel)
                {
                    throw new InvalidDataException($"{label}資料夾最多 {MaxPerLabel} 張；請先整理樣本。");
                }

                foreach(string path in files)
                {
                    token.ThrowIfCancellationRequested();
                    progress?.Report($"核對{label}樣本：{Path.GetFileName(path)}");
                    string hash = Hash(Runtime.ReadImageBytes(path));

                    if(!seen.Add(hash))
                    {
                        throw new InvalidDataException($"影像內容重複（標準樣本、訓練、驗證或同組）：{path}");
                    }
                    samples.Add(new Sample(path, hash, good));
                }
            }
        }

        /// <summary>評分候選門檻，並可選擇以同一校正快照準備標準與訓練影像。</summary>
        internal static TrainingResult Train(Dataset dataset, byte[] golden, InspectionTool initial, int bitDepth, CancellationToken token, IProgress<string>? progress = null, PublishedRecipe? calibrationRecipe = null)
        {
            int   max        = bitDepth == 16 ? 65535 : 255;
            int[] candidates = Thresholds(initial.Threshold, max);
            var   scores     = Evaluate(dataset, golden, initial, candidates, token, progress, calibrationRecipe);

            // An evaluation error cannot be treated as a correct rejection or ignored.
            // Equal scores prefer the threshold closest to the user's initial value, then the lower value.
            var best = scores.Where(s => s.Errors == 0).OrderBy(s => s.BadAccepted).ThenBy(s => s.GoodRejected).ThenBy(s => Math.Abs(s.Threshold - initial.Threshold)).ThenBy(s => s.Threshold).FirstOrDefault();
            return new TrainingResult(dataset, scores, best);
        }

        /// <summary>以固定門檻驗證獨立樣本，並可選擇套用與訓練相同的校正快照。</summary>
        internal static Score Validate(Dataset dataset, byte[] golden, InspectionTool tool, CancellationToken token, IProgress<string>? progress = null, PublishedRecipe? calibrationRecipe = null) => Evaluate(dataset, golden, tool, [tool.Threshold], token, progress, calibrationRecipe)[0];

        private static int[] Thresholds(int initial, int max)
        {
            var values = new HashSet<int> { 0, max, Math.Clamp(initial, 0, max) };

            for(int i = 1; i < 8; i++)
                values.Add((int)Math.Round(max * i / 8.0));
            int localStep = Math.Max(1, max / 32);

            for(int i = -2; i <= 2; i++)
                values.Add(Math.Clamp(initial + i * localStep, 0, max));
            return values.Order().ToArray();
        }

        /// <summary>對每張候選與標準影像使用相同校正及 ToolExecutor 的逐 ROI 判定規則。</summary>
        private static Score[] Evaluate(Dataset dataset, byte[] golden, InspectionTool template, int[] thresholds, CancellationToken token, IProgress<string>? progress, PublishedRecipe? calibrationRecipe)
        {
            ArgumentNullException.ThrowIfNull(golden);

            if(template.Kind is not (ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference))
            {
                throw new ArgumentException("參數建議僅適用於亮區、暗區及基準差異工具。");
            }
            token.ThrowIfCancellationRequested();
            using var rawReference      = NativeInspector.Open(golden);
            using var preparedReference = calibrationRecipe is null ? null : Runtime.PrepareFrame(calibrationRecipe, rawReference, DateTimeOffset.UtcNow);
            var       reference         = preparedReference ?? rawReference;
            var       counters          = thresholds.Select(x => new Counter(x)).ToArray();
            int       processed         = 0;

            foreach(var sample in dataset.Samples)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report($"檢測 {processed + 1}/{dataset.Samples.Length}：{Path.GetFileName(sample.Path)}");

                try
                {
                    // Check the same bytes that are passed into OpenCV, not merely the original path.
                    byte[] encoded = Runtime.ReadImageBytes(sample.Path);

                    if(Hash(encoded) != sample.Hash)
                    {
                        throw new InvalidDataException("影像內容已變更，請重新選取樣本。");
                    }
                    token.ThrowIfCancellationRequested();
                    using var rawCandidate      = NativeInspector.Open(encoded);
                    using var preparedCandidate = calibrationRecipe is null ? null : Runtime.PrepareFrame(calibrationRecipe, rawCandidate, DateTimeOffset.UtcNow);
                    var       candidate         = preparedCandidate ?? rawCandidate;

                    if(candidate.Width != reference.Width || candidate.Height != reference.Height || candidate.BitDepth != reference.BitDepth)
                    {
                        throw new InvalidDataException($"影像尺寸或位元深度與標準樣本不符：{candidate.Width}×{candidate.Height}, {candidate.BitDepth}-bit。");
                    }

                    foreach(var counter in counters)
                    {
                        token.ThrowIfCancellationRequested();

                        try
                        {
                            var result = ToolExecutor.Execute(candidate, template.Kind == ToolKind.GoldenDifference ? reference : null, template with { Threshold = counter.Threshold }, render: false);

                            using(result.Overlay)
                            {
                                token.ThrowIfCancellationRequested();
                                counter.Add(sample, result.Passed);
                            }
                        }
                        catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException))
                        {
                            counter.Error(sample, ex);
                        }
                    }
                }
                catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    foreach(var counter in counters)
                        counter.Error(sample, ex);
                }
                processed++;
            }
            token.ThrowIfCancellationRequested();
            return counters.Select(x => x.Finish()).ToArray();
        }

        internal sealed record Sample(string Path, string Hash, bool IsGood);

        internal sealed record Dataset(Sample[] Samples)
        {
            internal int Good { get => Samples.Count(x => x.IsGood); }
            internal int Bad  { get => Samples.Length - Good; }
        }

        internal sealed record Score(int Threshold, int GoodAccepted, int GoodRejected, int BadAccepted, int BadRejected, int GoodErrors, int BadErrors, string[] ErrorDetails)
        {
            internal int Errors    { get => GoodErrors   + BadErrors; }
            internal int GoodCount { get => GoodAccepted + GoodRejected + GoodErrors; }
            internal int BadCount  { get => BadAccepted  + BadRejected  + BadErrors; }
        }

        internal sealed record TrainingResult(Dataset Dataset, Score[] Scores, Score? Best);

        private sealed class Counter(int threshold)
        {
            private readonly List<string> _details = [];
            private          int          _goodAccepted, _goodRejected, _badAccepted, _badRejected, _goodErrors, _badErrors;

            internal int Threshold { get; } = threshold;

            internal void Add(Sample sample, bool passed)
            {
                if(sample.IsGood)
                {
                    if(passed)
                    {
                        _goodAccepted++;
                    }
                    else
                    {
                        _goodRejected++;
                    }
                }
                else
                {
                    if(passed)
                    {
                        _badAccepted++;
                    }
                    else
                    {
                        _badRejected++;
                    }
                }
            }

            internal void Error(Sample sample, Exception exception)
            {
                if(sample.IsGood)
                {
                    _goodErrors++;
                }
                else
                {
                    _badErrors++;
                }

                // Store bounded diagnostic text; all errors are still counted.
                if(_details.Count < 12)
                {
                    string message = exception.Message;

                    if(message.Length > 500)
                    {
                        message = message[..500] + "…";
                    }
                    _details.Add($"{(sample.IsGood ? "良品" : "不良品")} | {sample.Path} | {message}");
                }
            }

            internal Score Finish() => new(Threshold, _goodAccepted, _goodRejected, _badAccepted, _badRejected, _goodErrors, _badErrors, _details.ToArray());
        }
    }
}
