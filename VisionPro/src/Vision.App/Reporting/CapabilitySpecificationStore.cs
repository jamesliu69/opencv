using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>以每個 Recipe 一份 XML 檔保存 SPC 規格與工程師選定的子組方式。</summary>
    internal sealed class CapabilitySpecificationStore
    {
        private const    int    SchemaVersion    = 1;
        private const    long   MaxDocumentBytes = 4L * 1024 * 1024;
        /// <summary>指向資料根目錄下每個 Recipe 獨立保存 XML 的目錄。</summary>
        private readonly string _directory;

        /// <summary>以資料根目錄決定 Config/Specifications 的持久化位置。</summary>
        internal CapabilitySpecificationStore(string dataRoot)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
            _directory = Path.Combine(Path.GetFullPath(dataRoot), "Config", "Specifications");
        }

        /// <summary>讀取指定 Recipe 的全部規格，並依識別欄位穩定排序。</summary>
        internal IReadOnlyList<QualityStatistics.CapabilitySpecification> LoadForRecipes(IEnumerable<Guid> recipeIds)
        {
            ArgumentNullException.ThrowIfNull(recipeIds);
            Guid[] ids = recipeIds.Distinct().ToArray();

            if(ids.Any(id => id == Guid.Empty))
            {
                throw new ArgumentException("Recipe ID 不可為空白。", nameof(recipeIds));
            }
            return ids.OrderBy(id => id).SelectMany(Load).ToArray();
        }

        /// <summary>讀取單一 Recipe 規格檔；檔案不存在時回傳空清單。</summary>
        internal IReadOnlyList<QualityStatistics.CapabilitySpecification> Load(Guid recipeId)
        {
            if(recipeId == Guid.Empty)
            {
                throw new ArgumentException("Recipe ID 不可為空白。", nameof(recipeId));
            }
            string path = PathFor(recipeId);

            if(!File.Exists(path))
            {
                return [];
            }
            return ReadFile(path, recipeId);
        }

        /// <summary>以正式限制及 XML 解析器讀取任一 Recipe 規格檔。</summary>
        private static IReadOnlyList<QualityStatistics.CapabilitySpecification> ReadFile(string path, Guid recipeId)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(stream.Length is <= 0 or > MaxDocumentBytes)
            {
                throw new InvalidDataException("SPC 規格 XML 超過大小限制。");
            }
            XElement root = ReadDocument(stream);

            try
            {
                return Parse(root, recipeId).AsReadOnly();
            }
            catch(InvalidDataException)
            {
                throw;
            }
            catch(Exception ex) when(ex is FormatException or OverflowException or ArgumentException)
            {
                throw new InvalidDataException("SPC 規格 XML 欄位格式無效。", ex);
            }
        }

        /// <summary>驗證並暫存全部 Recipe 規格，再以鎖定、原子提交與回復確保整組一致。</summary>
        internal void Save(IReadOnlyList<QualityStatistics.CapabilitySpecification> specifications)
        {
            ArgumentNullException.ThrowIfNull(specifications);

            var grouped = specifications.GroupBy(specification =>
                                        {
                                            ValidateSpecification(specification);
                                            return specification.Key.Tool.Recipe.RecipeId;
                                        })
                                        .ToArray();
            var files = new Dictionary<Guid, (byte[] Bytes, QualityStatistics.CapabilitySpecification[] Items)>();

            foreach(var group in grouped)
            {
                var items = group.OrderBy(x => x.Key.Tool.Recipe.RecipeVersion).ThenBy(x => x.Key.Tool.Recipe.RecipeHash, StringComparer.Ordinal).ThenBy(x => x.Key.Tool.ToolId).ThenBy(x => x.Key.Tool.ToolName, StringComparer.Ordinal).ThenBy(x => x.Key.Measurement, StringComparer.Ordinal).ThenBy(x => x.Key.Unit, StringComparer.Ordinal).ToArray();

                if(items.Select(x => x.Key).Distinct().Count() != items.Length)
                {
                    throw new ArgumentException("同一 Recipe 的 SPC 規格包含重複量測項目。", nameof(specifications));
                }
                files.Add(group.Key, (Encode(group.Key, items), items));
            }
            Directory.CreateDirectory(_directory);
            using var  saveLock       = AcquireSaveLock();
            var        entries        = new List<SaveEntry>(files.Count);
            var        committed      = new List<SaveEntry>(files.Count);
            var        rollbackErrors = new List<Exception>();
            var        cleanupErrors  = new List<Exception>();
            Exception? saveError      = null;

            try
            {
                foreach((Guid recipeId, (byte[] Bytes, QualityStatistics.CapabilitySpecification[] Items) file) in files.OrderBy(pair => pair.Key))
                {
                    string    path          = PathFor(recipeId);
                    byte[]?   originalBytes = ReadOriginalIfPresent(path);
                    string    temporaryPath = CreateFlushedTemporary(path, file.Bytes, "spc-tmp");
                    SaveEntry entry         = new(recipeId, path, temporaryPath, originalBytes, file.Bytes);
                    entries.Add(entry);
                    IReadOnlyList<QualityStatistics.CapabilitySpecification> loaded   = ReadFile(temporaryPath, recipeId);
                    QualityStatistics.CapabilitySpecification[]              expected = file.Items.Select(item => item with { Subgroups = null }).ToArray();

                    if(!expected.SequenceEqual(loaded))
                    {
                        throw new InvalidDataException($"SPC 規格暫存檔讀回內容不符：{temporaryPath}");
                    }
                }

                foreach(SaveEntry entry in entries.OrderBy(entry => entry.RecipeId))
                {
                    if(entry.OriginalBytes is null)
                    {
                        File.Move(entry.TemporaryPath, entry.Path, false);
                    }
                    else
                    {
                        File.Replace(entry.TemporaryPath, entry.Path, null);
                    }
                    committed.Add(entry);
                }
            }
            catch(Exception ex)
            {
                saveError = ex;

                for(int index = committed.Count - 1; index >= 0; index--)
                {
                    SaveEntry entry = committed[index];

                    try
                    {
                        RestoreOriginal(entry);
                    }
                    catch(Exception rollbackError)
                    {
                        rollbackErrors.Add(new IOException($"SPC 規格回復失敗：{entry.Path}", rollbackError));
                    }
                }
            }
            finally
            {
                foreach(SaveEntry entry in entries)
                {
                    try
                    {
                        DeleteIfExists(entry.TemporaryPath);
                    }
                    catch(Exception cleanupError)
                    {
                        cleanupErrors.Add(new IOException($"SPC 規格暫存檔清理失敗：{entry.TemporaryPath}", cleanupError));
                    }
                }
            }

            if(rollbackErrors.Count != 0)
            {
                (string[] stillNew, string[] restored, string[] unknown) = ClassifyFiles(entries);
                IEnumerable<Exception> errors = new[] { saveError! }.Concat(rollbackErrors).Concat(cleanupErrors);
                throw new IOException($"SPC 規格整組保存失敗且回復不完整。仍停留在新內容：{FormatPaths(stillNew)}；" + $"已回復（含未提交且原狀未變）：{FormatPaths(restored)}；狀態不明：{FormatPaths(unknown)}", new AggregateException(errors));
            }

            if(saveError is not null && cleanupErrors.Count != 0)
            {
                throw new IOException("SPC 規格保存失敗，且部分暫存檔無法清理。", new AggregateException(new[] { saveError }.Concat(cleanupErrors)));
            }

            if(saveError is not null)
            {
                ExceptionDispatchInfo.Capture(saveError).Throw();
            }

            if(cleanupErrors.Count != 0)
            {
                throw new IOException("SPC 規格已保存，但部分暫存檔無法清理。", new AggregateException(cleanupErrors));
            }
        }

        /// <summary>以獨占共享模式開啟 Specifications.lock，最多等待五秒取得跨程序保存權。</summary>
        private FileStream AcquireSaveLock()
        {
            string    path  = Path.Combine(_directory, "Specifications.lock");
            Stopwatch timer = Stopwatch.StartNew();

            while(true)
            {
                try
                {
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch(IOException ex) when((ex.HResult & 0xffff) is 32 or 33)
                {
                    if(timer.Elapsed >= TimeSpan.FromSeconds(5))
                    {
                        throw new IOException($"等待 SPC 規格保存鎖逾時：{path}", ex);
                    }
                    Thread.Sleep(20);
                }
            }
        }

        /// <summary>在目的檔同目錄建立唯一暫存檔並將內容實體 Flush 至磁碟。</summary>
        private static string CreateFlushedTemporary(string destination, byte[] bytes, string suffix)
        {
            string temporaryPath = destination + "." + Guid.NewGuid().ToString("N") + "." + suffix;
            bool   created       = false;

            try
            {
                using(FileStream stream = new(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    stream.Write(bytes);
                    stream.Flush(true);
                }
                return temporaryPath;
            }
            catch(Exception writeError)
            {
                if(!created)
                {
                    throw;
                }

                try
                {
                    DeleteIfExists(temporaryPath);
                }
                catch(Exception cleanupError)
                {
                    throw new IOException($"SPC 規格暫存寫入失敗且無法清理：{temporaryPath}", new AggregateException(writeError, cleanupError));
                }
                ExceptionDispatchInfo.Capture(writeError).Throw();
                throw;
            }
        }

        /// <summary>以實體 Flush 的暫存檔原子替換既有檔，或刪除原先不存在的新增檔。</summary>
        private static void RestoreOriginal(SaveEntry entry)
        {
            if(entry.OriginalBytes is null)
            {
                DeleteIfExists(entry.Path);
                return;
            }
            string temporaryPath = CreateFlushedTemporary(entry.Path, entry.OriginalBytes, "spc-rollback-tmp");

            try
            {
                if(File.Exists(entry.Path))
                {
                    File.Replace(temporaryPath, entry.Path, null);
                }
                else
                {
                    File.Move(temporaryPath, entry.Path, false);
                }
            }
            finally
            {
                DeleteIfExists(temporaryPath);
            }
        }

        /// <summary>比較目前檔案是否與交易起始時的存在狀態及位元組完全一致。</summary>
        private static bool MatchesOriginal(SaveEntry entry)
        {
            try
            {
                byte[] current = File.ReadAllBytes(entry.Path);
                return entry.OriginalBytes is not null && current.AsSpan().SequenceEqual(entry.OriginalBytes);
            }
            catch(FileNotFoundException)
            {
                return entry.OriginalBytes is null;
            }
            catch(DirectoryNotFoundException)
            {
                return entry.OriginalBytes is null;
            }
        }

        /// <summary>比較目前檔案是否與本次交易準備提交的新位元組完全一致。</summary>
        private static bool MatchesNew(SaveEntry entry)
        {
            try
            {
                return File.ReadAllBytes(entry.Path).AsSpan().SequenceEqual(entry.NewBytes);
            }
            catch(FileNotFoundException)
            {
                return false;
            }
            catch(DirectoryNotFoundException)
            {
                return false;
            }
        }

        /// <summary>讀取原檔位元組，僅將明確不存在的檔案視為新建目標。</summary>
        private static byte[]? ReadOriginalIfPresent(string path)
        {
            try
            {
                return File.ReadAllBytes(path);
            }
            catch(FileNotFoundException)
            {
                return null;
            }
            catch(DirectoryNotFoundException)
            {
                return null;
            }
        }

        /// <summary>整理回復失敗後各 Recipe 檔案的新內容、原內容及未知狀態清單。</summary>
        private static (string[] StillNew, string[] Restored, string[] Unknown) ClassifyFiles(IReadOnlyList<SaveEntry> entries)
        {
            List<string> stillNew = new();
            List<string> restored = new();
            List<string> unknown  = new();

            foreach(SaveEntry entry in entries)
            {
                try
                {
                    if(MatchesOriginal(entry))
                    {
                        restored.Add(entry.Path);
                    }
                    else if(MatchesNew(entry))
                    {
                        stillNew.Add(entry.Path);
                    }
                    else
                    {
                        unknown.Add(entry.Path);
                    }
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
                {
                    unknown.Add(entry.Path);
                }
            }
            return (stillNew.ToArray(), restored.ToArray(), unknown.ToArray());
        }

        /// <summary>格式化交易結果路徑清單，空集合以「無」表示。</summary>
        private static string FormatPaths(IEnumerable<string> paths)
        {
            string formatted = string.Join(", ", paths);
            return formatted.Length == 0 ? "無" : formatted;
        }

        /// <summary>若檔案仍存在則刪除，供提交失敗與暫存清理共用。</summary>
        private static void DeleteIfExists(string path) => File.Delete(path);

        /// <summary>拒絕無效識別、非有限規格及不完整的時間窗設定。</summary>
        internal static void ValidateSpecification(QualityStatistics.CapabilitySpecification specification, Guid? expectedRecipeId = null)
        {
            ArgumentNullException.ThrowIfNull(specification);
            QualityStatistics.MeasurementKey key    = specification.Key ?? throw new ArgumentException("量測識別不可為空白。");
            QualityStatistics.RecipeKey      recipe = key.Tool?.Recipe  ?? throw new ArgumentException("Recipe 識別不可為空白。");

            if(recipe.RecipeId == Guid.Empty || recipe.RecipeVersion < 1 || string.IsNullOrWhiteSpace(recipe.RecipeHash) || recipe.RecipeHash.Length > 256 || (expectedRecipeId.HasValue && recipe.RecipeId != expectedRecipeId.Value) || key.Tool.ToolId == Guid.Empty)
            {
                throw new ArgumentException("Recipe 或工具識別不完整。");
            }
            ValidateXmlText(recipe.RecipeHash,                   "Recipe 雜湊", 256,  requireText: true);
            ValidateXmlText(key.Tool.ToolName,                   "工具名稱",      256,  requireText: true);
            ValidateXmlText(key.Measurement,                     "量測名稱",      256,  requireText: true);
            ValidateXmlText(key.Unit,                            "量測單位",      128,  requireText: true);
            ValidateXmlText(specification.MeasurementConditions, "量測條件",      4096, requireText: false);

            if(specification.LowerLimit is null && specification.UpperLimit is null)
            {
                throw new ArgumentException("至少須輸入 LSL 或 USL。");
            }

            if(specification.LowerLimit is double lower && !double.IsFinite(lower) || specification.UpperLimit is double upper && !double.IsFinite(upper))
            {
                throw new ArgumentException("規格上下限必須是有限數值。");
            }

            if(specification.LowerLimit is double lsl && specification.UpperLimit is double usl && (lsl >= usl || !double.IsFinite(usl - lsl)))
            {
                throw new ArgumentException("雙側規格須符合 LSL < USL，且範圍須為有限數值。");
            }

            if(specification.ConditionsConfirmed && string.IsNullOrWhiteSpace(specification.MeasurementConditions))
            {
                throw new ArgumentException("確認量測條件前須填寫量測條件文字。");
            }

            if(!Enum.IsDefined(specification.SubgroupMode) || specification.SubgroupMode == SubgroupMode.Explicit)
            {
                throw new ArgumentException("子組方式無效。");
            }

            if(specification.SubgroupMode == SubgroupMode.ByTimeWindow)
            {
                if(specification.SubgroupWindowMinutes is not > 0 || specification.SubgroupAnchorUtc is not DateTimeOffset anchor || anchor.Offset != TimeSpan.Zero)
                {
                    throw new ArgumentException("時間窗須輸入大於零的分鐘數及 UTC 錨點。");
                }
            }
            else if(specification.SubgroupWindowMinutes is not null || specification.SubgroupAnchorUtc is not null)
            {
                throw new ArgumentException("只有 ByTimeWindow 子組方式可設定窗口分鐘數與 UTC 錨點。");
            }
        }

        /// <summary>限制 XML 文字長度並拒絕空白識別或 XML 不允許的字元。</summary>
        private static void ValidateXmlText(string? value, string name, int maximumLength, bool requireText)
        {
            if(value is null || value.Length > maximumLength || (requireText && string.IsNullOrWhiteSpace(value)))
            {
                throw new ArgumentException($"{name}不可空白或超過 {maximumLength} 個字元。");
            }

            try
            {
                XmlConvert.VerifyXmlChars(value);
            }
            catch(XmlException ex)
            {
                throw new ArgumentException($"{name}包含 XML 不允許的字元。", ex);
            }
        }

        /// <summary>以禁止 DTD 與外部解析器的設定載入規格 XML。</summary>
        private static XElement ReadDocument(Stream stream)
        {
            try
            {
                using XmlReader reader   = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxDocumentBytes });
                XDocument       document = XDocument.Load(reader);
                return document.Root ?? throw new InvalidDataException("SPC 規格 XML 缺少根節點。");
            }
            catch(XmlException ex)
            {
                throw new InvalidDataException("SPC 規格 XML 格式無效或包含禁止的 DTD。", ex);
            }
        }

        /// <summary>驗證根節點、schemaVersion 與 Recipe ID 後解析唯一量測規格。</summary>
        private static List<QualityStatistics.CapabilitySpecification> Parse(XElement root, Guid recipeId)
        {
            XName rootName          = XName.Get("CapabilitySpecifications");
            XName specificationName = XName.Get("Specification");

            if(root.Name != rootName || root.Attributes().Count() != 2 || (string?)root.Attribute("schemaVersion") != SchemaVersion.ToString(CultureInfo.InvariantCulture) || !Guid.TryParseExact((string?)root.Attribute("recipeId"), "N", out Guid storedRecipeId) || storedRecipeId != recipeId || root.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)) || root.Elements().Any(element => element.Name != specificationName))
            {
                throw new InvalidDataException("SPC 規格 XML 根節點、schemaVersion 或 Recipe ID 無效。");
            }
            List<QualityStatistics.CapabilitySpecification> result = root.Elements(specificationName).Select(element => ParseSpecification(element, recipeId)).ToList();

            if(result.Select(x => x.Key).Distinct().Count() != result.Count)
            {
                throw new InvalidDataException("SPC 規格 XML 包含重複量測項目。");
            }
            return result;
        }

        /// <summary>解析單一 XML 規格並套用與寫入路徑相同的數值及子組驗證。</summary>
        private static QualityStatistics.CapabilitySpecification ParseSpecification(XElement element, Guid recipeId)
        {
            XName[] allowed =
            [
                "RecipeVersion", "RecipeHash", "ToolId", "ToolName", "Measurement", "Unit", "LowerLimit", "UpperLimit",
                "MeasurementConditions", "ConditionsConfirmed", "ProcessStable", "DistributionSuitable", "SubgroupMode",
                "SubgroupWindowMinutes", "SubgroupAnchorUtc",
            ];

            if(element.Name != XName.Get("Specification") || element.HasAttributes || element.Elements().Any(child => !allowed.Contains(child.Name)) || element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)) || element.Elements().Any(child => child.HasAttributes || child.HasElements) || element.Elements().GroupBy(child => child.Name).Any(group => group.Count() != 1))
            {
                throw new InvalidDataException("SPC 規格 XML 的量測欄位無效或重複。");
            }
            int     version = int.Parse(RequiredText(element,       "RecipeVersion"), NumberStyles.None, CultureInfo.InvariantCulture);
            Guid    toolId  = Guid.ParseExact(RequiredText(element, "ToolId"), "D");
            double? lower   = OptionalNumber(element, "LowerLimit");
            double? upper   = OptionalNumber(element, "UpperLimit");

            if(!Enum.TryParse(RequiredText(element, "SubgroupMode"), ignoreCase: false, out SubgroupMode mode) || !Enum.IsDefined(mode))
            {
                throw new InvalidDataException("SPC 規格 XML 的子組方式無效。");
            }
            int?                                      windowMinutes = OptionalInteger(element, "SubgroupWindowMinutes");
            DateTimeOffset?                           anchor        = OptionalUtc(element, "SubgroupAnchorUtc");
            QualityStatistics.CapabilitySpecification specification = new(new QualityStatistics.MeasurementKey(new QualityStatistics.ToolKey(new QualityStatistics.RecipeKey(recipeId, version, RequiredText(element, "RecipeHash")), toolId, RequiredText(element, "ToolName")), RequiredText(element, "Measurement"), RequiredText(element, "Unit")), lower, upper, RequiredText(element, "MeasurementConditions"), ParseBoolean(RequiredText(element, "ConditionsConfirmed")), ParseBoolean(RequiredText(element, "ProcessStable")), ParseBoolean(RequiredText(element, "DistributionSuitable")), null, mode, windowMinutes, anchor);

            try
            {
                ValidateSpecification(specification, recipeId);
            }
            catch(ArgumentException ex)
            {
                throw new InvalidDataException("SPC 規格 XML 欄位值無效。", ex);
            }
            return specification;
        }

        /// <summary>以 XML 元素值取得必填欄位，缺欄時拒絕載入。</summary>
        private static XElement Required(XElement parent, string name) => parent.Element(name) ?? throw new InvalidDataException($"SPC 規格 XML 缺少 {name} 欄位。");

        /// <summary>取得必填 XML 欄位的文字值。</summary>
        private static string RequiredText(XElement parent, string name) => Required(parent, name).Value;

        /// <summary>依 InvariantCulture 解析可省略的有限浮點規格值。</summary>
        private static double? OptionalNumber(XElement parent, string name)
        {
            if(parent.Element(name) is not { } element)
            {
                return null;
            }

            if(!double.TryParse(element.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            {
                throw new InvalidDataException($"SPC 規格 XML 的 {name} 不是有限數值。");
            }
            return value;
        }

        /// <summary>依 InvariantCulture 解析可省略的整數窗口欄位。</summary>
        private static int? OptionalInteger(XElement parent, string name)
        {
            if(parent.Element(name) is not { } element)
            {
                return null;
            }

            if(!int.TryParse(element.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            {
                throw new InvalidDataException($"SPC 規格 XML 的 {name} 不是有效整數。");
            }
            return value;
        }

        /// <summary>解析可省略且必須使用零時差的 UTC 錨點。</summary>
        private static DateTimeOffset? OptionalUtc(XElement parent, string name)
        {
            if(parent.Element(name) is not { } element)
            {
                return null;
            }

            try
            {
                DateTimeOffset value = XmlConvert.ToDateTimeOffset(element.Value);

                if(value.Offset != TimeSpan.Zero)
                {
                    throw new InvalidDataException("SPC 規格 UTC 錨點不可包含非零時差。");
                }
                return value;
            }
            catch(FormatException ex)
            {
                throw new InvalidDataException("SPC 規格 UTC 錨點格式無效。", ex);
            }
        }

        /// <summary>只接受 XML 規格中明確寫出的 true 或 false。</summary>
        private static bool ParseBoolean(string value)
        {
            if(value == "true")
            {
                return true;
            }

            if(value == "false")
            {
                return false;
            }
            throw new InvalidDataException("SPC 規格 XML 的確認欄位必須是 true 或 false。");
        }

        /// <summary>以固定欄位及 invariant 數字格式編碼單一 Recipe 的規格 XML。</summary>
        private static byte[] Encode(Guid recipeId, IReadOnlyList<QualityStatistics.CapabilitySpecification> specifications)
        {
            XElement root  = new("CapabilitySpecifications", new XAttribute("schemaVersion", SchemaVersion), new XAttribute("recipeId", recipeId.ToString("N")), specifications.Select(WriteSpecification));
            byte[]   bytes = RecipeXml.Serialize(root);

            if(bytes.Length == 0 || bytes.LongLength > MaxDocumentBytes)
            {
                throw new InvalidDataException("SPC 規格 XML 超過大小限制。");
            }
            return bytes;
        }

        /// <summary>將一項規格欄位以固定順序寫入 XML，略過非持久化的 RequestId 子組對照。</summary>
        private static XElement WriteSpecification(QualityStatistics.CapabilitySpecification specification)
        {
            QualityStatistics.MeasurementKey key     = specification.Key;
            XElement                         element = new("Specification", new XElement("RecipeVersion", key.Tool.Recipe.RecipeVersion), new XElement("RecipeHash", key.Tool.Recipe.RecipeHash), new XElement("ToolId", key.Tool.ToolId.ToString("D")), new XElement("ToolName", key.Tool.ToolName), new XElement("Measurement", key.Measurement), new XElement("Unit", key.Unit), specification.LowerLimit is double lower ? new XElement("LowerLimit", lower.ToString("R", CultureInfo.InvariantCulture)) : null, specification.UpperLimit is double upper ? new XElement("UpperLimit", upper.ToString("R", CultureInfo.InvariantCulture)) : null, new XElement("MeasurementConditions", specification.MeasurementConditions), new XElement("ConditionsConfirmed", specification.ConditionsConfirmed ? "true" : "false"), new XElement("ProcessStable", specification.ProcessStable ? "true" : "false"), new XElement("DistributionSuitable", specification.DistributionSuitable ? "true" : "false"), new XElement("SubgroupMode", specification.SubgroupMode));

            if(specification.SubgroupMode == SubgroupMode.ByTimeWindow)
            {
                element.Add(new XElement("SubgroupWindowMinutes", specification.SubgroupWindowMinutes!.Value.ToString(CultureInfo.InvariantCulture)));
                element.Add(new XElement("SubgroupAnchorUtc",     XmlConvert.ToString(specification.SubgroupAnchorUtc!.Value.UtcDateTime, XmlDateTimeSerializationMode.Utc)));
            }
            return element;
        }

        /// <summary>以 Recipe GUID 的 N 格式組成唯一 XML 路徑。</summary>
        private string PathFor(Guid recipeId) => Path.Combine(_directory, recipeId.ToString("N") + ".xml");

        /// <summary>描述一次多 Recipe 保存所需的原始內容、新內容及同目錄暫存路徑。</summary>
        private sealed record SaveEntry(Guid RecipeId, string Path, string TemporaryPath, byte[]? OriginalBytes, byte[] NewBytes);
    }
}
