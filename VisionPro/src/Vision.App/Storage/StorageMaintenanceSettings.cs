using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    internal sealed record StorageMaintenanceSettings
    {
        internal const long MiB      = 1024L * 1024;
        internal const int  MaxMiB   = 1024  * 1024;
        internal const int  MaxHours = 8760;

        /// <summary>驗證儲存容量與自動備份參數，並保存不含 8.3 短名元件的完整目的地。</summary>
        internal StorageMaintenanceSettings(int warningMiB, int minimumMiB, bool autoBackupEnabled, string destinationDirectory, int intervalHours, int retryMinutes)
        {
            if(minimumMiB is < 64 or > MaxMiB || warningMiB < minimumMiB || warningMiB > MaxMiB)
            {
                throw new ArgumentException("容量須為 64 MiB 至 1 TiB，預警不得低於最低保留量。");
            }

            if(intervalHours is < 1 or > MaxHours || retryMinutes is < 1 or > 60 || retryMinutes > intervalHours * 60)
            {
                throw new ArgumentException("備份間隔為 1 至 8760 小時，重試間隔為 1 至 60 分鐘。");
            }

            if(destinationDirectory.Length != 0 && !Path.IsPathFullyQualified(destinationDirectory))
            {
                throw new ArgumentException("備份目的地必須是完整路徑。");
            }
            if(destinationDirectory.Length != 0)
            {
                destinationDirectory = FullPathWithoutShortNames(destinationDirectory);
            }

            if(autoBackupEnabled && string.IsNullOrWhiteSpace(destinationDirectory))
            {
                throw new ArgumentException("啟用自動備份前必須指定目的地。");
            }
            WarningMiB           = warningMiB;
            MinimumMiB           = minimumMiB;
            AutoBackupEnabled    = autoBackupEnabled;
            DestinationDirectory = destinationDirectory.Length == 0 ? "" : Path.TrimEndingDirectorySeparator(destinationDirectory);
            IntervalHours        = intervalHours;
            RetryMinutes         = retryMinutes;
        }

        internal static StorageMaintenanceSettings Default { get; } = new(5120, 1024, false, "", 24, 15);

        internal int    WarningMiB           { get; }
        internal int    MinimumMiB           { get; }
        internal bool   AutoBackupEnabled    { get; }
        internal string DestinationDirectory { get; }
        internal int    IntervalHours        { get; }
        internal int    RetryMinutes         { get; }
        internal string Fingerprint          { get => ResultFileCodec.Hash(RecipeXml.Serialize(ToXml())); }

        /// <summary>解析完整路徑並拒絕含波浪號的 8.3 短檔名元件。</summary>
        internal static string FullPathWithoutShortNames(string path)
        {
            string full = Path.GetFullPath(path);

            // ponytail: 拒絕任何含 "~" 的元件以保守阻擋 8.3 別名，代價是也可能拒絕合法名稱；放寬時應改用 handle-based canonical path 比對。
            if(full.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).Any(part => part.Contains('~')))
            {
                throw new ArgumentException("此儲存設定不接受含波浪號的短檔名路徑元件。", nameof(path));
            }
            return full;
        }

        internal XElement ToXml() => new("StorageMaintenance", new XAttribute("version", 1), new XElement("WarningMiB", WarningMiB), new XElement("MinimumMiB", MinimumMiB), new XElement("AutoBackupEnabled", AutoBackupEnabled), new XElement("DestinationDirectory", DestinationDirectory), new XElement("IntervalHours", IntervalHours), new XElement("RetryMinutes", RetryMinutes));
    }

    internal enum StorageCapacityLevel
    {
        Normal,
        Warning,
        Critical,
        Unknown,
    }

    internal sealed record StorageCapacity(long? FreeBytes, long WarningBytes, long MinimumBytes)
    {
        internal StorageCapacityLevel Level { get => FreeBytes is not long free || free < 0 ? StorageCapacityLevel.Unknown : free < MinimumBytes ? StorageCapacityLevel.Critical : free < WarningBytes ? StorageCapacityLevel.Warning : StorageCapacityLevel.Normal; }

        internal static StorageCapacity Evaluate(StorageMaintenanceSettings settings, long? freeBytes) => new(freeBytes, settings.WarningMiB * StorageMaintenanceSettings.MiB, settings.MinimumMiB * StorageMaintenanceSettings.MiB);

        internal void RequireAvailable(long additionalBytes = 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(additionalBytes);

            if(Level == StorageCapacityLevel.Unknown)
            {
                throw new IOException("無法取得檢測儲存容量，禁止接受新工件或提交。");
            }

            if(FreeBytes!.Value < MinimumBytes || additionalBytes > FreeBytes.Value - MinimumBytes)
            {
                throw new IOException("檢測儲存空間不足，請釋放空間後受控復原。");
            }
        }

        internal static long? ReadFreeBytes(string path)
        {
            try
            {
                return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }
    }

    internal sealed record AutoBackupStatus(string SettingsHash, DateTimeOffset AttemptUtc, bool Succeeded, string ArchivePath, string Detail, DateTimeOffset? LastSuccessUtc, string LastSuccessArchive)
    {
        internal XElement ToXml() => new("AutoBackupStatus", new XAttribute("version", 1), new XElement("SettingsHash", SettingsHash), new XElement("AttemptUtc", AttemptUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)), new XElement("Succeeded", Succeeded), new XElement("ArchivePath", ArchivePath), new XElement("Detail", Detail), new XElement("LastSuccessUtc", LastSuccessUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? ""), new XElement("LastSuccessArchive", LastSuccessArchive));
    }

    internal sealed class StorageMaintenanceStore
    {
        private readonly object _gate = new();

        /// <summary>將資料根解析為不含 8.3 短名元件的完整路徑。</summary>
        internal StorageMaintenanceStore(string dataRoot) => DataRoot = Path.TrimEndingDirectorySeparator(StorageMaintenanceSettings.FullPathWithoutShortNames(dataRoot));

        internal string DataRoot     { get; }
        private  string Config       { get => Path.Combine(DataRoot, "Config"); }
        private  string SettingsPath { get => Path.Combine(Config,   "StorageMaintenance.xml"); }
        private  string StatusPath   { get => Path.Combine(Config,   "AutoBackupStatus.xml"); }

        internal StorageMaintenanceSettings Load()
        {
            lock(_gate)
            {
                var xml = ReadOptional(SettingsPath);

                if(xml is null)
                {
                    return StorageMaintenanceSettings.Default;
                }
                var value = new StorageMaintenanceSettings((int)xml.Element("WarningMiB")!, (int)xml.Element("MinimumMiB")!, (bool)xml.Element("AutoBackupEnabled")!, (string)xml.Element("DestinationDirectory")!, (int)xml.Element("IntervalHours")!, (int)xml.Element("RetryMinutes")!);

                if(!XNode.DeepEquals(xml, value.ToXml()))
                {
                    throw new InvalidDataException("儲存維護設定格式無效。");
                }
                return value;
            }
        }

        internal void ValidateDestination(StorageMaintenanceSettings settings, bool requireExisting)
        {
            if(settings.DestinationDirectory.Length == 0)
            {
                return;
            }
            string path = settings.DestinationDirectory;

            if(string.Equals(path, DataRoot, StringComparison.OrdinalIgnoreCase) || path.StartsWith(DataRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("備份目的地不可位於現用資料根內。");
            }

            if(requireExisting)
            {
                for(DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
                {
                    if((File.GetAttributes(directory.FullName) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != FileAttributes.Directory)
                    {
                        throw new IOException("備份目的地必須為既有普通目錄，不得經由重新解析點。");
                    }
                }
            }
        }

        internal void Save(StorageMaintenanceSettings settings, StorageMaintenanceSettings? expected = null)
        {
            ArgumentNullException.ThrowIfNull(settings);

            lock(_gate)
            {
                ValidateDestination(settings, settings.AutoBackupEnabled);

                if(expected is not null && Load() != expected)
                {
                    throw new InvalidOperationException("儲存維護設定已變更，請重新開啟。");
                }
                Write(SettingsPath, settings.ToXml());
            }
        }

        internal AutoBackupStatus? LoadStatus()
        {
            lock(_gate)
            {
                var xml = ReadOptional(StatusPath);

                if(xml is null)
                {
                    return null;
                }
                string lastSuccess = (string)xml.Element("LastSuccessUtc")!;
                var    value       = new AutoBackupStatus((string)xml.Element("SettingsHash")!, DateTimeOffset.ParseExact((string)xml.Element("AttemptUtc")!, "O", CultureInfo.InvariantCulture), (bool)xml.Element("Succeeded")!, (string)xml.Element("ArchivePath")!, (string)xml.Element("Detail")!, lastSuccess.Length == 0 ? null : DateTimeOffset.ParseExact(lastSuccess, "O", CultureInfo.InvariantCulture), (string)xml.Element("LastSuccessArchive")!);

                if(value.SettingsHash.Length != 64 || !value.SettingsHash.All(Uri.IsHexDigit) || (value.ArchivePath.Length != 0 && !Path.IsPathFullyQualified(value.ArchivePath)) || (value.LastSuccessUtc is null ? value.LastSuccessArchive.Length != 0 : !Path.IsPathFullyQualified(value.LastSuccessArchive)) || (value.Succeeded && (value.LastSuccessUtc != value.AttemptUtc || value.LastSuccessArchive != value.ArchivePath || value.ArchivePath.Length == 0)) || !XNode.DeepEquals(xml, value.ToXml()))
                {
                    throw new InvalidDataException("自動備份狀態格式無效。");
                }
                return value;
            }
        }

        internal void SaveStatus(AutoBackupStatus status)
        {
            lock(_gate)
                Write(StatusPath, status.ToXml());
        }

        private static XElement? ReadOptional(string path)
        {
            try
            {
                CheckPlain(path, false);
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536 });
                var       xml    = XElement.Load(reader);
                string?   hash   = (string?)xml.Attribute("sha256");
                xml.Attribute("sha256")?.Remove();

                if(hash != ResultFileCodec.Hash(RecipeXml.Serialize(xml)))
                {
                    throw new InvalidDataException("儲存維護 XML 雜湊不符。");
                }
                return xml;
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

        private static void CheckPlain(string path, bool directory)
        {
            var attrs = File.GetAttributes(path);

            if((attrs & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 || (attrs & FileAttributes.Directory) != 0 != directory)
            {
                throw new InvalidDataException("儲存維護設定必須位於普通檔案／目錄。");
            }
        }

        private static void Write(string path, XElement xml)
        {
            string parent = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(parent);

            for(DirectoryInfo? directory = new(parent); directory is not null; directory = directory.Parent)
                CheckPlain(directory.FullName, true);

            try
            {
                CheckPlain(path, false);
            }
            catch(FileNotFoundException)
            {
            }
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                var document = new XElement(xml);
                document.SetAttributeValue("sha256", ResultFileCodec.Hash(RecipeXml.Serialize(xml)));
                ResultFileCodec.WriteFile(temporary, RecipeXml.Serialize(document));

                if(!XNode.DeepEquals(xml, ReadOptional(temporary)))
                {
                    throw new InvalidDataException("儲存維護設定回讀驗證失敗。");
                }
                AtomicFileMutation.RetryFileMutation(() => File.Move(temporary, path, overwrite: true));
            }
            finally
            {
                if(File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }
    }
}
