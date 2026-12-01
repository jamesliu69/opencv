using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>Days kept as hot files before explicitly approved, lossless cold archival. Zero means permanent hot retention.</summary>
    internal sealed record ArtifactRetentionPolicy(int OkSourceDays, int NgSourceDays, int InspectionCsvDays, int MeasurementCsvDays)
    {
        internal static ArtifactRetentionPolicy Default   { get; } = new(0, 0, 0, 0);
        internal static ArtifactRetentionPolicy Suggested { get; } = new(7, 180, 365, 365);

        internal int Days(string name, InspectionStatus? status) => name switch
                                                                    {
                                                                        "Inspection.csv"                                                                 => InspectionCsvDays,
                                                                        "Measurements.csv"                                                               => MeasurementCsvDays,
                                                                        var _ when status == InspectionStatus.OK && ResultFileCodec.SafeSourceName(name) => OkSourceDays,
                                                                        var _ when status == InspectionStatus.NG && ResultFileCodec.SafeSourceName(name) => NgSourceDays,
                                                                        var _                                                                            => 0,
                                                                    };

        internal void Validate()
        {
            if(new[] { OkSourceDays, NgSourceDays, InspectionCsvDays, MeasurementCsvDays }.Any(days => !RetentionPolicy.IsValidDays(days)))
            {
                throw new ArgumentException("保留天數必須介於 0（永久）與 36500 之間。");
            }
        }

        internal XElement ToXml()
        {
            Validate();
            return new XElement("ArtifactRetention", new XAttribute("version", 1), new XElement("OkSourceDays", OkSourceDays), new XElement("NgSourceDays", NgSourceDays), new XElement("InspectionCsvDays", InspectionCsvDays), new XElement("MeasurementCsvDays", MeasurementCsvDays));
        }
    }

    internal sealed class ArtifactRetentionPolicyStore
    {
        private readonly TimeProvider _clock;

        internal ArtifactRetentionPolicyStore(string dataRoot, TimeProvider? clock = null)
        {
            DataRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
            _clock   = clock ?? TimeProvider.System;
        }

        internal string         DataRoot   { get; }
        internal DateTimeOffset UtcNow     { get => _clock.GetUtcNow(); }
        private  string         Config     { get => Path.Combine(DataRoot, "Config"); }
        private  string         PolicyPath { get => Path.Combine(Config,   "ArtifactRetention.xml"); }

        internal ArtifactRetentionPolicy Load()
        {
            try
            {
                using IDisposable pin = LogRetentionFiles.PinDirectory(Config);
                return Read(PolicyPath);
            }
            catch(FileNotFoundException)
            {
                return ArtifactRetentionPolicy.Default;
            }
            catch(DirectoryNotFoundException)
            {
                return ArtifactRetentionPolicy.Default;
            }
        }

        private static ArtifactRetentionPolicy Read(string path)
        {
            if((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
            {
                throw new InvalidDataException("個別資料保留設定必須是普通檔案。");
            }
            using FileStream input  = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using XmlReader  reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16384 });
            XElement         xml    = XElement.Load(reader);
            string?          hash   = (string?)xml.Attribute("sha256");
            xml.Attribute("sha256")?.Remove();

            if(hash != ResultFileCodec.Hash(RecipeXml.Serialize(xml)))
            {
                throw new InvalidDataException("個別資料保留設定 SHA-256 不符。");
            }
            int Days(string name) => int.TryParse(xml.Element(name)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int days) ? days : throw new InvalidDataException("個別資料保留天數格式無效。");
            ArtifactRetentionPolicy policy = new(Days("OkSourceDays"), Days("NgSourceDays"), Days("InspectionCsvDays"), Days("MeasurementCsvDays"));

            if(!XNode.DeepEquals(xml, policy.ToXml()))
            {
                throw new InvalidDataException("個別資料保留設定欄位不符。");
            }
            return policy;
        }

        internal void Save(ArtifactRetentionPolicy policy, ArtifactRetentionPolicy expected, Func<bool> authorized, Func<bool> maintenanceReady, Action<string, string, string> audit)
        {
            policy.Validate();
            LogRetentionPolicyStore.Require(authorized, maintenanceReady);
            using IDisposable root = LogRetentionFiles.PinDirectory(DataRoot);
            Directory.CreateDirectory(Config);
            using IDisposable pin   = LogRetentionFiles.PinDirectory(Config);
            using FileStream  guard = Acquire();

            if(Load() != expected)
            {
                throw new InvalidOperationException("保留設定已變更，請重新開啟。");
            }
            audit("ArtifactRetentionPolicy", "ArtifactRetention.xml", "Requested");
            LogRetentionPolicyStore.Require(authorized, maintenanceReady);
            string temporary = PolicyPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                XElement xml = policy.ToXml();
                xml.SetAttributeValue("sha256", ResultFileCodec.Hash(RecipeXml.Serialize(xml)));
                ResultFileCodec.WriteFile(temporary, RecipeXml.Serialize(xml));

                if(Read(temporary) != policy)
                {
                    throw new InvalidDataException("個別資料保留設定回讀失敗。");
                }
                LogRetentionPolicyStore.Require(authorized, maintenanceReady);
                AtomicFileMutation.RetryFileMutation(() => File.Move(temporary, PolicyPath, overwrite: true));
            }
            finally
            {
                if(File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            audit("ArtifactRetentionPolicy", "ArtifactRetention.xml", "Success");
        }

        internal FileStream Acquire()
        {
            string path = Path.Combine(Config, "ArtifactRetention.lock");

            try
            {
                if((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
                {
                    throw new InvalidDataException("個別資料保留鎖不可為重新解析點。");
                }
            }
            catch(FileNotFoundException)
            {
            }
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
    }
}
