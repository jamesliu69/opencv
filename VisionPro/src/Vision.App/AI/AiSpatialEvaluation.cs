using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    internal sealed record SpatialEvaluationClass(int ClassIndex, long Truth, long Predicted, long TruePositive, double? AveragePrecision50)
    {
        internal long    FalsePositive { get => Predicted - TruePositive; }
        internal long    FalseNegative { get => Truth     - TruePositive; }
        internal double? Precision     { get => Predicted             == 0 ? null : (double)TruePositive / Predicted; }
        internal double? Recall        { get => Truth                 == 0 ? null : (double)TruePositive / Truth; }
        internal double? IoU           { get => Truth + FalsePositive == 0 ? null : (double)TruePositive / (Truth + FalsePositive); }
    }

    internal sealed record SpatialEvaluationSample(string File, string Sha256, string? MaskSha256, long Truth, long Predicted, long TruePositive, long Unknown, double ElapsedMs);

    internal sealed record SpatialEvaluationReport(AiModelVersion Model, string TruthSha256, double Confidence, double? Nms, SpatialEvaluationClass[] Classes, SpatialEvaluationSample[] Samples)
    {
        internal double? Map50   { get => Mean(Classes.Select(c => c.AveragePrecision50)); }
        internal double? MeanIoU { get => Mean(Classes.Select(c => c.IoU)); }

        internal double? PixelAccuracy { get => Samples.Sum(s => s.Truth) is long count && count > 0 ? (double)Samples.Sum(s => s.TruePositive) / count : null; }

        private static double? Mean(IEnumerable<double?> values)
        {
            var defined = values.OfType<double>().ToArray();
            return defined.Length == 0 ? null : defined.Average();
        }

        internal string Describe()
        {
            string Percent(double? value) => value.HasValue ? value.Value.ToString("P2", CultureInfo.InvariantCulture) : "N/A";
            bool detection = Model.Settings.TaskKind == AiTaskKind.ObjectDetection;
            var  times     = Samples.Select(s => s.ElapsedMs).Order().ToArray();
            var  b         = new StringBuilder();
            b.AppendLine($"模型 {Model.Id:N} v{Model.Version} / Manifest {Model.ManifestSha256}");
            b.AppendLine($"Truth XML SHA-256 {TruthSha256}; 樣本 {Samples.Length}; Confidence {Confidence:G9}");

            if(detection)
            {
                b.AppendLine($"IoU ≥ 0.50；NMS {Nms:G9}；mAP50 {Percent(Map50)}（全部非零分數、NMS 後；無真值類別不列入平均）");
            }
            else
            {
                b.AppendLine($"輸出網格 mIoU {Percent(MeanIoU)}；Pixel accuracy {Percent(PixelAccuracy)}；未知格 {Samples.Sum(s => s.Unknown)}（計為錯誤）");
            }
            b.AppendLine($"CPU 推論含模型驗證／載入：mean {times.Average():F2} / p95 {times[(int)Math.Ceiling(times.Length * .95) - 1]:F2} / max {times[^1]:F2} ms");
            b.AppendLine("類別 | 真值 | 預測 | TP | FP | FN | Precision | Recall | " + (detection ? "AP50" : "IoU"));
            var labels = Model.Settings.Labels;

            foreach(var c in Classes)
                b.AppendLine($"{c.ClassIndex} {labels[c.ClassIndex]} | {c.Truth} | {c.Predicted} | {c.TruePositive} | {c.FalsePositive} | {c.FalseNegative} | {Percent(c.Precision)} | {Percent(c.Recall)} | {Percent(detection ? c.AveragePrecision50 : c.IoU)}");
            b.AppendLine("逐樣本：檔案 / 真值 / 預測 / TP / 未知 / ms / 原圖 SHA-256 / 遮罩 SHA-256");

            foreach(var s in Samples)
                b.AppendLine($"{s.File} | {s.Truth} | {s.Predicted} | {s.TruePositive} | {s.Unknown} | {s.ElapsedMs:F2} | {s.Sha256} | {s.MaskSha256 ?? "—"}");
            b.AppendLine("僅此獨立測試集；不代表客戶量產精度、光學條件或模型訓練成效。");
            return b.ToString();
        }
    }

    /// <summary>
    ///     Local, explicitly annotated full-image evaluation. Boxes use original pixel edges;
    ///     segmentation masks contain integer class indices on the exact output grid (no implicit resampling).
    /// </summary>
    internal static class AiSpatialEvaluation
    {
        private const long MaxBytes         = 4L * 1024 * 1024 * 1024;
        private const int  MaxTruthXmlBytes = 32 * 1024 * 1024;
        private const int  MaxMaskBytes     = 32 * 1024 * 1024;
        private const int  MaxObjects       = 100_000;
        private const long MaxCells         = 100_000_000;

        internal static SpatialEvaluationReport Evaluate(AiModelRepository repository, AiModelVersion model, string datasetRoot, bool independentDatasetConfirmed, double confidence, double? nms, CancellationToken token = default(CancellationToken))
        {
            if(!independentDatasetConfirmed)
            {
                throw new InvalidOperationException("須確認獨立測試樣本、人工真值及本機使用權利。");
            }
            token.ThrowIfCancellationRequested();
            bool detection = model.Settings.TaskKind == AiTaskKind.ObjectDetection;

            if(!detection && model.Settings.TaskKind != AiTaskKind.SemanticSegmentation)
            {
                throw new InvalidDataException("僅支援物件偵測／語意分割的空間標註評估。");
            }
            AiClassifier.ValidateThreshold(confidence);

            if(detection)
            {
                AiClassifier.ValidateThreshold(nms ?? throw new ArgumentException("缺少 NMS 門檻。"));
            }
            else if(nms is not null)
            {
                throw new ArgumentException("語意分割不接受 NMS。");
            }

            if(repository.Load(model.Id, model.Version) != model)
            {
                throw new InvalidDataException("模型版本已變更。");
            }
            string root = Path.GetFullPath(datasetRoot);
            AiModelEvaluation.RequirePlain(root, true);
            string                      imageRoot  = Path.Combine(root, "images"), maskRoot = Path.Combine(root, "masks");
            Dictionary<string, string>  images     = ReadDirectory(imageRoot, false);
            Dictionary<string, string>? masks      = detection ? null : ReadDirectory(maskRoot, true);
            byte[]                      truthBytes = Read(Path.Combine(root, "truth.xml"), MaxTruthXmlBytes, token);
            using MemoryStream          stream     = new(truthBytes, writable: false);
            using XmlReader             reader     = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxTruthXmlBytes, IgnoreComments = true });
            XElement                    truthRoot  = XDocument.Load(reader).Root ?? throw new InvalidDataException("缺少真值 XML。");
            RequireElement(truthRoot, "SpatialTruth", "version", "task");

            if(Attr(truthRoot, "version") != "1" || Attr(truthRoot, "task") != model.Settings.TaskKind.ToString())
            {
                throw new InvalidDataException("真值 XML 版本或任務不符。");
            }
            XElement[] entries = truthRoot.Elements().ToArray();

            if(entries.Length is < 1 or > AiModelEvaluation.MaximumSamples || entries.Length != images.Count)
            {
                throw new InvalidDataException("每張影像須有唯一真值，最多 1000 張，不能靜默忽略樣本。");
            }
            int                           classCount = model.Settings.Labels.Length;
            long[]                        expected   = new long[classCount], predicted = new long[classCount], correct = new long[classCount];
            List<RankedPrediction>[]      rankings   = Enumerable.Range(0, classCount).Select(_ => new List<RankedPrediction>()).ToArray();
            HashSet<string>               hashes     = new(StringComparer.Ordinal);
            List<SpatialEvaluationSample> samples    = new(entries.Length);
            long                          bytesRead  = truthBytes.LongLength, cells = 0, objects = 0;

            foreach(XElement entry in entries.OrderBy(e => Attr(e, "file"), StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                RequireElement(entry, "Sample", "file", "width", "height");
                string filename = Attr(entry, "file");

                if(!images.Remove(filename, out string? path))
                {
                    throw new InvalidDataException("真值影像不存在或重複：" + filename);
                }
                byte[] bytes = Read(path, RecipeRepository.MaxEncodedBytes, token);
                bytesRead = checked(bytesRead + bytes.LongLength);

                if(bytesRead > MaxBytes)
                {
                    throw new InvalidDataException("評估資料超過 4 GiB。");
                }
                string hash = ResultFileCodec.Hash(bytes);

                if(!hashes.Add(hash))
                {
                    throw new InvalidDataException("評估資料含重複原圖內容。");
                }
                using VisionImage image = NativeInspector.Open(bytes);

                if(Int(entry, "width") != image.Width || Int(entry, "height") != image.Height)
                {
                    throw new InvalidDataException("人工標註尺寸與原圖不符：" + filename);
                }

                if(detection)
                {
                    TruthBox[] boxes = entry.Elements().Select(e => ReadBox(e, image, classCount)).ToArray();

                    if(boxes.Length > 4096 || boxes.Distinct().Count() != boxes.Length)
                    {
                        throw new InvalidDataException("每張真值最多 4096 個框，不允許重複標註。");
                    }
                    AiDetectionResult result = AiClassifier.Detect(repository, model, image, token, confidenceThreshold: 0, nmsThreshold: nms!.Value);
                    objects += boxes.Length + result.Objects.Length;

                    if(objects > MaxObjects)
                    {
                        throw new InvalidDataException("評估總真值與預測框超過 100000。");
                    }

                    foreach(TruthBox box in boxes)
                    {
                        expected[box.ClassIndex]++;
                    }
                    bool[] matched = new bool[boxes.Length];
                    long   hits    = 0, count = 0;

                    foreach(AiDetectedObject item in result.Objects.OrderByDescending(o => o.Confidence))
                    {
                        token.ThrowIfCancellationRequested();
                        int    best    = -1;
                        double overlap = 0.5;

                        for(int i = 0; i < boxes.Length; i++)
                        {
                            if(matched[i] || boxes[i].ClassIndex != item.ClassIndex)
                            {
                                continue;
                            }
                            double iou = IoU(boxes[i].Bounds, item.Bounds);

                            if(iou >= overlap && (best < 0 || iou > overlap))
                            {
                                best    = i;
                                overlap = iou;
                            }
                        }
                        bool hit = best >= 0;

                        if(hit)
                        {
                            matched[best] = true;
                        }
                        rankings[item.ClassIndex].Add(new RankedPrediction(item.Confidence, hit));

                        if(item.Confidence < confidence)
                        {
                            continue;
                        }
                        predicted[item.ClassIndex]++;
                        count++;

                        if(hit)
                        {
                            correct[item.ClassIndex]++;
                            hits++;
                        }
                    }
                    samples.Add(new SpatialEvaluationSample(filename, hash, null, boxes.Length, count, hits, 0, result.ElapsedMs));
                }
                else
                {
                    XElement[] children = entry.Elements().ToArray();

                    if(children.Length != 1)
                    {
                        throw new InvalidDataException("每張分割影像須有一份 CSV 真值遮罩。");
                    }
                    XElement mask = children[0];
                    RequireElement(mask, "Mask", "file");

                    if(mask.HasElements || !masks!.Remove(Attr(mask, "file"), out string? maskPath))
                    {
                        throw new InvalidDataException("真值遮罩不存在或重複。");
                    }
                    byte[] maskBytes = Read(maskPath, MaxMaskBytes, token);
                    bytesRead = checked(bytesRead + maskBytes.LongLength);

                    if(bytesRead > MaxBytes)
                    {
                        throw new InvalidDataException("評估資料超過 4 GiB。");
                    }
                    AiSegmentationResult result = AiClassifier.Segment(repository, model, image, token, confidenceThreshold: confidence);
                    cells += result.ClassIndices.Length;

                    if(cells > MaxCells)
                    {
                        throw new InvalidDataException("評估輸出網格總計超過一億格。");
                    }
                    using StreamReader rows = new(new MemoryStream(maskBytes, false), new UTF8Encoding(false, true), false);
                    long               hits = 0, unknown = 0;

                    for(int y = 0; y < result.Height; y++)
                    {
                        token.ThrowIfCancellationRequested();
                        string[]? row = rows.ReadLine()?.Split(',');

                        if(row is null || row.Length != result.Width)
                        {
                            throw new InvalidDataException("CSV 遮罩必須使用模型輸出的精確網格尺寸。");
                        }

                        for(int x = 0; x < result.Width; x++)
                        {
                            if(!int.TryParse(row[x], NumberStyles.None, CultureInfo.InvariantCulture, out int cls) || cls < 0 || cls >= classCount)
                            {
                                throw new InvalidDataException("CSV 遮罩含無效類別 index。");
                            }
                            int actual = result.ClassIndices[y * result.Width + x];
                            expected[cls]++;

                            if(actual < 0)
                            {
                                unknown++;
                                continue;
                            }
                            predicted[actual]++;

                            if(actual == cls)
                            {
                                correct[cls]++;
                                hits++;
                            }
                        }
                    }

                    if(rows.ReadLine() is not null)
                    {
                        throw new InvalidDataException("CSV 遮罩有多餘資料列。");
                    }
                    samples.Add(new SpatialEvaluationSample(filename, hash, ResultFileCodec.Hash(maskBytes), result.ClassIndices.Length, result.ClassIndices.Length - unknown, hits, unknown, result.ElapsedMs));
                }
            }

            if(images.Count != 0 || masks?.Count > 0)
            {
                throw new InvalidDataException("有未標註影像或未引用遮罩。");
            }
            token.ThrowIfCancellationRequested();
            SpatialEvaluationClass[] classes = Enumerable.Range(0, classCount).Select(i => new SpatialEvaluationClass(i, expected[i], predicted[i], correct[i], detection ? AveragePrecision(rankings[i], expected[i]) : null)).ToArray();
            return new SpatialEvaluationReport(model, ResultFileCodec.Hash(truthBytes), confidence, nms, classes, samples.ToArray());
        }

        private static double? AveragePrecision(List<RankedPrediction> predictions, long truth)
        {
            if(truth == 0)
            {
                return null;
            }
            RankedPrediction[] ranked    = predictions.OrderByDescending(p => p.Score).ToArray();
            double[]           precision = new double[ranked.Length];
            long               hits      = 0;

            for(int i = 0; i < ranked.Length; i++)
            {
                if(ranked[i].TruePositive)
                {
                    hits++;
                }
                precision[i] = (double)hits / (i + 1);
            }
            double envelope = 0, sum = 0;

            for(int i = ranked.Length - 1; i >= 0; i--)
            {
                envelope = Math.Max(envelope, precision[i]);

                if(ranked[i].TruePositive)
                {
                    sum += envelope;
                }
            }
            return sum / truth;
        }

        private static TruthBox ReadBox(XElement e, VisionImage image, int classCount)
        {
            RequireElement(e, "Box", "class", "x", "y", "width", "height");

            if(e.HasElements)
            {
                throw new InvalidDataException("Box 不得有子元素。");
            }
            int    cls = Int(e, "class");
            double x   = Number(e, "x"), y = Number(e, "y"), w = Number(e, "width"), h = Number(e, "height");

            if(cls < 0 || cls >= classCount || x < 0 || y < 0 || w <= 0 || h <= 0 || x + w > image.Width || y + h > image.Height || (float)w <= 0 || (float)h <= 0)
            {
                throw new InvalidDataException("人工真值框越界或類別無效。");
            }
            RectangleF rect = RectangleF.FromLTRB((float)x, (float)y, (float)(x + w), (float)(y + h));

            if(rect.Width <= 0 || rect.Height <= 0)
            {
                throw new InvalidDataException("真值框小於可表示精度。");
            }
            return new TruthBox(cls, rect);
        }

        private static double IoU(RectangleF a, RectangleF b)
        {
            double width  = Math.Min(a.Right,  b.Right)  - Math.Max(a.Left, b.Left);
            double height = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top,  b.Top);

            if(width <= 0 || height <= 0)
            {
                return 0;
            }
            double intersection = width * height;
            return intersection / ((double)a.Width * a.Height + (double)b.Width * b.Height - intersection);
        }

        private static Dictionary<string, string> ReadDirectory(string path, bool mask)
        {
            AiModelEvaluation.RequirePlain(path, true);
            Dictionary<string, string> files = new(StringComparer.Ordinal);

            foreach(string file in Directory.EnumerateFileSystemEntries(path))
            {
                AiModelEvaluation.RequirePlain(file, false);
                string ext = Path.GetExtension(file).ToLowerInvariant();

                if(mask ? ext != ".csv" : ext is not (".png" or ".bmp" or ".jpg" or ".jpeg" or ".pgm" or ".ppm" or ".tif" or ".tiff"))
                {
                    throw new InvalidDataException("資料集包含非支援檔案：" + Path.GetFileName(file));
                }
                files.Add(Path.GetFileName(file), file);

                if(files.Count > AiModelEvaluation.MaximumSamples)
                {
                    throw new InvalidDataException("資料集最多 1000 張。");
                }
            }
            return files;
        }

        private static byte[] Read(string path, long limit, CancellationToken token)
        {
            AiModelEvaluation.RequirePlain(path, false);
            using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(input.Length <= 0 || input.Length > limit)
            {
                throw new InvalidDataException("評估檔案大小無效。");
            }
            byte[] bytes = new byte[(int)input.Length];

            for(int i = 0; i < bytes.Length;)
            {
                token.ThrowIfCancellationRequested();
                int count = Math.Min(65536, bytes.Length - i);
                input.ReadExactly(bytes.AsSpan(i, count));
                i += count;
            }
            return bytes;
        }

        private static void RequireElement(XElement e, string name, params string[] attributes)
        {
            if(e.Name != name || e.Attributes().Count() != attributes.Length || attributes.Any(a => e.Attribute(a) is null) || e.Nodes().Any(n => n is XText t && !string.IsNullOrWhiteSpace(t.Value) || n is not (XText or XElement)))
            {
                throw new InvalidDataException("真值 XML 格式無效：" + name);
            }
        }

        private static string Attr(XElement e, string name) => e.Attribute(name)?.Value ?? throw new InvalidDataException("缺少真值欄位：" + name);

        private static int Int(XElement e, string name) => int.TryParse(Attr(e, name), NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : throw new InvalidDataException("真值整數無效：" + name);

        private static double Number(XElement e, string name) => double.TryParse(Attr(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : throw new InvalidDataException("真值數值無效：" + name);

        private sealed record TruthBox(int            ClassIndex, RectangleF Bounds);
        private sealed record RankedPrediction(double Score,      bool       TruePositive);
    }
}
