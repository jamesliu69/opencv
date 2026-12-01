using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using static VisionPro.QualityStatistics;

namespace VisionPro
{
    /// <summary>SPC 規格及明確工件子組指派，與不可變 Recipe 分離，以完整特徵識別保存。</summary>
    internal sealed class SpcSettingsStore
    {
        private readonly string _directory;

        internal SpcSettingsStore(string directory)
        {
            _directory = Path.GetFullPath(directory);
            Directory.CreateDirectory(_directory);
        }

        internal Snapshot? Load(MeasurementKey key)
        {
            ValidateKey(key);
            string path = PathFor(key);

            try
            {
                return Read(path, key);
            }
            catch(FileNotFoundException)
            {
                return null;
            }
        }

        internal IEnumerable<CapabilitySpecification> LoadFor(IEnumerable<MeasurementKey> keys)
        {
            foreach(var key in keys.Distinct())
                if(Load(key) is { } snapshot)
                {
                    yield return snapshot.Specification;
                }
        }

        internal Report Apply(Report report, CancellationToken token = default(CancellationToken)) => ApplySpecifications(report, LoadFor(report.Measurements.Select(x => x.Key)), token);

        internal Snapshot Save(CapabilitySpecification specification, string? expectedRevision)
        {
            Validate(specification);

            // 以檔案鎖序列化寫入；修訂版比對避免另一個視窗的編輯被覆蓋。
            using FileStream guard    = Acquire();
            Snapshot?        previous = Load(specification.Key);

            if(!string.Equals(previous?.Revision, expectedRevision, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("SPC 設定已由其他使用者修改，請重新開啟設定視窗。");
            }
            XElement payload  = Encode(specification);
            string   revision = Hash(payload);
            byte[]   bytes    = RecipeXml.Serialize(new XElement("SpcSettings", new XAttribute("sha256", revision), payload));
            RecipeRepository.WriteAtomic(PathFor(specification.Key), bytes, previous is not null);
            return Read(PathFor(specification.Key), specification.Key);
        }

        private FileStream Acquire()
        {
            Stopwatch timer = Stopwatch.StartNew();

            while(true)
            {
                try
                {
                    return new FileStream(Path.Combine(_directory, "spc.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch(IOException ex) when((ex.HResult & 0xffff) is 32 or 33 && timer.Elapsed < TimeSpan.FromSeconds(3))
                {
                    Thread.Sleep(30);
                }
            }
        }

        internal static void Validate(CapabilitySpecification specification)
        {
            ArgumentNullException.ThrowIfNull(specification);
            ValidateKey(specification.Key);

            if(specification.SubgroupMode != SubgroupMode.Explicit || specification.SubgroupWindowMinutes is not null || specification.SubgroupAnchorUtc is not null)
            {
                throw new ArgumentException("此設定存放區只接受明確 RequestId 子組指派。");
            }

            if(specification.LowerLimit is not double lower || specification.UpperLimit is not double upper || !double.IsFinite(lower) || !double.IsFinite(upper) || lower >= upper || !double.IsFinite(upper - lower))
            {
                throw new ArgumentException("請輸入有限、明確的雙側規格界限，且 LSL 小於 USL。");
            }

            if(string.IsNullOrWhiteSpace(specification.MeasurementConditions) || specification.MeasurementConditions.Length > 2048)
            {
                throw new ArgumentException("請填寫量測條件及合理子組形成方式（最多 2048 字）。");
            }
            XmlConvert.VerifyXmlChars(specification.MeasurementConditions);

            if(specification.Subgroups is null)
            {
                throw new ArgumentException("子組指派集合不可為 null。");
            }

            foreach((Guid id, string group) in specification.Subgroups)
            {
                if(id == Guid.Empty || string.IsNullOrWhiteSpace(group) || group.Length > 100 || group != group.Trim())
                {
                    throw new ArgumentException("子組 ID 必須為 1 至 100 字且不得有前後空白。");
                }
                XmlConvert.VerifyXmlChars(group);

                if(group.Any(char.IsControl))
                {
                    throw new ArgumentException("子組 ID 不得含控制字元。");
                }
            }

            if(specification.Subgroups.Values.GroupBy(x => x, StringComparer.Ordinal).Any(g => g.Count() > 10))
            {
                throw new ArgumentException("X-bar/R 合理子組不可超過 10 件。請使用不同子組 ID。");
            }
        }

        private static void ValidateKey(MeasurementKey key)
        {
            ArgumentNullException.ThrowIfNull(key);

            if(key.Tool.Recipe.RecipeId == Guid.Empty || key.Tool.Recipe.RecipeVersion < 1 || string.IsNullOrWhiteSpace(key.Tool.Recipe.RecipeHash) || key.Tool.ToolId == Guid.Empty || string.IsNullOrWhiteSpace(key.Tool.ToolName) || string.IsNullOrWhiteSpace(key.Measurement) || string.IsNullOrWhiteSpace(key.Unit))
            {
                throw new ArgumentException("Recipe、工具及量測識別不可為空。");
            }
        }

        private string PathFor(MeasurementKey key) => Path.Combine(_directory, Hash(Key(key)) + ".xml");

        private static string Hash(XElement element) => Convert.ToHexString(SHA256.HashData(RecipeXml.Serialize(element)));

        private static XElement Key(MeasurementKey key) => new("Key", new XAttribute("recipeId", key.Tool.Recipe.RecipeId.ToString("N")), new XAttribute("version", key.Tool.Recipe.RecipeVersion), new XAttribute("recipeHash", key.Tool.Recipe.RecipeHash), new XAttribute("toolId", key.Tool.ToolId.ToString("N")), new XElement("ToolName", key.Tool.ToolName), new XElement("Measurement", key.Measurement), new XElement("Unit", key.Unit));

        private static XElement Encode(CapabilitySpecification specification) => new("Payload", new XAttribute("version", 1), Key(specification.Key), new XElement("LowerLimit", XmlConvert.ToString(specification.LowerLimit!.Value)), new XElement("UpperLimit", XmlConvert.ToString(specification.UpperLimit!.Value)),

                                                                                     // Base64 確保 CR/LF 等文字經 XML parser 後仍無損。
                                                                                     new XElement("Conditions", Convert.ToBase64String(Encoding.UTF8.GetBytes(specification.MeasurementConditions))), new XElement("ConditionsConfirmed", specification.ConditionsConfirmed), new XElement("ProcessStable", specification.ProcessStable), new XElement("DistributionSuitable", specification.DistributionSuitable), new XElement("Subgroups", specification.Subgroups!.OrderBy(x => x.Key).Select(x => new XElement("Part", new XAttribute("requestId", x.Key.ToString("N")), x.Value))));

        private static Snapshot Read(string path, MeasurementKey key)
        {
            using FileStream stream   = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using XmlReader  reader   = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 128L * 1024 * 1024 });
            XElement         root     = XElement.Load(reader, LoadOptions.PreserveWhitespace);
            XElement         payload  = root.Element("Payload") ?? throw new InvalidDataException("SPC 設定缺少 Payload。");
            string           revision = Hash(payload);

            if(root.Name != "SpcSettings" || (string?)root.Attribute("sha256") != revision || !XNode.DeepEquals(payload.Element("Key"), Key(key)))
            {
                throw new InvalidDataException("SPC 設定的完整性或量測識別不符。");
            }
            XElement Required(string name) => payload.Element(name) ?? throw new InvalidDataException("SPC 缺少 " + name);
            Dictionary<Guid, string> groups        = Required("Subgroups").Elements("Part").ToDictionary(x => Guid.ParseExact((string)x.Attribute("requestId")!, "N"), x => x.Value);
            CapabilitySpecification  specification = new(key, XmlConvert.ToDouble(Required("LowerLimit").Value), XmlConvert.ToDouble(Required("UpperLimit").Value), new UTF8Encoding(false, true).GetString(Convert.FromBase64String(Required("Conditions").Value)), (bool)Required("ConditionsConfirmed"), (bool)Required("ProcessStable"), (bool)Required("DistributionSuitable"), new ReadOnlyDictionary<Guid, string>(groups), SubgroupMode.Explicit);
            Validate(specification);

            if(!XNode.DeepEquals(payload, Encode(specification)) || !XNode.DeepEquals(root, new XElement("SpcSettings", new XAttribute("sha256", revision), payload)))
            {
                throw new InvalidDataException("SPC XML 格式無效。");
            }
            return new Snapshot(specification, revision);
        }

        internal sealed record Snapshot(CapabilitySpecification Specification, string Revision);
    }
}
