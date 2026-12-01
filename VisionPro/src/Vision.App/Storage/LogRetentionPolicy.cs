using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    internal sealed record LogRetentionPolicy(int Application, int Inspection, int Camera, int Communication, int Alarm, int Audit)
    {
        internal const  int                MaximumDays = 36500;
        internal static LogRetentionPolicy Default   { get; } = new(0, 0, 0, 0, 0, 0);
        internal static LogRetentionPolicy Suggested { get; } = new(90, 180, 90, 90, 365, 365);

        internal int Days(string category) => category switch
                                              {
                                                  "Application"   => Application,
                                                  "Inspection"    => Inspection,
                                                  "Camera"        => Camera,
                                                  "Communication" => Communication,
                                                  "Alarm"         => Alarm,
                                                  "Audit"         => Audit,
                                                  var _           => throw new ArgumentException("未知 Log 分類。"),
                                              };

        internal void Validate()
        {
            if(LogQuery.Categories.Any(c => Days(c) is < 0 or > MaximumDays))
            {
                throw new ArgumentException("保留天數必須介於 0（永久）與 36500 之間。");
            }
        }

        internal XElement ToXml()
        {
            Validate();
            return new XElement("LogRetention", new XAttribute("version", 1), LogQuery.Categories.Select(c => new XElement(c, Days(c))));
        }
    }

    internal sealed class LogRetentionPolicyStore
    {
        internal LogRetentionPolicyStore(string dataRoot) => DataRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));

        internal string DataRoot   { get; }
        private  string Config     { get => Path.Combine(DataRoot, "Config"); }
        private  string PolicyPath { get => Path.Combine(Config,   "LogRetention.xml"); }

        internal LogRetentionPolicy Load()
        {
            try
            {
                using IDisposable directory = LogRetentionFiles.PinDirectory(Config);
                return Read(PolicyPath);
            }
            catch(FileNotFoundException)
            {
                return LogRetentionPolicy.Default;
            }
            catch(DirectoryNotFoundException)
            {
                return LogRetentionPolicy.Default;
            }
        }

        private static LogRetentionPolicy Read(string path)
        {
            if((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
            {
                throw new InvalidDataException("Log 保留設定必須是普通檔案。");
            }
            using FileStream input  = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using XmlReader  reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16384 });
            XElement         xml    = XElement.Load(reader);
            string?          hash   = (string?)xml.Attribute("sha256");
            xml.Attribute("sha256")?.Remove();

            if(hash != ResultFileCodec.Hash(RecipeXml.Serialize(xml)))
            {
                throw new InvalidDataException("Log 保留設定 SHA-256 不符。");
            }
            int Days(string c) => int.TryParse(xml.Element(c)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int days) ? days : throw new InvalidDataException("Log 保留天數格式錯誤。");
            LogRetentionPolicy policy = new(Days("Application"), Days("Inspection"), Days("Camera"), Days("Communication"), Days("Alarm"), Days("Audit"));

            if(!XNode.DeepEquals(xml, policy.ToXml()))
            {
                throw new InvalidDataException("Log 保留設定欄位不符。");
            }
            return policy;
        }

        internal void Save(LogRetentionPolicy policy, LogRetentionPolicy expected, Func<bool> authorized, Func<bool> maintenanceReady, Action<string, string, string> audit)
        {
            policy.Validate();
            Require(authorized, maintenanceReady);

            // DataRoot is a host-owned, already initialized directory.
            using IDisposable root = LogRetentionFiles.PinDirectory(DataRoot);
            Directory.CreateDirectory(Config);
            using IDisposable directory = LogRetentionFiles.PinDirectory(Config);
            using FileStream  guard     = Acquire();

            if(Load() != expected)
            {
                throw new InvalidOperationException("Log 保留政策已變更，請重新開啟。");
            }
            audit("LogRetentionPolicy", "LogRetention.xml", "Requested");
            Require(authorized, maintenanceReady);
            string temporary = PolicyPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                XElement xml = policy.ToXml();
                xml.SetAttributeValue("sha256", ResultFileCodec.Hash(RecipeXml.Serialize(xml)));
                ResultFileCodec.WriteFile(temporary, RecipeXml.Serialize(xml));

                if(Read(temporary) != policy)
                {
                    throw new InvalidDataException("Log 保留設定回讀失敗。");
                }
                Require(authorized, maintenanceReady);
                AtomicFileMutation.RetryFileMutation(() => File.Move(temporary, PolicyPath, overwrite: true));
            }
            finally
            {
                if(File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            audit("LogRetentionPolicy", "LogRetention.xml", "Success");
        }

        internal FileStream Acquire()
        {
            string path = Path.Combine(Config, "LogRetention.lock");

            try
            {
                if((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
                {
                    throw new InvalidDataException("Log 保留鎖不可為重新解析點。");
                }
            }
            catch(FileNotFoundException)
            {
            }
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        internal static void Require(Func<bool> authorized, Func<bool> maintenanceReady)
        {
            if(!authorized())
            {
                throw new UnauthorizedAccessException("Log 保留維護權限已失效。");
            }

            if(!maintenanceReady())
            {
                throw new InvalidOperationException("必須停止生產及其他寫入才能清理 Log。");
            }
        }
    }
}
