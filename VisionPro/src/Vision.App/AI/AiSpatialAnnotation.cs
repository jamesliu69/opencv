using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    internal sealed record AnnotationBox(int      ClassIndex, Roi    Bounds);
    internal sealed record AnnotationImage(string File,       int    Width,  int  Height, string Sha256, long Bytes);
    internal sealed record AnnotationMask(string  File,       string Sha256, long Bytes,  int[]  Classes);

    /// <summary>New independent evaluation truth only; source images and masks are read-only.</summary>
    internal sealed class AiSpatialAnnotation
    {
        private const    long                       MaxBytes    = 4L * 1024 * 1024 * 1024;
        private const    int                        MaxXmlBytes = 32 * 1024 * 1024;
        private readonly Dictionary<string, Entry>  _entries    = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _images;
        private readonly Dictionary<string, string> _masks;
        private readonly string                     _root;
        private readonly AiModelSettings            _settings;

        internal AiSpatialAnnotation(string root, AiModelSettings settings, int gridWidth = 0, int gridHeight = 0)
        {
            settings.Validate();

            if(settings.TaskKind is not (AiTaskKind.ObjectDetection or AiTaskKind.SemanticSegmentation))
            {
                throw new InvalidDataException("此工具僅適用物件偵測與語意分割。");
            }
            _root      = Path.GetFullPath(root);
            _settings  = settings;
            GridWidth  = gridWidth;
            GridHeight = gridHeight;

            if(!IsDetection && (gridWidth is < 1 or > 2048 || gridHeight is < 1 or > 2048 || (long)gridWidth * gridHeight * settings.Labels.Length > 16_777_216))
            {
                throw new InvalidDataException("分割輸出網格不符模型限制。");
            }
            AiModelEvaluation.RequirePlain(_root, true);
            RequireNewTruth();
            _images = Enumerate("images", false);
            _masks  = IsDetection ? new Dictionary<string, string>(StringComparer.Ordinal) : Enumerate("masks", true);

            if(_images.Count == 0 || (!IsDetection && _images.Count != _masks.Count))
            {
                throw new InvalidDataException("須提供至少一張影像，分割須每張影像各一份 CSV 遮罩。");
            }
        }

        internal int      GridWidth               { get; }
        internal int      GridHeight              { get; }
        internal string[] Files                   { get => _images.Keys.Order(StringComparer.Ordinal).ToArray(); }
        internal string[] MaskFiles               { get => _masks.Keys.Order(StringComparer.Ordinal).ToArray(); }
        internal int      Reviewed                { get => _entries.Count; }
        internal bool     IsDetection             { get => _settings.TaskKind == AiTaskKind.ObjectDetection; }
        internal bool     IsReviewed(string file) => _entries.ContainsKey(file);

        internal (AnnotationImage Info, Bitmap Preview) OpenImage(string file, CancellationToken token = default(CancellationToken))
        {
            byte[]            bytes = Read(_images[file], RecipeRepository.MaxEncodedBytes, token);
            using VisionImage image = NativeInspector.Open(bytes);

            if(image.BitDepth != 8)
            {
                throw new InvalidDataException("AI 評估僅支援 8-bit 原圖。");
            }
            token.ThrowIfCancellationRequested();
            return (new AnnotationImage(file, image.Width, image.Height, ResultFileCodec.Hash(bytes), bytes.LongLength), NativeInspector.Preview(image));
        }

        internal AnnotationMask OpenMask(string file, CancellationToken token = default(CancellationToken))
        {
            if(IsDetection)
            {
                throw new InvalidOperationException("物件偵測不接受遮罩。");
            }
            byte[]             bytes   = Read(_masks[file], MaxXmlBytes, token);
            int[]              classes = new int[checked(GridWidth * GridHeight)];
            using StreamReader reader  = new(new MemoryStream(bytes, false), new UTF8Encoding(false, true), false);
            int                count   = _settings.Labels.Length;

            for(int y = 0; y < GridHeight; y++)
            {
                token.ThrowIfCancellationRequested();
                string[]? row = reader.ReadLine()?.Split(',');

                if(row is null || row.Length != GridWidth)
                {
                    throw new InvalidDataException("CSV 遮罩尺寸必須與模型輸出網格完全相同。");
                }

                for(int x = 0; x < GridWidth; x++)
                {
                    if(!int.TryParse(row[x], NumberStyles.None, CultureInfo.InvariantCulture, out int cls) || cls < 0 || cls >= count)
                    {
                        throw new InvalidDataException("CSV 遮罩含無效類別 index。");
                    }
                    classes[y * GridWidth + x] = cls;
                }
            }

            if(reader.ReadLine() is not null)
            {
                throw new InvalidDataException("CSV 遮罩有多餘資料列。");
            }
            return new AnnotationMask(file, ResultFileCodec.Hash(bytes), bytes.LongLength, classes);
        }

        internal void Confirm(AnnotationImage image, IEnumerable<AnnotationBox> boxes, bool explicitNegative, AnnotationMask? mask = null)
        {
            if(!_images.ContainsKey(image.File) || image.Width <= 0 || image.Height <= 0)
            {
                throw new InvalidDataException("影像不屬於此資料集。");
            }
            AnnotationBox[] items = boxes.ToArray();

            if(IsDetection)
            {
                if(mask is not null || (items.Length == 0) != explicitNegative || items.Length > 4096 || items.Distinct().Count() != items.Length || items.Any(b => b.ClassIndex < 0 || b.ClassIndex >= _settings.Labels.Length || !b.Bounds.Fits(image.Width, image.Height)))
                {
                    throw new InvalidDataException("請確認有效且不重複的框；無框須明確標記為負樣本。");
                }
            }
            else if(items.Length != 0 || explicitNegative || mask is null || !_masks.ContainsKey(mask.File) || mask.Classes.Length != GridWidth * GridHeight || _entries.Values.Any(e => e.Image.File != image.File && e.Mask?.File == mask.File))
            {
                throw new InvalidDataException("每張分割影像須對應唯一且有效的 CSV 遮罩。");
            }
            _entries[image.File] = new Entry(image, items, mask is null ? null : mask with { Classes = [] });
        }

        internal void Unconfirm(string file) => _entries.Remove(file);

        internal void Save(Func<bool> authorized, CancellationToken token = default(CancellationToken))
        {
            token.ThrowIfCancellationRequested();

            if(!authorized())
            {
                throw new UnauthorizedAccessException("沒有標註存檔權限。");
            }
            AiModelEvaluation.RequirePlain(_root, true);
            RequireNewTruth();

            if(_entries.Count != _images.Count || !SameFiles(_images, Enumerate("images", false)) || (!IsDetection && !SameFiles(_masks, Enumerate("masks", true))))
            {
                throw new InvalidDataException("所有樣本均須確認，且資料集檔案不可在標註期間變動。");
            }
            XElement        manifest = new("SpatialTruth", new XAttribute("version", 1), new XAttribute("task", _settings.TaskKind));
            HashSet<string> hashes   = new(StringComparer.Ordinal);
            long            bytes    = 0, objects = 0, cells = 0;

            foreach(string file in Files)
            {
                token.ThrowIfCancellationRequested();
                Entry  entry  = _entries[file];
                byte[] source = Read(_images[file], RecipeRepository.MaxEncodedBytes, token);
                string hash   = ResultFileCodec.Hash(source);

                if(hash != entry.Image.Sha256 || !hashes.Add(hash))
                {
                    throw new InvalidDataException("原圖已變動或有重複內容：" + file);
                }

                using(VisionImage original = NativeInspector.Open(source))
                {
                    if(original.Width != entry.Image.Width || original.Height != entry.Image.Height || original.BitDepth != 8)
                    {
                        throw new InvalidDataException("人工真值尺寸或位元深度不符：" + file);
                    }
                }
                bytes = checked(bytes + source.LongLength);
                XElement sample = new("Sample", new XAttribute("file", file), new XAttribute("width", entry.Image.Width), new XAttribute("height", entry.Image.Height));

                if(IsDetection)
                {
                    objects += entry.Boxes.Length;

                    if(objects > 100_000)
                    {
                        throw new InvalidDataException("真值框總數超過評估上限。");
                    }

                    foreach(AnnotationBox box in entry.Boxes)
                    {
                        sample.Add(new XElement("Box", new XAttribute("class", box.ClassIndex), new XAttribute("x", box.Bounds.X), new XAttribute("y", box.Bounds.Y), new XAttribute("width", box.Bounds.Width), new XAttribute("height", box.Bounds.Height)));
                    }
                }
                else
                {
                    AnnotationMask mask       = entry.Mask!;
                    AnnotationMask sourceMask = OpenMask(mask.File, token);

                    if(sourceMask.Sha256 != mask.Sha256)
                    {
                        throw new InvalidDataException("CSV 遮罩已變動：" + mask.File);
                    }
                    bytes =  checked(bytes + sourceMask.Bytes);
                    cells += (long)GridWidth * GridHeight;

                    if(cells > 100_000_000)
                    {
                        throw new InvalidDataException("分割網格總數超過評估上限。");
                    }
                    sample.Add(new XElement("Mask", new XAttribute("file", mask.File)));
                }

                if(bytes > MaxBytes)
                {
                    throw new InvalidDataException("資料集超過 4 GiB。");
                }
                manifest.Add(sample);
            }
            using MemoryStream encoded = new();

            using(XmlWriter writer = XmlWriter.Create(encoded, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
            {
                manifest.Save(writer);
            }

            if(encoded.Length > MaxXmlBytes || bytes + encoded.Length > MaxBytes)
            {
                throw new InvalidDataException("真值 XML 或資料集超過評估上限。");
            }
            string temp    = Path.Combine(_root, ".truth-" + Guid.NewGuid().ToString("N") + ".pending");
            bool   created = false;

            try
            {
                token.ThrowIfCancellationRequested();
                AiModelEvaluation.RequirePlain(_root, true);
                RequireNewTruth();

                if(!SameFiles(_images, Enumerate("images", false)) || (!IsDetection && !SameFiles(_masks, Enumerate("masks", true))))
                {
                    throw new InvalidDataException("資料集檔案已變動。");
                }

                using(FileStream output = new(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created          = true;
                    encoded.Position = 0;
                    encoded.CopyTo(output);
                    output.Flush(true);
                }
                token.ThrowIfCancellationRequested();

                if(!authorized())
                {
                    throw new UnauthorizedAccessException("標註存檔權限已失效。");
                }
                AiModelEvaluation.RequirePlain(_root, true);
                File.Move(temp, Path.Combine(_root, "truth.xml"), false);
                created = false;
            }
            finally
            {
                if(created)
                {
                    AiModelEvaluation.RequirePlain(_root, true);
                    AiModelEvaluation.RequirePlain(temp,  false);
                    File.Delete(temp);
                }
            }
        }

        private void RequireNewTruth()
        {
            if(Directory.EnumerateFileSystemEntries(_root).Any(p => string.Equals(Path.GetFileName(p), "truth.xml", StringComparison.OrdinalIgnoreCase)))
            {
                throw new IOException("此資料集已存在 truth.xml；請保留原真值，使用另一個資料集進行新標註。");
            }
        }

        private Dictionary<string, string> Enumerate(string folder, bool mask)
        {
            string path = Path.Combine(_root, folder);
            AiModelEvaluation.RequirePlain(path, true);
            Dictionary<string, string> files = new(StringComparer.Ordinal);

            foreach(string file in Directory.EnumerateFileSystemEntries(path))
            {
                AiModelEvaluation.RequirePlain(file, false);
                string ext = Path.GetExtension(file).ToLowerInvariant();

                if(mask ? ext != ".csv" : ext is not (".png" or ".bmp" or ".jpg" or ".jpeg" or ".pgm" or ".ppm" or ".tif" or ".tiff"))
                {
                    throw new InvalidDataException("資料集含非支援檔案：" + Path.GetFileName(file));
                }
                files.Add(Path.GetFileName(file), file);

                if(files.Count > AiModelEvaluation.MaximumSamples)
                {
                    throw new InvalidDataException("資料集最多 1000 張。");
                }
            }
            return files;
        }

        private static bool SameFiles(Dictionary<string, string> a, Dictionary<string, string> b) => a.Count == b.Count && a.Keys.All(b.ContainsKey);

        private static byte[] Read(string path, int limit, CancellationToken token)
        {
            AiModelEvaluation.RequirePlain(path, false);
            using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(input.Length <= 0 || input.Length > limit)
            {
                throw new InvalidDataException("標註檔案大小無效。");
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

        private sealed record Entry(AnnotationImage Image, AnnotationBox[] Boxes, AnnotationMask? Mask);
    }
}
