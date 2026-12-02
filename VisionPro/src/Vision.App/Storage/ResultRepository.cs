using Microsoft.VisualBasic.FileIO;
using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Xml;
using System.Xml.Linq;
using static VisionPro.AtomicFileMutation;

namespace VisionPro
{
    /// <summary>單一寫入者、不可變檢測資料、原子目錄提交及可重建的日分區 CSV。</summary>
    internal sealed partial class ResultRepository
    {
        private const    string                           Layout          = "VisionPro.Results/2";
        /// <summary>封存 UTC 日期分區時建立的持久標記檔名。</summary>
        private const    string                           DaySealName     = "DaySeal.txt";
        /// <summary>用以辨識本程式日封存標記版本的固定 UTF-8 內容。</summary>
        private const    string                           DaySealContent  = "VisionPro.Results.DaySeal/1\n";
        private const    string                           PurgedPrefix    = "Purged-";
        private const    string                           TombstonePrefix = "PURGED/1\n";
        private readonly Func<StorageMaintenanceSettings> _capacitySettings;
        private readonly Func<string, long?>              _freeBytes;
        private readonly object                           _gate = new();
        private readonly string                           _root;

        internal ResultRepository(string directory, Func<StorageMaintenanceSettings>? settings = null, Func<string, long?>? freeBytes = null)
        {
            _root             = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            _capacitySettings = settings  ?? (() => StorageMaintenanceSettings.Default);
            _freeBytes        = freeBytes ?? StorageCapacity.ReadFreeBytes;
            Directory.CreateDirectory(_root);
            using var guard  = AcquireLock(create: true);
            string    marker = Path.Combine(_root, "Layout.txt");

            if(!File.Exists(marker))
            {
                if(Directory.EnumerateFileSystemEntries(_root).Any(p => Path.GetFileName(p) != "Storage.lock"))
                {
                    throw new InvalidDataException("檢測資料目錄非空，缺少格式識別檔。");
                }
                Directory.CreateDirectory(IndexRoot);
                Directory.CreateDirectory(PendingRoot);
                Directory.CreateDirectory(RecoveryRoot);
                ResultFileCodec.WriteFile(marker, ResultFileCodec.Utf8.GetBytes(Layout));
            }
            RequireLayout();
            RecoverPending();
        }

        // MES is bound to the product's canonical <dataRoot>/Results repository.
        // Standalone result archives cannot be paired with an unrelated MES outbox.
        internal string? MesDataRoot { get => string.Equals(Path.GetFileName(_root), "Results", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(_root) : null; }

        private string IndexRoot    { get => Path.Combine(_root, "_index"); }
        private string PendingRoot  { get => Path.Combine(_root, "_pending"); }
        private string RecoveryRoot { get => Path.Combine(_root, "_recovery"); }

        internal long?           FreeBytes { get => _freeBytes(_root); }
        internal StorageCapacity Capacity  { get => StorageCapacity.Evaluate(_capacitySettings(), FreeBytes); }

        private FileStream AcquireLock(bool create = false)
        {
            string path  = Path.Combine(_root, "Storage.lock");
            var    timer = Stopwatch.StartNew();

            while(true)
            {
                try
                {
                    return new FileStream(path, create ? FileMode.OpenOrCreate : FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
                catch(IOException ex) when((ex.HResult & 0xffff) is 32 or 33 && timer.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Thread.Sleep(20);
                }
            }
        }

        internal static void MoveDirectoryAtomic(string source, string destination) => RetryFileMutation(() => Directory.Move(source, destination));

        private void RequireLayout()
        {
            if(File.ReadAllText(Path.Combine(_root, "Layout.txt"), ResultFileCodec.Utf8) != Layout || !Directory.Exists(IndexRoot) || !Directory.Exists(PendingRoot) || !Directory.Exists(RecoveryRoot))
            {
                throw new InvalidDataException("檢測資料目錄不完整。");
            }
        }

        internal void RequireAdmission() => Capacity.RequireAvailable();

        private static string Relative(InspectionRecord r)
        {
            DateTimeOffset utc = r.Timestamp.ToUniversalTime();
            return utc.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) + "/" + r.Status + "/" + utc.Ticks.ToString("D19", CultureInfo.InvariantCulture) + "-" + r.RequestId.ToString("N");
        }

        private string ResolveRecord(string relative, Guid id)
        {
            string[] parts = relative.Split('/');

            if(parts.Length != 5 || parts[0].Length != 4 || parts[1].Length != 2 || parts[2].Length != 2 || !DateTime.TryParseExact(string.Join('/', parts.Take(3)), "yyyy/MM/dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || !Enum.TryParse<InspectionStatus>(parts[3], false, out var status) || !Enum.IsDefined(status) || status.ToString() != parts[3] || parts[4].Length != 52 || parts[4][19] != '-' || !long.TryParse(parts[4].AsSpan(0, 19), NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks || new DateTime(ticks, DateTimeKind.Utc).Date != date.Date || parts[4][20..] != id.ToString("N"))
            {
                throw new InvalidDataException("檢測紀錄路徑索引損壞。");
            }
            return Path.Combine(_root, Path.Combine(parts));
        }

        private string IndexPath(Guid id)
        {
            string value = id.ToString("N");
            return Path.Combine(IndexRoot, value[..2], value + ".txt");
        }

        private static string RecordIdFromDirectory(string path)
        {
            string name = Path.GetFileName(path);

            if(name.Length != 52 || name[19] != '-')
            {
                throw new InvalidDataException("檢測目錄名稱無效。");
            }
            return name[20..];
        }

        private static Guid   IdFromDirectory(string path)               => Guid.ParseExact(RecordIdFromDirectory(path), "N");
        private static string ReadText(string        path)               => File.ReadAllText(path, ResultFileCodec.Utf8);
        private static void   WriteText(string       path, string value) => ResultFileCodec.WriteFile(path, ResultFileCodec.Utf8.GetBytes(value));

        private string? Find(Guid id)
        {
            // 查詢指定 RequestId 時，避免看到提交前已建立但尚未發布的索引。
            using var guard = AcquireLock();
            return FindLocked(id);
        }

        private string? FindLocked(Guid id)
        {
            string index = IndexPath(id);

            if(!File.Exists(index))
            {
                return null;
            }
            string text   = ReadText(index);
            bool   purged = text.StartsWith(TombstonePrefix, StringComparison.Ordinal);
            string path   = ResolveRecord(purged ? text[TombstonePrefix.Length..] : text, id);

            if(purged)
            {
                if(Directory.Exists(path) || Path.GetFileName(Path.GetDirectoryName(path)!) is not ("OK" or "NG"))
                {
                    throw new InvalidDataException("已清除 RequestId 索引不一致。");
                }
                return null;
            }
            return Directory.Exists(path) ? path : throw new InvalidDataException("RequestId 索引指向不存在的檢測紀錄。");
        }

        internal void Insert(InspectionRecord record, byte[]? raw, byte[]? overlay)
        {
            ArgumentNullException.ThrowIfNull(record);

            if(record.RequestId == Guid.Empty || !Enum.IsDefined(record.Status))
            {
                throw new ArgumentException("檢測 RequestId 或狀態無效。");
            }

            if(raw is not null && record.SourceHash != ResultFileCodec.Hash(raw))
            {
                throw new InvalidDataException("檢測影像雜湊與紀錄不符。");
            }

            if(raw is null && (!string.IsNullOrEmpty(record.SourceHash) || record.Status is InspectionStatus.OK or InspectionStatus.NG))
            {
                throw new InvalidDataException("完成的檢測或具有來源雜湊的紀錄必須保存來源影像。");
            }

            if(raw is { Length: 0 } || overlay is { Length: 0 })
            {
                throw new InvalidDataException("影像不可為空。");
            }
            ResultFileCodec.ValidateFrame(record);

            lock(_gate)
                using(AcquireLock())
                {
                    RequireLayout();
                    RecoverPending();

                    if(File.Exists(IndexPath(record.RequestId)))
                    {
                        throw new InvalidOperationException($"RequestId {record.RequestId:N} 已存在，不得重複計數。");
                    }
                    long bytes = (long)(raw?.Length ?? 0) + (overlay?.Length ?? 0);
                    Capacity.RequireAvailable(bytes);
                    string relative    = Relative(record);
                    string destination = ResolveRecord(relative, record.RequestId);
                    string day         = Path.GetDirectoryName(Path.GetDirectoryName(destination)!)!;
                    RequireMutableDay(day);
                    string pending = Path.Combine(PendingRoot, record.RequestId.ToString("N"));
                    string payload = Path.Combine(pending,     "Payload");
                    Directory.CreateDirectory(payload);

                    // 日誌先落盤；提交後若 CSV 投影尚未完成，復原時可定位受影響的日期。
                    WriteText(Path.Combine(pending, "Journal.txt"), relative);
                    string? sourceName = raw is null ? null : ResultFileCodec.SourceName(raw);
                    var     stored     = new ResultFileCodec.Stored(record, Environment.MachineName, record.CameraId ?? "", $"VisionPro-ABI-{NativeInspector.AbiVersion}", sourceName, overlay is null ? null : "Overlay.png", overlay is null ? null : ResultFileCodec.Hash(overlay));

                    if(raw is not null)
                    {
                        ResultFileCodec.WriteFile(Path.Combine(payload, sourceName!), raw);
                    }

                    if(overlay is not null)
                    {
                        ResultFileCodec.WriteFile(Path.Combine(payload, "Overlay.png"), overlay);
                    }
                    string recordPath = Path.Combine(payload, "Record.xml");
                    ResultFileCodec.WriteXml(recordPath, ResultFileCodec.Encode(stored));
                    WriteText(Path.Combine(payload,                "Inspection.csv"),   ResultFileCodec.InspectionRow(stored, relative) + "\r\n");
                    WriteText(Path.Combine(payload,                "Measurements.csv"), string.Concat(ResultFileCodec.MeasurementRows(stored).Select(row => row + "\r\n")));
                    ResultFileCodec.WriteXml(Path.Combine(payload, "Manifest.xml"), new XElement("Manifest", new XAttribute("format", 1), Directory.EnumerateFiles(payload).OrderBy(Path.GetFileName, StringComparer.Ordinal).Select(p => new XElement("File", new XAttribute("name", Path.GetFileName(p)), new XAttribute("sha256", ResultFileCodec.HashFile(p))))));
                    _ = Load(payload, verifyAll: true);

                    // 預留日 CSV 投影與索引空間；不足時保留 pending 證據、不發布 OK/NG。
                    long remaining = checked(new FileInfo(Path.Combine(payload, "Inspection.csv")).Length + new FileInfo(Path.Combine(payload, "Measurements.csv")).Length + 65536);
                    Capacity.RequireAvailable(remaining);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    string index = IndexPath(record.RequestId);
                    Directory.CreateDirectory(Path.GetDirectoryName(index)!);

                    // 索引於原子目錄搬移之前建立；未提交時日誌能撤銷索引且保留原始資料。
                    WriteText(index, relative);
                    MoveDirectoryAtomic(payload, destination);
                    AppendCsv(day, destination);
                    RetryFileMutation(() => Directory.Delete(pending, recursive: true));
                }
        }

        /// <summary>將單筆 CSV 投影附加至尚未封存的 UTC 日分區。</summary>
        private static void AppendCsv(string day, string recordDirectory)
        {
            Append(Path.Combine(day, "Inspection.csv"),   ResultFileCodec.InspectionHeader,  Path.Combine(recordDirectory, "Inspection.csv"));
            Append(Path.Combine(day, "Measurements.csv"), ResultFileCodec.MeasurementHeader, Path.Combine(recordDirectory, "Measurements.csv"));
        }

        private static void Append(string destination, string header, string fragment)
        {
            using var output = new FileStream(destination, FileMode.Append, FileAccess.Write, FileShare.Read);

            if(output.Length == 0)
            {
                output.Write(ResultFileCodec.Utf8.GetBytes(header + "\r\n"));
            }
            using var input = File.OpenRead(fragment);
            input.CopyTo(output);
            output.Flush(true);
        }

        private void RecoverPending()
        {
            RecoverArtifactStages();

            foreach(string purged in Directory.EnumerateDirectories(RecoveryRoot, PurgedPrefix + "*"))
                CompletePurge(purged);

            foreach(string pending in Directory.EnumerateDirectories(PendingRoot))
            {
                Guid   id      = Guid.ParseExact(Path.GetFileName(pending), "N");
                string journal = Path.Combine(pending, "Journal.txt");

                if(!File.Exists(journal))
                {
                    // 目錄建立前期或正常提交後清理日誌時中斷。
                    string existingIndex = IndexPath(id);

                    if(File.Exists(existingIndex))
                    {
                        string existing = ResolveRecord(ReadText(existingIndex), id);

                        if(!Directory.Exists(existing))
                        {
                            throw new InvalidDataException("未完成交易缺少提交日誌。");
                        }
                        _ = LoadCommitted(existing, verifyAll: true);
                        RebuildDay(Path.GetDirectoryName(Path.GetDirectoryName(existing)!)!);
                        Quarantine(pending, "已提交交易的清理中斷，日 CSV 已復原");
                    }
                    else
                    {
                        Quarantine(pending, "交易在日誌建立前中斷");
                    }
                    continue;
                }
                string relative = ReadText(journal);
                string index    = IndexPath(id);
                string committed;

                try
                {
                    committed = ResolveRecord(relative, id);
                }
                catch(InvalidDataException) when(!File.Exists(index))
                {
                    Quarantine(pending, "交易在日誌寫入時中斷，原始暫存資料已隔離");
                    continue;
                }

                if(Directory.Exists(committed))
                {
                    var recovered = Load(committed, verifyAll: true);

                    if(recovered.Record.RequestId != id || Relative(recovered.Record) != relative)
                    {
                        throw new InvalidDataException("復原時檢測紀錄與提交日誌不一致。");
                    }

                    if(!File.Exists(index))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(index)!);
                        WriteText(index, relative);
                    }
                    else if(ReadText(index) != relative)
                    {
                        throw new InvalidDataException("復原時 RequestId 索引不一致。");
                    }
                    RebuildDay(Path.GetDirectoryName(Path.GetDirectoryName(committed)!)!);
                    Quarantine(pending, "已提交紀錄，日 CSV 已復原");
                }
                else
                {
                    if(File.Exists(index))
                    {
                        string indexed = ReadText(index);

                        // 索引尚未 Flush 時可能只完成部分寫入；日誌仍可確認所有權。
                        if(!relative.StartsWith(indexed, StringComparison.Ordinal))
                        {
                            throw new InvalidDataException("未提交交易索引不一致。");
                        }
                        RetryFileMutation(() => File.Delete(index));
                    }
                    Quarantine(pending, "未完成提交，原始暫存資料已隔離");
                }
            }
        }

        private void Quarantine(string pending, string reason)
        {
            string destination = Path.Combine(RecoveryRoot, Path.GetFileName(pending) + "-"                          + Guid.NewGuid().ToString("N"));
            WriteText(Path.Combine(pending,                 "Recovery-"               + Guid.NewGuid().ToString("N") + ".txt"), DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) + " " + reason);
            MoveDirectoryAtomic(pending, destination);
        }

        private static IEnumerable<string> RecordDirectories(string day)
        {
            foreach(InspectionStatus status in Enum.GetValues<InspectionStatus>())
            {
                string directory = Path.Combine(day, status.ToString());

                if(Directory.Exists(directory))
                {
                    foreach(string record in Directory.EnumerateDirectories(directory))
                        yield return record;
                }
            }
        }

        private void RebuildDay(string day)
        {
            RequireMutableDay(day);
            string[] records = RecordDirectories(day).OrderBy(Path.GetFileName, StringComparer.Ordinal).ToArray();

            foreach(string path in records)
                _ = LoadCommitted(path, verifyAll: true);

            foreach((string name, string header) in new[] { ("Inspection.csv", ResultFileCodec.InspectionHeader), ("Measurements.csv", ResultFileCodec.MeasurementHeader) })
            {
                string temporary = Path.Combine(day, name + "." + Guid.NewGuid().ToString("N") + ".tmp");

                try
                {
                    using(var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(ResultFileCodec.Utf8.GetBytes(header + "\r\n"));

                        foreach(string path in records)
                        {
                            using var retained = new RetainedArtifact.Reader(Path.Combine(path, name));
                            using var input    = retained.Open();
                            input.CopyTo(stream);
                        }
                        stream.Flush(true);
                    }
                    RetryFileMutation(() => File.Move(temporary, Path.Combine(day, name), overwrite: true));
                }
                finally
                {
                    if(File.Exists(temporary))
                    {
                        RetryFileMutation(() => File.Delete(temporary));
                    }
                }
            }
        }

        /// <summary>載入結果 Record 與 Manifest，容忍有明確 pruned 標記的影像缺檔。</summary>
        private static ResultFileCodec.Stored Load(string directory, bool verifyAll = false)
        {
            var manifest = ResultFileCodec.ReadXml(Path.Combine(directory, "Manifest.xml"));

            if(manifest.Name != "Manifest" || (string?)manifest.Attribute("format") != "1")
            {
                throw new InvalidDataException("檢測 Manifest 無效。");
            }
            var fileElements = manifest.Elements("File").ToDictionary(f => (string?)f.Attribute("name")        ?? throw new InvalidDataException("Manifest 缺少檔名。"), f => f, StringComparer.Ordinal);
            var files        = fileElements.ToDictionary(f => f.Key, f => (string?)f.Value.Attribute("sha256") ?? throw new InvalidDataException("Manifest 缺少 SHA-256。"), StringComparer.Ordinal);
            var pruned       = new HashSet<string>(StringComparer.Ordinal);

            foreach(var pair in fileElements)
            {
                string? marker   = (string?)pair.Value.Attribute("pruned");
                string? prunedAt = (string?)pair.Value.Attribute("prunedAt");

                if(marker is not null && marker is not ("true" or "false"))
                {
                    throw new InvalidDataException("檢測 Manifest 的 pruned 標記無效。");
                }

                if(marker == "true")
                {
                    if(!DateTimeOffset.TryParseExact(prunedAt, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset timestamp) || timestamp.Offset != TimeSpan.Zero)
                    {
                        throw new InvalidDataException("檢測 Manifest 的 prunedAt 時間無效。");
                    }
                    pruned.Add(pair.Key);
                }
                else if(prunedAt is not null)
                {
                    throw new InvalidDataException("檢測 Manifest 未標記 pruned 卻含有 prunedAt。");
                }
            }

            if(!files.TryGetValue("Record.xml", out string? hash) || ResultFileCodec.HashFile(Path.Combine(directory, "Record.xml")) != hash)
            {
                throw new InvalidDataException("檢測紀錄完整性檢查失敗。");
            }
            var stored = ResultFileCodec.Decode(ResultFileCodec.ReadXml(Path.Combine(directory, "Record.xml")));

            if(!ResultFileCodec.SafeSourceName(stored.SourceFile) || stored.OverlayFile is not (null or "Overlay.png") || stored.OverlayFile is null != stored.OverlayHash is null || stored.SourceFile is null != string.IsNullOrEmpty(stored.Record.SourceHash) || (stored.Record.Status is InspectionStatus.OK or InspectionStatus.NG && stored.SourceFile is null))
            {
                throw new InvalidDataException("影像紀錄欄位不一致。");
            }

            if(pruned.Count != 0 && stored.Record.Status is not (InspectionStatus.OK or InspectionStatus.NG))
            {
                throw new InvalidDataException("異常／未檢測紀錄不得標記 pruned。");
            }

            if(pruned.Any(name => name != stored.SourceFile && name != stored.OverlayFile))
            {
                throw new InvalidDataException("檢測 Manifest 只能標記來源影像或疊圖為 pruned。");
            }
            var expected = new HashSet<string>(["Record.xml", "Inspection.csv", "Measurements.csv"], StringComparer.Ordinal);

            if(stored.SourceFile is not null)
            {
                expected.Add(stored.SourceFile);
            }

            if(stored.OverlayFile is not null)
            {
                expected.Add(stored.OverlayFile);
            }

            if(!expected.SetEquals(files.Keys) || (stored.SourceFile is not null && files[stored.SourceFile] != stored.Record.SourceHash) || (stored.OverlayFile is not null && files[stored.OverlayFile] != stored.OverlayHash))
            {
                throw new InvalidDataException("檢測 Manifest 與影像雜湊不一致。");
            }

            if(verifyAll)
            {
                // 只有已明確標記的歷史 pruned 影像允許缺檔；
                // 仍存在的原檔或 ZIP 一律驗證原始雜湊，不能忽略損壞。
                var physical = new HashSet<string>(StringComparer.Ordinal) { "Manifest.xml" };

                foreach(string name in expected)
                {
                    string path = Path.Combine(directory, name);

                    if(File.Exists(path))
                    {
                        physical.Add(name);
                    }

                    if(RetainedArtifact.IsArchivable(name) && RetainedArtifact.HasArchive(path))
                    {
                        physical.Add(name + RetainedArtifact.Suffix);
                    }
                }

                if(!physical.SetEquals(Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName)!))
                {
                    throw new InvalidDataException("檢測資料檔案缺少或多出。");
                }

                foreach(var pair in files.Where(pair => !pruned.Contains(pair.Key) || physical.Contains(pair.Key) || physical.Contains(pair.Key + RetainedArtifact.Suffix)))
                    if((RetainedArtifact.IsArchivable(pair.Key) ? RetainedArtifact.Inspect(Path.Combine(directory, pair.Key), pair.Value).Sha256 : ResultFileCodec.HashFile(Path.Combine(directory, pair.Key))) != pair.Value)
                    {
                        throw new InvalidDataException($"檢測檔案完整性檢查失敗：{pair.Key}");
                    }

                // 雜湊只能確認檔案未意外變更；CSV 投影仍須與同一筆 XML 的內容一致。
                if(ResultFileCodec.Utf8.GetString(RetainedArtifact.ReadBytes(Path.Combine(directory, "Inspection.csv"), files["Inspection.csv"])) != ResultFileCodec.InspectionRow(stored, Relative(stored.Record)) + "\r\n" || ResultFileCodec.Utf8.GetString(RetainedArtifact.ReadBytes(Path.Combine(directory, "Measurements.csv"), files["Measurements.csv"])) != string.Concat(ResultFileCodec.MeasurementRows(stored).Select(row => row + "\r\n")))
                {
                    throw new InvalidDataException("檢測 CSV 投影與 XML 紀錄不一致。");
                }
            }
            return stored;
        }

        private ResultFileCodec.Stored LoadCommitted(string path, bool verifyAll = false)
        {
            var    stored   = Load(path, verifyAll);
            string relative = Relative(stored.Record);

            if(!string.Equals(ResolveRecord(relative, stored.Record.RequestId), path, StringComparison.OrdinalIgnoreCase) || ReadText(IndexPath(stored.Record.RequestId)) != relative)
            {
                throw new InvalidDataException("檢測紀錄與目錄／RequestId 索引不一致。");
            }
            return stored;
        }

        private static void ValidateFilter(Filter f)
        {
            ArgumentNullException.ThrowIfNull(f);

            if(f.FromInclusive >= f.ToExclusive)
            {
                throw new ArgumentException("查詢起始時間必須早於結束時間。");
            }

            if(f.RecipeVersion is < 1 || (f.Status.HasValue && !Enum.IsDefined(f.Status.Value)))
            {
                throw new ArgumentException("查詢配方版本或狀態無效。");
            }
        }

        private static bool Matches(ResultFileCodec.Stored s, Filter f)
        {
            var r = s.Record;
            return (!f.FromInclusive.HasValue || r.Timestamp >= f.FromInclusive.Value) && (!f.ToExclusive.HasValue || r.Timestamp < f.ToExclusive.Value) && (!f.RecipeId.HasValue || r.RecipeId == f.RecipeId.Value) && (!f.RecipeVersion.HasValue || r.RecipeVersion == f.RecipeVersion.Value) && (f.Serial is null || r.Serial == f.Serial) && (f.Lot is null || r.Lot == f.Lot) && (!f.Status.HasValue || r.Status == f.Status.Value) && (!f.RequestId.HasValue || r.RequestId == f.RequestId.Value) && (f.CameraId is null || s.Camera == f.CameraId);
        }

        private IEnumerable<string> Days(Filter filter)
        {
            var min = filter.FromInclusive?.UtcDateTime.Date;
            var max = filter.ToExclusive?.UtcDateTime;

            foreach(string year in Directory.EnumerateDirectories(_root).OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
            {
                if(Path.GetFileName(year).Length != 4 || !int.TryParse(Path.GetFileName(year), out int y) || y is < 1 or > 9999)
                {
                    continue;
                }

                foreach(string month in Directory.EnumerateDirectories(year).OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
                {
                    if(Path.GetFileName(month).Length != 2 || !int.TryParse(Path.GetFileName(month), out int m) || m is < 1 or > 12)
                    {
                        continue;
                    }

                    foreach(string day in Directory.EnumerateDirectories(month).OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
                    {
                        if(Path.GetFileName(day).Length != 2 || !int.TryParse(Path.GetFileName(day), out int d) || d < 1 || d > DateTime.DaysInMonth(y, m))
                        {
                            continue;
                        }
                        var date = new DateTime(y, m, d, 0, 0, 0, DateTimeKind.Utc);

                        if(min.HasValue && date < min.Value || max.HasValue && date >= max.Value)
                        {
                            continue;
                        }
                        yield return day;
                    }
                }
            }
        }

        private IEnumerable<ResultFileCodec.Stored> Enumerate(Filter filter, CancellationToken token = default(CancellationToken), bool lockHeld = false)
        {
            ValidateFilter(filter);
            RequireLayout();

            if(filter.RequestId is Guid id)
            {
                token.ThrowIfCancellationRequested();
                string? path = lockHeld ? FindLocked(id) : Find(id);

                if(path is not null)
                {
                    ResultFileCodec.Stored s = LoadCommitted(path);

                    if(Matches(s, filter))
                    {
                        yield return s;
                    }
                }
                yield break;
            }

            foreach(string day in Days(filter))
            {
                token.ThrowIfCancellationRequested();

                // 每日僅排序路徑，逐筆解析；查詢上限不會載入全部歷史資料。
                foreach(string path in RecordDirectories(day).OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    ResultFileCodec.Stored s = LoadCommitted(path);

                    if(Matches(s, filter))
                    {
                        yield return s;
                    }
                }
            }
        }

        internal IReadOnlyList<InspectionRecord> Query(int limit = 200) => Query(new Filter(), limit);

        // 報表在維護時段取得一致快照，避免同時寫入或分頁重複/遺漏。
        internal QualityStatistics.Report AnalyzeQuality(Filter filter, TimeZoneInfo timeZone, CancellationToken token = default(CancellationToken))
        {
            lock(_gate)
            {
                using(AcquireLock())
                {
                    RequireLayout();
                    RecoverPending();
                    return QualityStatistics.Analyze(Enumerate(filter, token, lockHeld: true).Select(s => s.Record), timeZone, token: token);
                }
            }
        }

        /// <summary>在結果儲存鎖內讀取完整篩選快照，供需載入外部規格的品質分析使用。</summary>
        internal IReadOnlyList<InspectionRecord> ReadQualitySnapshot(Filter filter, CancellationToken token = default(CancellationToken))
        {
            lock(_gate)
            {
                using(AcquireLock())
                {
                    RequireLayout();
                    RecoverPending();
                    List<InspectionRecord> records = new();

                    foreach(ResultFileCodec.Stored stored in Enumerate(filter, token, lockHeld: true))
                    {
                        if(records.Count == int.MaxValue)
                        {
                            throw new InvalidDataException("篩選結果超過目前品質分析可保留的記憶體索引範圍。");
                        }
                        records.Add(stored.Record);
                    }
                    return records.AsReadOnly();
                }
            }
        }

        internal IReadOnlyList<InspectionRecord> Query(Filter filter, int limit = 200, int offset = 0, CancellationToken token = default(CancellationToken))
        {
            if(limit is < 1 or > 100000)
            {
                throw new ArgumentOutOfRangeException(nameof(limit));
            }

            if(offset < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }
            return Enumerate(filter, token).Skip(offset).Take(limit).Select(s => s.Record).ToList();
        }

        internal Aggregate Count(Filter filter, CancellationToken token = default(CancellationToken))
        {
            long[] counts = new long[Enum.GetValues<InspectionStatus>().Length];

            foreach(ResultFileCodec.Stored s in Enumerate(filter, token))
            {
                counts[(int)s.Record.Status]++;
            }
            return new Aggregate(counts[(int)InspectionStatus.OK], counts[(int)InspectionStatus.NG], counts[(int)InspectionStatus.ERROR], counts[(int)InspectionStatus.TIMEOUT], counts[(int)InspectionStatus.NOT_INSPECTED]);
        }

        internal byte[]? ReadSource(Guid  requestId) => ReadBlob(requestId, false);
        internal byte[]? ReadOverlay(Guid requestId) => ReadBlob(requestId, true);

        /// <summary>依 RequestId 讀取已驗證的原始或封存影像；歷史 pruned 且確實無資料時回傳 null。</summary>
        private byte[]? ReadBlob(Guid requestId, bool overlay)
        {
            RequireLayout();
            string? path = Find(requestId);

            if(path is null)
            {
                return null;
            }
            ResultFileCodec.Stored s    = LoadCommitted(path);
            string?                name = overlay ? s.OverlayFile : s.SourceFile;

            if(name is null)
            {
                return null;
            }
            string logical = Path.Combine(path, name);

            if(IsHistoricalPruned(path, name) && !RetainedArtifact.Exists(logical))
            {
                return null;
            }
            byte[] data = overlay ? RetainedArtifact.ReadBytes(Path.Combine(path, name), s.OverlayHash) : RetainedArtifact.ReadBytes(Path.Combine(path, name), s.Record.SourceHash);

            if(ResultFileCodec.Hash(data) != (overlay ? s.OverlayHash : s.Record.SourceHash))
            {
                throw new InvalidDataException("檢測影像完整性檢查失敗。");
            }
            return data;
        }

        private static bool IsHistoricalPruned(string directory, string name) => (string?)ResultFileCodec.ReadXml(Path.Combine(directory, "Manifest.xml")).Elements("File").Single(file => string.Equals((string?)file.Attribute("name"), name, StringComparison.Ordinal)).Attribute("pruned") == "true";

        /// <summary>匯出符合條件的結果 CSV。</summary>
        internal void ExportCsv(string path, Filter? filter = null) => ExportCsv(path, filter, CancellationToken.None);

        internal void CheckHealth()
        {
            lock(_gate)
            {
                using(AcquireLock())
                {
                    RequireLayout();
                    RecoverPending();
                    VerifyCommitted();

                    // 確認目前目錄仍可寫入，不以讀取成功當作復原成功。
                    string probe = Path.Combine(PendingRoot, Guid.NewGuid().ToString("N") + ".probe");

                    try
                    {
                        WriteText(probe, Layout);
                    }
                    finally
                    {
                        if(File.Exists(probe))
                        {
                            RetryFileMutation(() => File.Delete(probe));
                        }
                    }
                }
            }
        }

        internal RetentionPreview PreviewRetention(RetentionPolicy policy, DateTimeOffset utcNow, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(policy);
            RequirePlainChain(_root);
            RequirePlain(Path.Combine(_root, "Storage.lock"), false);

            // Global lock order: MES production lease -> result gate -> Storage.lock.
            // No MES enqueue or settings change can race this eligibility decision.
            using MesAdapter.RetentionProtection? mes = MesDataRoot is { } dataRoot ? MesAdapter.AcquireRetentionProtection(dataRoot, token) : null;

            lock(_gate)
            {
                using(AcquireLock())
                {
                    return PreviewRetentionLocked(policy, utcNow, token, mes);
                }
            }
        }

        private static void RequirePlain(string path, bool directory)
        {
            FileAttributes attributes = File.GetAttributes(path);

            if((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 || (attributes & FileAttributes.Directory) != 0 != directory)
            {
                throw new InvalidDataException("不安全的重新解析點、裝置或目錄：" + path);
            }
        }

        private static void RequirePlainChain(string path)
        {
            Stack<string> chain = new();

            for(DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
            {
                chain.Push(directory.FullName);
            }

            foreach(string entry in chain)
            {
                RequirePlain(entry, true);
            }
        }

        private static string[] FlatFiles(string directory)
        {
            RequirePlainChain(directory);
            string[] entries = Directory.GetFileSystemEntries(directory);

            foreach(string entry in entries)
            {
                RequirePlain(entry, false);
            }
            return entries;
        }

        private static void EnsureNotInUse(string path)
        {
            using FileStream probe = new(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }

        private static bool RetentionProblem(Exception error) => error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or FormatException or XmlException or InvalidOperationException or SecurityException;

        /// <summary>在結果鎖定範圍內驗證日期封存、檔案完整性及 MES 保護後建立候選清單。</summary>
        private RetentionPreview PreviewRetentionLocked(RetentionPolicy policy, DateTimeOffset utcNow, CancellationToken token, MesAdapter.RetentionProtection? mes, bool forArchive = false)
        {
            RequirePlainChain(_root);
            RequirePlainChain(IndexRoot);
            RequirePlainChain(PendingRoot);
            RequirePlainChain(RecoveryRoot);
            RequirePlain(Path.Combine(_root, "Layout.txt"), false);
            RequireLayout();
            List<RetentionItem> items = new();
            (DateTimeOffset? okBefore, DateTimeOffset? ngBefore) = policy.Cutoffs(utcNow);
            IReadOnlySet<Guid> protectedIds = policy.ProtectedRequests;
            string Rel(string         path)                => Path.GetRelativePath(_root, path).Replace('\\', '/');
            void   ProtectPath(string path, string reason) => items.Add(new RetentionItem(Rel(path), null, null, null, "", "", 0, false, reason, ""));

            // 預覽純讀取：不觸發 Recovery、不移動或清除資料。
            bool transactionPending = false;

            foreach(string path in Directory.EnumerateFileSystemEntries(PendingRoot).Order(StringComparer.Ordinal))
            {
                transactionPending = true;
                ProtectPath(path, "未完成交易／暫存，禁止清除");
            }

            foreach(string path in Directory.EnumerateFileSystemEntries(RecoveryRoot).Order(StringComparer.Ordinal))
            {
                if(Path.GetFileName(path).StartsWith(PurgedPrefix, StringComparison.Ordinal) || Path.GetFileName(path).StartsWith(RetainedArtifact.StagePrefix, StringComparison.Ordinal))
                {
                    transactionPending = true;
                }
                ProtectPath(path, "復原證據／已開始交易，禁止由保留政策清除");
            }

            IEnumerable<string> Children(string directory, int width, int min, int max)
            {
                foreach(string path in Directory.EnumerateFileSystemEntries(directory).Order(StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(path);

                    if(directory == _root && name is "_index" or "_pending" or "_recovery" or "Layout.txt" or "Storage.lock")
                    {
                        continue;
                    }

                    if(name.Length != width || !int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < min || n > max)
                    {
                        ProtectPath(path, "未知資料路徑，禁止清除");
                        continue;
                    }

                    try
                    {
                        RequirePlain(path, true);
                    }
                    catch(Exception error) when(RetentionProblem(error))
                    {
                        ProtectPath(path, "不安全資料路徑：" + error.Message);
                        continue;
                    }
                    yield return path;
                }
            }

            foreach(string year in Children(_root, 4, 1, 9999))
            {
                foreach(string month in Children(year, 2, 1, 12))
                {
                    foreach(string day in Children(month, 2, 1, DateTime.DaysInMonth(int.Parse(Path.GetFileName(year), CultureInfo.InvariantCulture), int.Parse(Path.GetFileName(month), CultureInfo.InvariantCulture))))
                    {
                        token.ThrowIfCancellationRequested();
                        _ = DayIsSealed(day);
                        int          start    = items.Count;
                        bool         blocked  = false;
                        List<string> verified = new();

                        foreach(string entry in Directory.EnumerateFileSystemEntries(day).Order(StringComparer.Ordinal))
                        {
                            string name = Path.GetFileName(entry);

                            if(name is DaySealName or "Inspection.csv" or "Measurements.csv" or "Inspection.csv.retained.zip" or "Measurements.csv.retained.zip")
                            {
                                try
                                {
                                    RequirePlain(entry, false);
                                    EnsureNotInUse(entry);
                                }
                                catch(Exception error) when(RetentionProblem(error))
                                {
                                    blocked = true;
                                    ProtectPath(entry, "日 CSV 無法安全使用：" + error.Message);
                                }
                                continue;
                            }

                            if(!Enum.TryParse<InspectionStatus>(name, out InspectionStatus status) || !Enum.IsDefined(status) || status.ToString() != name)
                            {
                                blocked = true;
                                ProtectPath(entry, "未知日資料，禁止清除");
                                continue;
                            }

                            try
                            {
                                RequirePlain(entry, true);
                            }
                            catch(Exception error) when(RetentionProblem(error))
                            {
                                blocked = true;
                                ProtectPath(entry, "不安全狀態目錄：" + error.Message);
                                continue;
                            }

                            foreach(string record in Directory.EnumerateFileSystemEntries(entry).Order(StringComparer.Ordinal))
                            {
                                token.ThrowIfCancellationRequested();
                                Guid? id = null;

                                try
                                {
                                    id = IdFromDirectory(record);
                                    string[] files = FlatFiles(record);
                                    string   index = IndexPath(id.Value);
                                    RequirePlainChain(Path.GetDirectoryName(index)!);
                                    RequirePlain(index, false);

                                    foreach(string file in files)
                                    {
                                        EnsureNotInUse(file);
                                    }
                                    EnsureNotInUse(index);
                                    InspectionRecord r = LoadCommitted(record, verifyAll: true).Record;

                                    if(r.RequestId != id || r.Status != status)
                                    {
                                        throw new InvalidDataException("紀錄識別或狀態不符。");
                                    }
                                    verified.Add(record);
                                    DateTimeOffset? cutoff = status == InspectionStatus.OK                                             ? okBefore : status == InspectionStatus.NG             ? ngBefore : forArchive                                                                                                                                                                                                                                               ? okBefore : null;
                                    string          reason = !forArchive && status is not (InspectionStatus.OK or InspectionStatus.NG) ? "異常／未檢測紀錄，永久保留" : protectedIds.Contains(r.RequestId) ? "使用者指定保護" : !forArchive && (files.Any(f => f.EndsWith(RetainedArtifact.Suffix, StringComparison.Ordinal)) || ResultFileCodec.ReadXml(Path.Combine(record, "Manifest.xml")).Elements("File").Any(f => (string?)f.Attribute("pruned") == "true") || DayIsSealed(day)) ? "個別資料已封存，禁止整筆清除" : cutoff is null ? "此狀態已停用清除" : r.Timestamp >= cutoff.Value ? "未達保留期限" : mes?.ProtectionReason(r) ?? "符合清除期限";
                                    items.Add(new RetentionItem(Rel(record), id, r.Timestamp, status, r.Serial, r.Lot, files.Sum(f => new FileInfo(f).Length), reason == "符合清除期限", reason, ResultFileCodec.HashFile(Path.Combine(record, "Manifest.xml"))));
                                }
                                catch(Exception error) when(RetentionProblem(error))
                                {
                                    blocked = true;
                                    items.Add(new RetentionItem(Rel(record), id, null, status, "", "", 0, false, "異常／鎖定，禁止清除：" + error.Message, ""));
                                }
                            }
                        }

                        if(!blocked && items.Skip(start).Any(x => x.Eligible))
                        {
                            try
                            {
                                VerifyDayCsv(day, verified);
                            }
                            catch(Exception error) when(RetentionProblem(error))
                            {
                                blocked = true;
                                ProtectPath(day, "日 CSV 不一致，禁止清除：" + error.Message);
                            }
                        }

                        if(blocked || transactionPending)
                        {
                            for(int i = start; i < items.Count; i++)
                            {
                                if(items[i].Eligible)
                                {
                                    items[i] = items[i] with { Eligible = false, Reason = transactionPending ? "尚有未完成交易，禁止清除" : "同日資料異常／鎖定，禁止清除" };
                                }
                            }
                        }
                    }
                }
            }
            return new RetentionPreview(_root, policy, utcNow, items.AsReadOnly(), FreeBytes);
        }

        private static void VerifyDayCsv(string day, IEnumerable<string> records)
        {
            foreach(string name in new[] { "Inspection.csv", "Measurements.csv" })
            {
                Dictionary<string, int> expected = new(StringComparer.Ordinal);

                foreach(string record in records)
                {
                    foreach(string row in ReadCsvRows(Path.Combine(record, name), false, name))
                    {
                        expected[row] = expected.GetValueOrDefault(row) + 1;
                    }
                }

                foreach(string row in ReadCsvRows(Path.Combine(day, name), true, name))
                {
                    if(!expected.TryGetValue(row, out int count))
                    {
                        throw new InvalidDataException("日 CSV 多出或重複紀錄。");
                    }

                    if(count == 1)
                    {
                        expected.Remove(row);
                    }
                    else
                    {
                        expected[row] = count - 1;
                    }
                }

                if(expected.Count != 0)
                {
                    throw new InvalidDataException("日 CSV 缺少紀錄。");
                }
            }
        }

        /// <summary>以目前 UTC 重新核對預覽並逐筆稽核已提交的整筆結果清除。</summary>
        internal PurgeReport ApplyRetention(RetentionPreview preview, Func<bool> authorized, bool confirmed, Action<string, string, string> audit, DateTimeOffset? applyAsOf = null)
        {
            ArgumentNullException.ThrowIfNull(preview);
            ArgumentNullException.ThrowIfNull(authorized);
            ArgumentNullException.ThrowIfNull(audit);

            if(!confirmed || !authorized())
            {
                throw new UnauthorizedAccessException("清除需工程／管理權限及使用者確認。");
            }

            if(preview.Root != _root)
            {
                throw new InvalidOperationException("預覽屬於其他資料目錄。");
            }
            RequirePlainChain(_root);
            RequirePlain(Path.Combine(_root, "Storage.lock"), false);
            using MesAdapter.RetentionProtection? mes = MesDataRoot is { } dataRoot ? MesAdapter.AcquireRetentionProtection(dataRoot) : null;

            lock(_gate)
            {
                using(AcquireLock())
                {
                    DateTimeOffset now = applyAsOf ?? DateTimeOffset.UtcNow;

                    if(now.UtcDateTime.Date != preview.AsOf.UtcDateTime.Date)
                    {
                        throw new InvalidOperationException("目前 UTC 日期已變更，請重新預覽及確認。");
                    }
                    RetentionPreview current = PreviewRetentionLocked(preview.Policy, now, default(CancellationToken), mes);

                    if(!preview.Items.SequenceEqual(current.Items))
                    {
                        throw new InvalidOperationException("資料或保護狀態已改變，請重新預覽及確認。");
                    }
                    long ok = 0, ng = 0, bytes = 0;
                    string? failure = null;

                    try
                    {
                        audit("RetentionPurge", $"OK={current.OkRecords};NG={current.NgRecords};UTC={current.AsOf:O}", "Confirmed");

                        foreach(RetentionItem item in current.Items.Where(x => x.Eligible))
                        {
                            if(!authorized())
                            {
                                throw new UnauthorizedAccessException("清除權限已失效；未開始的紀錄保留。");
                            }
                            Guid   id     = item.RequestId!.Value;
                            string source = ResolveRecord(item.RelativePath, id);
                            RequireMutableDay(Path.GetDirectoryName(Path.GetDirectoryName(source)!)!);
                            string holding = Path.Combine(RecoveryRoot, PurgedPrefix + id.ToString("N"));

                            foreach(string file in FlatFiles(source))
                            {
                                EnsureNotInUse(file);
                            }
                            RequirePlainChain(RecoveryRoot);

                            if(ResultFileCodec.HashFile(Path.Combine(source, "Manifest.xml")) != item.ManifestHash)
                            {
                                throw new InvalidDataException("清除前紀錄已變更。");
                            }
                            _ = LoadCommitted(source, verifyAll: true);
                            string target = $"{item.RelativePath};RequestId={id:N};Bytes={item.Bytes};ManifestSHA256={item.ManifestHash}";
                            audit("RetentionPurgeRecord", target, "Requested");
                            MoveDirectoryAtomic(source, holding);
                            CompletePurge(holding);

                            if(item.Status == InspectionStatus.OK)
                            {
                                ok++;
                            }
                            else
                            {
                                ng++;
                            }
                            bytes = checked(bytes + item.Bytes);
                            audit("RetentionPurgeRecord", target, "Deleted");
                        }
                    }
                    catch(Exception ex) when(ex is not OutOfMemoryException)
                    {
                        failure = $"{ex.GetType().Name}: {ex.Message}";
                    }

                    string summary = $"OK={ok};NG={ng};Bytes={bytes};UTC={current.AsOf:O}";

                    try
                    {
                        audit("RetentionPurge", summary, failure is null ? "Success" : "Failed: " + failure);
                    }
                    catch(Exception ex) when(ex is not OutOfMemoryException)
                    {
                        failure = (failure is null ? "" : failure + "；") + "正式稽核回報失敗：" + ex.Message;
                    }
                    return new PurgeReport(ok, ng, bytes, failure);
                }
            }
        }

        private void CompletePurge(string holding)
        {
            string name = Path.GetFileName(holding);

            if(!name.StartsWith(PurgedPrefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[PurgedPrefix.Length..], "N", out Guid id) || id == Guid.Empty)
            {
                throw new InvalidDataException("清除暫存識別無效。");
            }
            string[] files = FlatFiles(holding);
            string   index = IndexPath(id);
            RequirePlainChain(Path.GetDirectoryName(index)!);
            RequirePlain(index, false);
            string entry      = ReadText(index);
            bool   tombstoned = entry.StartsWith(TombstonePrefix, StringComparison.Ordinal);
            string relative   = tombstoned ? entry[TombstonePrefix.Length..] : entry;
            string source     = ResolveRecord(relative, id);
            string status     = Path.GetFileName(Path.GetDirectoryName(source)!);
            string day        = Path.GetDirectoryName(Path.GetDirectoryName(source)!)!;
            RequirePlainChain(day);
            RequireMutableDay(day);

            if(files.Any(f => f.EndsWith(RetainedArtifact.Suffix, StringComparison.Ordinal)))
            {
                throw new InvalidDataException("已封存資料不可執行整筆清除復原。");
            }
            string manifestPath = Path.Combine(holding, "Manifest.xml");

            if(File.Exists(manifestPath) && ResultFileCodec.ReadXml(manifestPath).Elements("File").Any(f => (string?)f.Attribute("pruned") == "true"))
            {
                throw new InvalidDataException("歷史已修剪資料不可執行整筆清除復原。");
            }

            if(status is not ("OK" or "NG") || Directory.Exists(source))
            {
                throw new InvalidDataException("清除復原來源與索引不一致。");
            }

            if(!tombstoned)
            {
                InspectionRecord r = Load(holding, verifyAll: true).Record;

                if(r.RequestId != id || Relative(r) != relative)
                {
                    throw new InvalidDataException("清除復原紀錄識別不符。");
                }
                string temporary = index + "." + Guid.NewGuid().ToString("N") + ".tmp";

                try
                {
                    WriteText(temporary, TombstonePrefix + relative);
                    RetryFileMutation(() => File.Move(temporary, index, overwrite: true));
                }
                finally
                {
                    if(File.Exists(temporary))
                    {
                        RetryFileMutation(() => File.Delete(temporary));
                    }
                }
            }
            List<string> interruptedProjections = new();

            foreach(string path in Directory.EnumerateFileSystemEntries(day))
            {
                string part = Path.GetFileName(path);

                if(part is "Inspection.csv" or "Measurements.csv")
                {
                    RequirePlain(path, false);
                }
                else if(IsProjectionTemporary(part))
                {
                    // 上次重建 CSV 若程序中斷，未發布的投影暫存不屬正式結果。
                    RequirePlain(path, false);
                    interruptedProjections.Add(path);
                }
                else
                {
                    if(!Enum.TryParse<InspectionStatus>(part, out InspectionStatus s) || !Enum.IsDefined(s) || s.ToString() != part)
                    {
                        throw new InvalidDataException("日資料存在未識別路徑。");
                    }
                    RequirePlain(path, true);

                    foreach(string record in Directory.EnumerateFileSystemEntries(path))
                    {
                        _ = FlatFiles(record);
                    }
                }
            }
            RebuildDay(day);

            foreach(string temporary in interruptedProjections)
            {
                RequirePlain(temporary, false);
                EnsureNotInUse(temporary);
                RetryFileMutation(() => File.Delete(temporary));
            }

            // tombstone 已持久化；逐個普通檔案清除，不使用遞迴刪除。
            foreach(string file in files)
            {
                RequirePlain(file, false);
                EnsureNotInUse(file);
                RetryFileMutation(() => File.Delete(file));
            }
            RequirePlainChain(holding);
            RetryFileMutation(() => Directory.Delete(holding));
        }

        private static bool IsProjectionTemporary(string name)
        {
            foreach(string prefix in new[] { "Inspection.csv.", "Measurements.csv." })
            {
                if(name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(".tmp", StringComparison.Ordinal) && Guid.TryParseExact(name[prefix.Length..^4], "N", out Guid _))
                {
                    return true;
                }
            }
            return false;
        }

        private void VerifyCommitted()
        {
            long records = 0, indexes = 0;

            foreach(string day in Days(new Filter()))
            {
                _ = DayIsSealed(day);
                Dictionary<string, Dictionary<string, int>> expected = new(StringComparer.Ordinal) { ["Inspection.csv"] = new Dictionary<string, int>(StringComparer.Ordinal), ["Measurements.csv"] = new Dictionary<string, int>(StringComparer.Ordinal) };

                foreach(string path in RecordDirectories(day))
                {
                    ResultFileCodec.Stored s = LoadCommitted(path, verifyAll: true);

                    if(IdFromDirectory(path) != s.Record.RequestId)
                    {
                        throw new InvalidDataException("RequestId 不一致。");
                    }
                    records++;

                    foreach(KeyValuePair<string, Dictionary<string, int>> pair in expected)
                    {
                        foreach(string row in ReadCsvRows(Path.Combine(path, pair.Key), false, pair.Key))
                        {
                            pair.Value[row] = pair.Value.GetValueOrDefault(row) + 1;
                        }
                    }
                }

                if(!RecordDirectories(day).Any() && !expected.Keys.Any(name => RetainedArtifact.Exists(Path.Combine(day, name))))
                {
                    continue;
                }

                foreach(KeyValuePair<string, Dictionary<string, int>> pair in expected)
                {
                    foreach(string row in ReadCsvRows(Path.Combine(day, pair.Key), true, pair.Key))
                    {
                        if(!pair.Value.TryGetValue(row, out int count) || count == 0)
                        {
                            throw new InvalidDataException($"日 CSV 重複或損壞：{day}/{pair.Key}");
                        }

                        if(count == 1)
                        {
                            pair.Value.Remove(row);
                        }
                        else
                        {
                            pair.Value[row] = count - 1;
                        }
                    }

                    if(pair.Value.Count != 0)
                    {
                        throw new InvalidDataException($"日 CSV 缺少紀錄：{day}/{pair.Key}");
                    }
                }
            }

            foreach(string index in Directory.EnumerateFiles(IndexRoot, "*.txt", System.IO.SearchOption.AllDirectories))
            {
                Guid   id     = Guid.ParseExact(Path.GetFileNameWithoutExtension(index), "N");
                string text   = ReadText(index);
                bool   purged = text.StartsWith(TombstonePrefix, StringComparison.Ordinal);
                string path   = ResolveRecord(purged ? text[TombstonePrefix.Length..] : text, id);

                if(!string.Equals(index, IndexPath(id), StringComparison.OrdinalIgnoreCase) || (purged ? Directory.Exists(path) : !Directory.Exists(path)) || (purged && Path.GetFileName(Path.GetDirectoryName(path)!) is not ("OK" or "NG")))
                {
                    throw new InvalidDataException("RequestId 索引損壞。");
                }

                if(!purged)
                {
                    indexes++;
                }
            }

            if(records != indexes)
            {
                throw new InvalidDataException("RequestId 索引數量不一致。");
            }
        }

        private static IEnumerable<string> ReadCsvRows(string path, bool header, string name)
        {
            using RetainedArtifact.Reader retained = new(path);

            if(retained.StorageState != RetainedArtifact.State.Hot)
            {
                if(!retained.ArchiveHasCompleteTail)
                {
                    throw new InvalidDataException("封存 CSV 尾端不完整。");
                }
            }
            else
            {
                using Stream stream = retained.Open();

                if(stream.Length > 0)
                {
                    if(stream.Length < 2)
                    {
                        throw new InvalidDataException("CSV 尾端不完整。");
                    }
                    stream.Seek(-2, SeekOrigin.End);

                    if(stream.ReadByte() != '\r' || stream.ReadByte() != '\n')
                    {
                        throw new InvalidDataException("CSV 尾端缺少完整換行。");
                    }
                }
            }
            using Stream          input  = retained.Open();
            using TextFieldParser parser = new(input, ResultFileCodec.Utf8) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
            parser.SetDelimiters(",");
            string[] expected = (name == "Inspection.csv" ? ResultFileCodec.InspectionHeader : ResultFileCodec.MeasurementHeader).Split(',');
            int      columns  = expected.Length;

            if(header)
            {
                string[] actual = parser.ReadFields() ?? throw new InvalidDataException("CSV 缺少標題。");

                if(!actual.SequenceEqual(expected, StringComparer.Ordinal))
                {
                    throw new InvalidDataException("CSV 標題無效。");
                }
            }

            while(!parser.EndOfData)
            {
                string[] fields = parser.ReadFields() ?? throw new InvalidDataException("CSV 不完整。");

                if(fields.Length != columns)
                {
                    throw new InvalidDataException("CSV 欄位數量無效。");
                }

                // 長度前綴避免欄位內容中的分隔符造成比較碰撞。
                yield return ResultFileCodec.Hash(ResultFileCodec.Utf8.GetBytes(string.Concat(fields.Select(f => f.Length.ToString(CultureInfo.InvariantCulture) + ":" + f))));
            }
        }

        /// <summary>核對管理員授權與 Results 版面後建立不可覆寫的完整 ZIP 備份。</summary>
        internal void Backup(string destinationPath, Func<bool> authorized)
        {
            ArgumentNullException.ThrowIfNull(authorized);

            if(!authorized())
            {
                throw new UnauthorizedAccessException("檢測資料備份僅限管理員。");
            }
            string destination = StorageMaintenanceSettings.FullPathWithoutShortNames(destinationPath);
            _ = StorageMaintenanceSettings.FullPathWithoutShortNames(_root);

            if(!string.Equals(Path.GetExtension(destination), ".zip", StringComparison.OrdinalIgnoreCase) || File.Exists(destination))
            {
                throw new IOException("請選擇尚不存在的 .zip 備份檔。");
            }

            if(IsWithin(destination, _root))
            {
                throw new IOException("備份檔必須位於檢測資料目錄之外。");
            }

            lock(_gate)
            {
                using IDisposable rootPin = LogRetentionFiles.PinDirectory(_root);
                using(AcquireLock())
                {
                    ResultArchive.ValidateSourceTree(_root);
                    RequireLayout();
                    RecoverPending();
                    VerifyCommitted();
                    ResultArchive.Create(_root, destination, authorized);
                }
            }
        }

        /// <summary>經管理員授權後將 Results ZIP 還原至通過祖先檢查的新目錄。</summary>
        internal static void Restore(string archivePath, string destinationDirectory, Func<bool> authorized, long maximumBytes = ZipRestoreLimits.DefaultMaximumBytes, Func<string, long?>? freeBytes = null)
        {
            ArgumentNullException.ThrowIfNull(authorized);

            if(!authorized())
            {
                throw new UnauthorizedAccessException("檢測資料還原僅限管理員。");
            }
            string archive      = StorageMaintenanceSettings.FullPathWithoutShortNames(archivePath);
            string destination = Path.TrimEndingDirectorySeparator(StorageMaintenanceSettings.FullPathWithoutShortNames(destinationDirectory));

            if(Directory.Exists(destination) || File.Exists(destination))
            {
                throw new IOException("還原目的地必須為尚不存在的目錄。");
            }
            ResultArchive.Restore(archive, destination, authorized, maximumBytes, freeBytes);
        }

        /// <summary>以完整路徑分隔符判定目標是否等於或位於指定根目錄內。</summary>
        private static bool IsWithin(string path, string parent) => string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(parent), StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        internal sealed record Filter(DateTimeOffset? FromInclusive = null, DateTimeOffset? ToExclusive = null, Guid? RecipeId = null, int? RecipeVersion = null, string? Serial = null, string? Lot = null, InspectionStatus? Status = null, Guid? RequestId = null, string? CameraId = null);

        internal sealed record Aggregate(long OK, long NG, long ERROR, long TIMEOUT, long NOT_INSPECTED)
        {
            internal long    Total { get => OK + NG + ERROR + TIMEOUT + NOT_INSPECTED; }
            internal double? Yield { get => OK + NG == 0 ? null : (double)OK / (OK + NG); }
        }

        /// <summary>記錄整筆清除已完成數量、位元組及可能的中斷原因。</summary>
        internal sealed record PurgeReport(long OkRecords, long NgRecords, long Bytes, string? Failure = null);

        internal sealed record RetentionItem(string RelativePath, Guid? RequestId, DateTimeOffset? Timestamp, InspectionStatus? Status, string Serial, string Lot, long Bytes, bool Eligible, string Reason, string ManifestHash);

        internal sealed record RetentionPreview(string Root, RetentionPolicy Policy, DateTimeOffset AsOf, IReadOnlyList<RetentionItem> Items, long? FreeBytes)
        {
            internal long OkRecords      { get => Items.LongCount(x => x.Eligible && x.Status == InspectionStatus.OK); }
            internal long NgRecords      { get => Items.LongCount(x => x.Eligible && x.Status == InspectionStatus.NG); }
            internal long Bytes          { get => Items.Where(x => x.Eligible).Sum(x => x.Bytes); }
            internal long ProtectedCount { get => Items.LongCount(x => !x.Eligible); }
        }
    }
}
