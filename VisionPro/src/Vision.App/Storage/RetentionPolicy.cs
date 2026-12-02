using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using static VisionPro.AtomicFileMutation;

namespace VisionPro
{
    /// <summary>檢測結果保留政策：依狀態分別設定保留天數（UTC 日界），0 表示停用清除。</summary>
    internal sealed record RetentionPolicy
    {
        internal const int MaximumDays = 36500;

        // 整筆結果包含影像及 CSV，不能套用個別影像的短保留期限。
        internal static readonly RetentionPolicy Default = new(0, 0);

        internal RetentionPolicy(int okDays, int ngDays, IEnumerable<Guid>? protectedRequests = null)
        {
            if(okDays is < 0 or > MaximumDays || ngDays is < 0 or > MaximumDays)
            {
                throw new ArgumentOutOfRangeException(nameof(okDays), "保留天數必須介於 0（永久）與 36500 之間。");
            }
            OkDays = okDays;
            NgDays = ngDays;
            var ids = (protectedRequests ?? []).Distinct().Order().ToArray();

            if(ids.Contains(Guid.Empty))
            {
                throw new ArgumentException("保護的 RequestId 不可為空。");
            }
            ProtectedIds = string.Join(",", ids.Select(id => id.ToString("N")));
        }

        internal int    OkDays       { get; }
        internal int    NgDays       { get; }
        private  string ProtectedIds { get; }

        internal IReadOnlySet<Guid> ProtectedRequests { get => ProtectedIds.Length == 0 ? new HashSet<Guid>() : ProtectedIds.Split(',').Select(x => Guid.ParseExact(x, "N")).ToHashSet(); }

        internal static bool IsValidDays(int days) => days is >= 0 and <= MaximumDays;

        /// <summary> UTC 截止日（含）：早於此日的整日資料可清除；今天永不列入。</summary>
        internal (DateTimeOffset? OkBefore, DateTimeOffset? NgBefore) Cutoffs(DateTimeOffset utcNow)
        {
            DateTime today = utcNow.UtcDateTime.Date;
            DateTimeOffset? Before(int days) => days == 0 ? null : new DateTimeOffset(new DateTime(Math.Max(0, today.Ticks - days * TimeSpan.TicksPerDay), DateTimeKind.Utc));
            return (Before(OkDays), Before(NgDays));
        }

        internal XElement ToXml() => new("RetentionPolicy", new XAttribute("version", 1), new XElement("OkDays", OkDays.ToString(CultureInfo.InvariantCulture)), new XElement("NgDays", NgDays.ToString(CultureInfo.InvariantCulture)), new XElement("ProtectedRequests", ProtectedRequests.Order().Select(id => new XElement("Request", id.ToString("N")))));
    }

    /// <summary>保留政策以 XML 檔保存於資料根 Config 目錄；完整回讀驗證後原子替換。</summary>
    internal sealed class RetentionPolicyStore
    {
        private readonly string _path;

        internal RetentionPolicyStore(string configDirectory)
        {
            _path = Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(configDirectory)), "Retention.xml");
        }

        internal RetentionPolicy Load()
        {
            try
            {
                return LoadFrom(_path);
            }
            catch(FileNotFoundException)
            {
                return RetentionPolicy.Default;
            }
            catch(DirectoryNotFoundException)
            {
                return RetentionPolicy.Default;
            }
        }

        private static int Days(XElement root, string name) => int.TryParse(root.Element(name)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int days) && days <= RetentionPolicy.MaximumDays ? days : throw new InvalidDataException("保留政策天數無效。");

        internal void Save(RetentionPolicy policy, RetentionPolicy? expected = null)
        {
            ArgumentNullException.ThrowIfNull(policy);
            using FileStream guard    = Acquire();
            RetentionPolicy  previous = Load();
            CheckOptionalPlainFile(_path + ".bak");

            if(expected is not null && expected != previous)
            {
                throw new InvalidOperationException("其他使用者已變更保留政策，請重新開啟設定。");
            }
            string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                XElement payload = policy.ToXml();
                payload.SetAttributeValue("sha256", ResultFileCodec.Hash(RecipeXml.Serialize(payload)));
                ResultFileCodec.WriteFile(temporary, RecipeXml.Serialize(payload));

                // 與檢測紀錄相同的提交邊界：完整回讀驗證後才以同磁碟 rename 取代。
                if(LoadFrom(temporary) != policy)
                {
                    throw new InvalidDataException("保留政策回讀驗證失敗。");
                }

                if(File.Exists(_path))
                {
                    RetryFileMutation(() => File.Replace(temporary, _path, _path + ".bak"));
                }
                else
                {
                    RetryFileMutation(() => File.Move(temporary, _path));
                }
            }
            finally
            {
                if(File.Exists(temporary))
                {
                    RetryFileMutation(() => File.Delete(temporary));
                }
            }
        }

        /// <summary>確認政策版本後以授權、正式稽核及目前 UTC 執行結果清除。</summary>
        internal ResultRepository.PurgeReport ApplyConfirmed(ResultRepository repository, ResultRepository.RetentionPreview preview, Func<bool> authorized, bool confirmed, Action<string, string, string> audit, DateTimeOffset? applyAsOf = null)
        {
            ArgumentNullException.ThrowIfNull(audit);

            if(!confirmed || !authorized())
            {
                throw new UnauthorizedAccessException("清除需授權及明確確認。");
            }
            using FileStream guard = Acquire();

            if(Load() != preview.Policy)
            {
                throw new InvalidOperationException("保留政策已變更，請重新預覽。");
            }

            // ResultRepository acquires MES production lease before Storage.lock;
            // policy lock is outermost and is never acquired by MES admission.
            return repository.ApplyRetention(preview, authorized, confirmed, audit, applyAsOf);
        }

        internal FileStream Acquire()
        {
            CheckParent(create: true);
            string path = Path.Combine(Path.GetDirectoryName(_path)!, "Retention.lock");
            CheckOptionalPlainFile(path);
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        private static void CheckOptionalPlainFile(string path)
        {
            try
            {
                if((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) != 0)
                {
                    throw new InvalidDataException("保留政策檔案不得為重新解析點、裝置或目錄。");
                }
            }
            catch(FileNotFoundException)
            {
            }
        }

        private RetentionPolicy LoadFrom(string path)
        {
            CheckParent();

            if((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
            {
                throw new InvalidDataException("保留政策不得為重新解析點或裝置。");
            }
            using FileStream stream = File.OpenRead(path);
            using XmlReader  reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32 * 1024 * 1024 });
            XElement         root   = XElement.Load(reader);

            if(root.Name != "RetentionPolicy" || (string?)root.Attribute("version") != "1")
            {
                throw new InvalidDataException("保留政策格式無效。");
            }
            string? hash = (string?)root.Attribute("sha256");
            root.Attribute("sha256")?.Remove();

            if(hash != ResultFileCodec.Hash(RecipeXml.Serialize(root)))
            {
                throw new InvalidDataException("保留政策 SHA-256 不符。");
            }
            IEnumerable<Guid> ids    = root.Element("ProtectedRequests")?.Elements("Request").Select(x => Guid.ParseExact(x.Value, "N")) ?? [];
            RetentionPolicy   policy = new(Days(root, "OkDays"), Days(root, "NgDays"), ids);

            // XML 結構必須完整，不接受多餘或重複欄位。
            if(!XNode.DeepEquals(root, policy.ToXml()))
            {
                throw new InvalidDataException("保留政策 XML 欄位不符。");
            }
            return policy;
        }

        private void CheckParent(bool create = false)
        {
            Stack<string> chain = new();

            for(DirectoryInfo? directory = new(Path.GetDirectoryName(_path)!); directory is not null; directory = directory.Parent)
            {
                chain.Push(directory.FullName);
            }

            foreach(string path in chain)
            {
                if(create && !Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }

                if((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                {
                    throw new InvalidDataException("保留政策目錄不得為重新解析點。");
                }
            }
        }
    }
}
