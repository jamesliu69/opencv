using System.IO.Compression;
using System.Globalization;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>限制 ZIP 還原的宣告總量、可用磁碟空間及串流解壓計數。</summary>
    internal static class ZipRestoreLimits
    {
        /// <summary>Result 與完整資料根 ZIP 還原共用的預設解壓總量上限。</summary>
        internal const long DefaultMaximumBytes = 100L * 1024 * 1024 * 1024;
        /// <summary>還原完成後仍須保留的目的磁碟可用空間。</summary>
        internal const long ReservedFreeBytes   = 1024L * 1024 * 1024;

        /// <summary>在解壓前核對清單長度總量與目的磁碟保留空間。</summary>
        internal static long Preflight(IEnumerable<long> lengths, string destination, long maximumBytes, Func<string, long?>? freeBytes, bool checkSpace)
        {
            ArgumentNullException.ThrowIfNull(lengths);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
            long total = 0;

            foreach(long length in lengths)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(length);
                total = checked(total + length);

                if(total > maximumBytes)
                {
                    throw new InvalidDataException($"備份解壓總量超過上限 {maximumBytes} bytes。");
                }
            }

            if(checkSpace)
            {
                long free   = (freeBytes ?? StorageCapacity.ReadFreeBytes)(destination) ?? throw new IOException("無法取得還原目的磁碟可用空間。");
                long needed = checked(total + ReservedFreeBytes);

                if(free < needed)
                {
                    throw new IOException($"還原目的磁碟空間不足；需至少保留 {ReservedFreeBytes} bytes。");
                }
            }
            return total;
        }

        /// <summary>在每次串流讀取時限制單檔宣告長度與解壓總量。</summary>
        internal sealed class Counter(long declaredTotal, long maximumBytes)
        {
            /// <summary>跨檔累計已實際解壓的位元組數。</summary>
            private long _total;

            internal void Add(int bytes, long declaredFileLength, long fileTotal)
            {
                _total   = checked(_total + bytes);

                if(fileTotal > declaredFileLength || _total > declaredTotal || _total > maximumBytes)
                {
                    throw new InvalidDataException("ZIP 解壓資料超出單檔宣告長度或總量上限。");
                }
            }

            internal long Total { get => _total; }

            internal void RequireComplete()
            {
                if(_total != declaredTotal)
                {
                    throw new InvalidDataException("ZIP 解壓總長度與宣告清單不符。");
                }
            }
        }
    }

    /// <summary>備份以 ZIP 及逐檔 SHA-256 清單驗證；還原只發布通過完整性檢查的獨立目錄。</summary>
    internal static class ResultArchive
    {
        private const string ManifestName = "BackupManifest.xml";

        /// <summary>在結果目錄樹中拒絕任何重新解析點，供復原前及 ZIP 建立前呼叫。</summary>
        internal static void ValidateSourceTree(string root)
        {
            root = Path.GetFullPath(root);
            using IDisposable rootPin = LogRetentionFiles.PinDirectory(root);
            Walk(root);

            void Walk(string directory)
            {
                using IDisposable pin = LogRetentionFiles.PinDirectory(directory);

                foreach(string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    FileAttributes attributes = File.GetAttributes(path);

                    if((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                    {
                        throw new InvalidDataException("Results 備份拒絕重新解析點或裝置：" + path);
                    }

                    if((attributes & FileAttributes.Directory) != 0)
                    {
                        Walk(path);
                    }
                }
            }
        }

        /// <summary>逐層核對 Results 已知版面並以安全串流建立及驗證 ZIP。</summary>
        internal static void Create(string root, string destination, Func<bool> authorized)
        {
            ArgumentNullException.ThrowIfNull(authorized);
            RequireAuthorized(authorized);
            root        = Path.GetFullPath(root);
            destination = Path.GetFullPath(destination);
            ValidateSourceTree(root);
            using IDisposable rootPin = LogRetentionFiles.PinDirectory(root);
            using IDisposable destPin = LogRetentionFiles.PinDirectory(Path.GetDirectoryName(destination)!);
            List<string> files = CollectKnownFiles(root);
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                using(var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    using(var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        var manifest = new XElement("Backup", new XAttribute("format", 1));

                        foreach(string path in files)
                        {
                            RequireAuthorized(authorized);
                            using IDisposable fileParentPin = LogRetentionFiles.PinDirectory(Path.GetDirectoryName(path)!);
                            RequirePlainFile(path);
                            string name = Path.GetRelativePath(root, path).Replace('\\', '/');
                            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                            RequirePlainFile(path);
                            long length = source.Length;
                            using(var output = zip.CreateEntry(name, CompressionLevel.Optimal).Open())
                            {
                                using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                                byte[] buffer = new byte[128 * 1024];
                                long total = 0;

                                for(int read; (read = source.Read(buffer, 0, buffer.Length)) > 0;)
                                {
                                    RequireAuthorized(authorized);
                                    total = checked(total + read);

                                    if(total > length)
                                    {
                                        throw new InvalidDataException("Results 檔案讀取超出原始長度：" + name);
                                    }
                                    hash.AppendData(buffer, 0, read);
                                    output.Write(buffer, 0, read);
                                }

                                if(total != length || source.Length != length)
                                {
                                    throw new InvalidDataException("Results 檔案在備份期間變更：" + name);
                                }
                                manifest.Add(new XElement("File", new XAttribute("path", name), new XAttribute("sha256", Convert.ToHexString(hash.GetHashAndReset()))));
                            }
                        }
                        using var manifestStream = zip.CreateEntry(ManifestName).Open();
                        using var writer         = XmlWriter.Create(manifestStream, new XmlWriterSettings { Encoding = ResultFileCodec.Utf8 });
                        manifest.Save(writer);
                    }
                    stream.Flush(true);
                }

                // 不只依賴 ZIP CRC：重新讀取每個項目並核對 SHA-256。
                using(var zip = ZipFile.OpenRead(temporary))
                    Verify(zip, destination: null, authorized);
                RequireAuthorized(authorized);
                File.Move(temporary, destination, overwrite: false);
            }
            finally
            {
                if(File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }

        /// <summary>還原至不存在的新目錄，先檢查現存祖先、磁碟容量與管理員授權。</summary>
        internal static void Restore(string archive, string destination, Func<bool> authorized, long maximumBytes = ZipRestoreLimits.DefaultMaximumBytes, Func<string, long?>? freeBytes = null)
        {
            ArgumentNullException.ThrowIfNull(authorized);
            RequireAuthorized(authorized);
            if(!string.Equals(Path.GetExtension(archive), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("備份副檔名必須為 ZIP。");
            }
            destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
            RequireNew(destination);
            string parent = Path.GetDirectoryName(destination) ?? throw new ArgumentException("還原目的地無效。");
            ValidateExistingAncestors(parent);
            Directory.CreateDirectory(parent);
            using IDisposable parentPin = LogRetentionFiles.PinDirectory(parent);
            string stage = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            Directory.CreateDirectory(stage);

            try
            {
                using(var zip = ZipFile.OpenRead(archive))
                    Verify(zip, stage, authorized, maximumBytes, freeBytes);
                Directory.CreateDirectory(Path.Combine(stage, "_index"));
                Directory.CreateDirectory(Path.Combine(stage, "_pending"));
                Directory.CreateDirectory(Path.Combine(stage, "_recovery"));
                var restored = new ResultRepository(stage);
                restored.CheckHealth();
                RequireAuthorized(authorized);
                RequireNew(destination);
                ValidateExistingAncestors(parent);
                Directory.Move(stage, destination);
            }
            finally
            {
                if(Directory.Exists(stage))
                {
                    DeleteStage(stage);
                }
            }
        }

        /// <summary>驗證清單路徑、SHA-256、宣告解壓量及已發布目錄內容。</summary>
        private static void Verify(ZipArchive zip, string? destination, Func<bool> authorized, long maximumBytes = ZipRestoreLimits.DefaultMaximumBytes, Func<string, long?>? freeBytes = null)
        {
            Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.OrdinalIgnoreCase);

            foreach(ZipArchiveEntry entry in zip.Entries)
            {
                if(!entries.TryAdd(entry.FullName, entry))
                {
                    throw new InvalidDataException("備份含重複 ZIP 路徑。");
                }
            }

            if(!entries.Remove(ManifestName, out var manifestEntry) || manifestEntry.FullName != ManifestName)
            {
                throw new InvalidDataException("備份缺少 SHA-256 清單。");
            }
            if(manifestEntry.Length > 512L * 1024 * 1024)
            {
                throw new InvalidDataException("備份清單超過允許大小。");
            }
            long declaredTotal = ZipRestoreLimits.Preflight(entries.Values.Select(entry => entry.Length).Append(manifestEntry.Length), destination ?? "", maximumBytes, freeBytes, destination is not null);
            XElement manifest;

            using(var stream = manifestEntry.Open())
                using(var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 512L * 1024 * 1024 }))
                    manifest = XElement.Load(reader);

            if(manifest.Name != "Backup" || (string?)manifest.Attribute("format") != "1")
            {
                throw new InvalidDataException("備份格式無效。");
            }

            List<(string Name, string[] Parts, ZipArchiveEntry Entry, string Hash)> files = new();

            foreach(var file in manifest.Elements("File"))
            {
                string   name  = (string?)file.Attribute("path")   ?? throw new InvalidDataException("備份清單缺少路徑。");
                string   hash  = (string?)file.Attribute("sha256") ?? throw new InvalidDataException("備份清單缺少 SHA-256。");
                string[] parts = name.Split('/');

                if(parts.Any(p => p.Length == 0 || p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.Contains('\\') || p.EndsWith('.') || p.EndsWith(' ')) || string.Equals(name, "Storage.lock", StringComparison.OrdinalIgnoreCase) || hash.Length != 64 || !hash.All(char.IsAsciiHexDigitUpper) || !entries.Remove(name, out var entry) || entry.FullName != name)
                {
                    throw new InvalidDataException("備份路徑不安全、重複或不存在。");
                }
                files.Add((name, parts, entry, hash));
            }

            if(entries.Count != 0)
            {
                throw new InvalidDataException("備份含有未列入清單的檔案。");
            }
            ZipRestoreLimits.Counter counter = new(declaredTotal, maximumBytes);
            counter.Add(checked((int)manifestEntry.Length), manifestEntry.Length, 0);

            foreach(var file in files)
            {
                RequireAuthorized(authorized);
                using var input = file.Entry.Open();

                if(destination is null)
                {
                    if(CopyHash(input, null, file.Entry.Length, counter) != file.Hash)
                    {
                        throw new InvalidDataException($"備份 SHA-256 不符：{file.Name}");
                    }
                }
                else
                {
                    string path = Path.Combine(destination, Path.Combine(file.Parts));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using IDisposable directoryPin = LogRetentionFiles.PinDirectory(Path.GetDirectoryName(path)!);

                    using(var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        if(CopyHash(input, output, file.Entry.Length, counter) != file.Hash)
                        {
                            throw new InvalidDataException($"備份 SHA-256 不符：{file.Name}");
                        }
                        output.Flush(true);
                    }

                    RequirePlainFile(path);
                }
            }
            counter.RequireComplete();
        }

        /// <summary>逐段計數並雜湊解壓位元組，超出清單長度時立即中止。</summary>
        private static string CopyHash(Stream input, Stream? output, long declaredLength, ZipRestoreLimits.Counter counter)
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[128 * 1024];
            long total = 0;

            for(int read; (read = input.Read(buffer, 0, buffer.Length)) > 0;)
            {
                total = checked(total + read);
                counter.Add(read, declaredLength, total);
                hash.AppendData(buffer, 0, read);
                output?.Write(buffer, 0, read);
            }

            if(total != declaredLength)
            {
                throw new InvalidDataException("備份檔案實際解壓長度與 ZIP 宣告不符。");
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        /// <summary>確認指定檔案仍為普通檔案。</summary>
        private static void RequirePlainFile(string path)
        {
            FileAttributes attributes = File.GetAttributes(path);

            if((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) != 0)
            {
                throw new InvalidDataException("Results 備份拒絕重新解析點、裝置或目錄檔案：" + path);
            }
        }

        /// <summary>確認授權回呼仍允許管理員執行備份或還原。</summary>
        private static void RequireAuthorized(Func<bool> authorized)
        {
            if(!authorized())
            {
                throw new UnauthorizedAccessException("檢測資料備份／還原僅限管理員。");
            }
        }

        /// <summary>確保還原目的地不存在，且每個已存在祖先均為普通目錄。</summary>
        private static void ValidateExistingAncestors(string directory)
        {
            Stack<string> chain = new();

            for(DirectoryInfo? current = new(Path.GetFullPath(directory)); current is not null; current = current.Parent)
            {
                chain.Push(current.FullName);
            }

            foreach(string path in chain)
            {
                if(Directory.Exists(path))
                {
                    FileAttributes attributes = File.GetAttributes(path);

                    if((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 || (attributes & FileAttributes.Directory) == 0)
                    {
                        throw new InvalidDataException("還原目的地祖先不得為重新解析點、裝置或普通檔案：" + path);
                    }
                }
                else if(File.Exists(path))
                {
                    throw new InvalidDataException("還原目的地祖先不是目錄：" + path);
                }
            }
        }

        /// <summary>拒絕既有還原目錄或檔案，避免覆寫任何資料。</summary>
        private static void RequireNew(string path)
        {
            if(Directory.Exists(path) || File.Exists(path))
            {
                throw new IOException("還原目的地必須為尚不存在的目錄。");
            }
        }

        /// <summary>逐層檢查並移除本次還原建立的暫存目錄。</summary>
        private static void DeleteStage(string directory)
        {
            using IDisposable parentPin = LogRetentionFiles.PinDirectory(Path.GetDirectoryName(directory)!);

            using(LogRetentionFiles.PinDirectory(directory))
            {
                foreach(string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    FileAttributes attributes = File.GetAttributes(path);

                    if((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                    {
                        throw new InvalidDataException("拒絕清理含重新解析點的還原暫存：" + path);
                    }

                    if((attributes & FileAttributes.Directory) != 0)
                    {
                        DeleteStage(path);
                    }
                    else
                    {
                        File.Delete(path);
                    }
                }
            }
            Directory.Delete(directory);
        }

        /// <summary>檢查目錄項目的型態與 Results/2 既知路徑結構。</summary>
        private static List<string> CollectKnownFiles(string root)
        {
            List<string> files = new();
            Walk(root, "");
            return files;

            void Walk(string directory, string relative)
            {
                using IDisposable pin = LogRetentionFiles.PinDirectory(directory);

                foreach(string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    FileAttributes attributes = File.GetAttributes(path);

                    if((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                    {
                        throw new InvalidDataException("Results 備份拒絕重新解析點或裝置：" + path);
                    }
                    string name = Path.GetFileName(path);
                    string child = relative.Length == 0 ? name : relative + "/" + name;
                    bool directoryEntry = (attributes & FileAttributes.Directory) != 0;

                    if(!KnownLayoutPath(child, directoryEntry))
                    {
                        throw new InvalidDataException("Results 含未識別版面項目，拒絕備份：" + child);
                    }

                    if(directoryEntry)
                    {
                        Walk(path, child);
                    }
                    else if(child != "Storage.lock")
                    {
                        files.Add(path);
                    }
                }
            }
        }

        /// <summary>依 Results/2 的索引、恢復、日期分區及結果檔案版面驗證相對路徑。</summary>
        private static bool KnownLayoutPath(string relative, bool directory)
        {
            string[] parts = relative.Split('/');

            if(parts.Length == 1)
            {
                if(directory)
                {
                    return parts[0] is "_index" or "_pending" or "_recovery" || IsYear(parts[0]);
                }
                return parts[0] is "Layout.txt" or "Storage.lock";
            }

            if(parts[0] == "_recovery")
            {
                return true;
            }
            if(parts[0] == "_pending")
            {
                return false;
            }
            if(parts[0] == "_index")
            {
                if(parts.Length == 2 && directory)
                {
                    return parts[1].Length == 2 && parts[1].All(Uri.IsHexDigit) && parts[1] == parts[1].ToLowerInvariant();
                }
                return parts.Length == 3 && !directory && Guid.TryParseExact(Path.GetFileNameWithoutExtension(parts[2]), "N", out Guid id) && id != Guid.Empty && Path.GetExtension(parts[2]) == ".txt" && id.ToString("N")[..2] == parts[1];
            }

            if(!IsYear(parts[0]))
            {
                return false;
            }
            if(parts.Length == 2)
            {
                return directory && DatePart(parts[1], 2, 1, 12);
            }
            if(parts.Length == 3)
            {
                return directory && DatePart(parts[1], 2, 1, 12) && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int year) && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int month) && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int day) && day <= DateTime.DaysInMonth(year, month);
            }
            if(parts.Length == 4)
            {
                if(directory)
                {
                    return Enum.TryParse(parts[3], false, out InspectionStatus status) && Enum.IsDefined(status) && status.ToString() == parts[3];
                }
                return parts[3] is "Inspection.csv" or "Measurements.csv" or "DaySeal.txt" || parts[3] is "Inspection.csv.retained.zip" or "Measurements.csv.retained.zip";
            }
            if(parts.Length == 5)
            {
                return directory && Enum.TryParse(parts[3], false, out InspectionStatus status) && Enum.IsDefined(status) && status.ToString() == parts[3] && IsRecordDirectory(parts[4], parts[0], parts[1], parts[2]);
            }
            if(parts.Length == 6 && !directory && Enum.TryParse(parts[3], false, out InspectionStatus recordStatus) && Enum.IsDefined(recordStatus) && recordStatus.ToString() == parts[3] && IsRecordDirectory(parts[4], parts[0], parts[1], parts[2]))
            {
                string file = parts[5];
                string logical = file.EndsWith(RetainedArtifact.Suffix, StringComparison.Ordinal) ? file[..^RetainedArtifact.Suffix.Length] : file;
                return logical is "Record.xml" or "Manifest.xml" or "Overlay.png" || RetainedArtifact.IsArchivable(logical);
            }
            return false;
        }

        /// <summary>驗證年份及月日格式，避免把任意目錄當成正式日期分區。</summary>
        private static bool IsYear(string value) => value.Length == 4 && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int year) && year is >= 1 and <= 9999;

        /// <summary>驗證固定長度的日期分區元件。</summary>
        private static bool DatePart(string value, int length, int minimum, int maximum) => value.Length == length && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= minimum && number <= maximum;

        /// <summary>驗證逐筆資料目錄名稱所記錄的 UTC 日期及唯一識別格式。</summary>
        private static bool IsRecordDirectory(string name, string year, string month, string day)
        {
            return name.Length == 52 && name[19] == '-' && long.TryParse(name.AsSpan(0, 19), NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) && ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks && DateTime.TryParseExact($"{year}/{month}/{day}", "yyyy/MM/dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date) && new DateTime(ticks, DateTimeKind.Utc).Date == date.Date && Guid.TryParseExact(name[20..], "N", out Guid id) && id != Guid.Empty;
        }
    }
}
