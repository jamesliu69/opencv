using System.Globalization;
using System.Security;
using System.Xml;
using System.Xml.Linq;
using VisionPro.Security;

namespace VisionPro;

/// <summary>列出一筆過期 OK/NG 紀錄中計畫標記為 pruned 的影像檔案。</summary>
internal sealed record ImageRetentionFile(string Name, long Length, DateTime LastWriteTimeUtc);

/// <summary>保存受保留期限影響的結果識別、UTC 時間及影像檔案快照。</summary>
internal sealed record ImageRetentionRecord(string RelativeDirectory, Guid RequestId,
    InspectionStatus Status, DateTimeOffset Timestamp, IReadOnlyList<ImageRetentionFile> Images);

/// <summary>依檢測日期彙總預覽中的紀錄數及影像位元組。</summary>
internal sealed record ImageRetentionDay(DateOnly UtcDate, int RecordCount, long ImageBytes);

/// <summary>保存影像保留清理的資料根、政策、計畫項目及不適用原因。</summary>
internal sealed record ImageRetentionPlan(DateTimeOffset PlannedAtUtc, string DataRoot,
    RetentionPolicy Policy, IReadOnlyList<ImageRetentionRecord> Records,
    IReadOnlyList<ImageRetentionDay> Days, IReadOnlyList<string> Notes);

/// <summary>回報每筆檢測紀錄標記、影像刪除數與略過原因。</summary>
internal sealed record ImageRetentionRecordResult(Guid RequestId, InspectionStatus Status,
    int ImagesMarked, int ImagesDeleted, long DeletedBytes, IReadOnlyList<string> Skipped, string Reason);

/// <summary>回報影像清理實際刪除數、位元組數及逐筆結果。</summary>
internal sealed record ImageRetentionApplyReport(int RecordsMarked, int ImagesDeleted,
    long DeletedBytes, int SkippedCount, IReadOnlyList<ImageRetentionRecordResult> Results);

/// <summary>依檢測紀錄 UTC 時間預覽及安全清理到期 OK/NG 影像，不刪除任何檢測文字紀錄。</summary>
internal static class ResultImageRetention
{
    /// <summary>與正式結果 Repository 相同的共享鎖等待期限。</summary>
    private static readonly TimeSpan StorageLockTimeout = TimeSpan.FromSeconds(5);

    /// <summary>保存結果完整性重驗所需的已解碼紀錄、Manifest 項目與裁切標記。</summary>
    private sealed record LoadedRecord(ResultFileCodec.Stored Stored, XElement Manifest,
        Dictionary<string, XElement> Files, HashSet<string> Pruned);

    /// <summary>依狀態與 UTC 時間建立唯讀逐日影像清理計畫。</summary>
    internal static ImageRetentionPlan Plan(string dataRoot, RetentionPolicy policy,
        DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ValidatePolicy(policy);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
        string resultsRoot = Path.Combine(root, "Results");
        DateTimeOffset now = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var records = new List<ImageRetentionRecord>();
        var notes = new List<string>
        {
            "只清理 UTC 時間已到期的 OK/NG 來源影像與疊圖；ERROR、TIMEOUT、NOT_INSPECTED 影像永久保留。",
            "Record.xml、每筆 Inspection.csv/Measurements.csv、Manifest.xml 及每日 CSV 投影均受保留或一致性契約保護，不刪除。",
            "Results\\_pending、Results\\_recovery、索引及 Recovery 不納入影像掃描。"
        };
        if (!Directory.Exists(resultsRoot)) return new(now, root, policy, records, [], notes);
        if (IsReparsePoint(resultsRoot))
        {
            notes.Add("Results 是 reparse point，已略過其子樹。");
            return new(now, root, policy, records, [], notes);
        }

        foreach (string yearPath in ChildDirectories(resultsRoot, notes))
        {
            string year = Path.GetFileName(yearPath);
            if (!IsNumericPart(year, 4) || IsReparsePoint(yearPath)) continue;
            foreach (string monthPath in ChildDirectories(yearPath, notes))
            {
                string month = Path.GetFileName(monthPath);
                if (!IsNumericPart(month, 2) || IsReparsePoint(monthPath)) continue;
                foreach (string dayPath in ChildDirectories(monthPath, notes))
                {
                    string day = Path.GetFileName(dayPath);
                    if (!TryParseUtcDate(year, month, day, out DateTime partitionDate) ||
                        IsReparsePoint(dayPath)) continue;
                    foreach (string statusPath in ChildDirectories(dayPath, notes))
                    {
                        string statusName = Path.GetFileName(statusPath);
                        if (!TryParseEligibleStatus(statusName, out InspectionStatus status) ||
                            IsReparsePoint(statusPath)) continue;
                        foreach (string recordPath in ChildDirectories(statusPath, notes))
                        {
                            if (IsReparsePoint(recordPath) ||
                                !TryParseRecordFolder(Path.GetFileName(recordPath), out DateTime folderTimestamp, out Guid folderId))
                                continue;
                            string relative = ToArchivePath(Path.GetRelativePath(resultsRoot, recordPath));
                            try
                            {
                                LoadedRecord loaded = LoadRecord(resultsRoot, recordPath, verifyAll: false);
                                InspectionRecord record = loaded.Stored.Record;
                                if (record.RequestId != folderId || record.Status != status ||
                                    record.Timestamp.UtcDateTime.Date != partitionDate.Date ||
                                    record.Timestamp.UtcDateTime.Ticks != folderTimestamp.Ticks)
                                    throw new InvalidDataException("結果路徑與 Record.xml 的日期、狀態或 RequestId 不一致。");
                                int retentionDays = RetentionDays(policy, status);
                                if (!IsExpired(record.Timestamp, retentionDays, now)) continue;
                                var images = ListActiveImages(loaded, recordPath, requireExists: true);
                                if (images.Count == 0) continue;
                                records.Add(new(relative, record.RequestId, record.Status,
                                    record.Timestamp.ToUniversalTime(), images));
                            }
                            catch (Exception ex) when (IsFileAccessFailure(ex) || ex is InvalidDataException or
                                XmlException or ArgumentException or FormatException or OverflowException)
                            {
                                notes.Add($"預覽略過無法讀取或不一致的結果紀錄 {relative}：{ex.Message}");
                            }
                        }
                    }
                }
            }
        }

        ImageRetentionDay[] days = records
            .GroupBy(record => DateOnly.FromDateTime(record.Timestamp.UtcDateTime))
            .OrderBy(group => group.Key)
            .Select(group => new ImageRetentionDay(group.Key, group.Count(),
                group.Sum(record => record.Images.Sum(image => image.Length))))
            .ToArray();
        return new(now, root, policy, records, days, notes);
    }

    /// <summary>僅 Administrator 可套用影像計畫，先標記 Manifest 再鎖定並刪除每張影像。</summary>
    internal static ImageRetentionApplyReport Apply(ImageRetentionPlan plan, SecurityRole role)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(plan.Policy);
        if (role != SecurityRole.Administrator)
            throw new UnauthorizedAccessException("只有 Administrator 可執行影像保留清理。");
        ValidatePolicy(plan.Policy);

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.DataRoot));
        string resultsRoot = Path.Combine(root, "Results");
        string lockPath = Path.Combine(resultsRoot, "Storage.lock");
        var results = new List<ImageRetentionRecordResult>();
        if (!File.Exists(lockPath))
        {
            string reason = "缺少 Results\\Storage.lock，整個影像清理計畫已拒絕。";
            foreach (ImageRetentionRecord item in plan.Records)
                results.Add(new(item.RequestId, item.Status, 0, 0, 0, [reason],
                    "無法取得檢測資料鎖，保留影像。"));
        }
        else
        {
            foreach (ImageRetentionRecord item in plan.Records)
            {
                try
                {
                    using FileStream storageLock = AcquireStorageLock(lockPath);
                    results.Add(ApplyRecord(resultsRoot, item, plan));
                }
                catch (Exception ex) when (IsFileAccessFailure(ex) || ex is TimeoutException)
                {
                    string reason = ex is TimeoutException
                        ? "5 秒內無法取得 Results\\Storage.lock，該筆影像保留。"
                        : "無法取得 Results\\Storage.lock，該筆影像保留。";
                    results.Add(new(item.RequestId, item.Status, 0, 0, 0, [ex.Message], reason));
                }
            }
        }

        int marked = results.Sum(result => result.ImagesMarked);
        int deleted = results.Sum(result => result.ImagesDeleted);
        long bytes = results.Sum(result => result.DeletedBytes);
        int skipped = results.Sum(result => result.Skipped.Count);
        try
        {
            AppLog.For("Application", nameof(ResultImageRetention), "IMAGE_RETENTION")
                .Information("影像保留清理完成：類別={Category}，標記影像數={Marked}，清除影像數={Deleted}，位元組={Bytes}，跳過筆數={Skipped}",
                    "OK/NG 影像", marked, deleted, bytes, skipped);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceError("VisionPro image-retention log failure: {0}", ex);
        }
        return new(marked, deleted, bytes, skipped, results);
    }

    /// <summary>以正式 Repository 相同的獨占檔案鎖策略等待最多五秒。</summary>
    private static FileStream AcquireStorageLock(string lockPath)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            {
                if (timer.Elapsed >= StorageLockTimeout)
                    throw new TimeoutException("等待 Results\\Storage.lock 超過 5 秒。", ex);
                Thread.Sleep(20);
            }
        }
    }

    /// <summary>驗證單筆結果完整性、更新影像 pruned 標記，並回報其逐檔刪除狀況。</summary>
    private static ImageRetentionRecordResult ApplyRecord(string resultsRoot, ImageRetentionRecord item,
        ImageRetentionPlan plan)
    {
        string recordPath;
        try
        {
            recordPath = Path.GetFullPath(Path.Combine(resultsRoot,
                item.RelativeDirectory.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsWithinDirectory(resultsRoot, recordPath) || !Directory.Exists(recordPath))
                throw new InvalidDataException("計畫路徑超出 Results 或結果目錄已不存在。");
            EnsureNoReparsePoints(recordPath);
            LoadedRecord loaded = LoadRecord(resultsRoot, recordPath, verifyAll: true);
            InspectionRecord record = loaded.Stored.Record;
            if (record.RequestId != item.RequestId || record.Status != item.Status ||
                record.Timestamp.ToUniversalTime() != item.Timestamp.ToUniversalTime() ||
                record.Status is not (InspectionStatus.OK or InspectionStatus.NG) ||
                !IsExpired(record.Timestamp, RetentionDays(plan.Policy, record.Status), plan.PlannedAtUtc))
                throw new InvalidDataException("檢測紀錄識別、狀態或保留期限與計畫不一致。");

            List<ImageRetentionFile> currentImages = ListActiveImages(loaded, recordPath, requireExists: true);
            if (currentImages.Count != item.Images.Count ||
                currentImages.Any(current => !item.Images.Any(planned =>
                    planned.Name == current.Name && planned.Length == current.Length &&
                    planned.LastWriteTimeUtc == current.LastWriteTimeUtc)))
                throw new IOException("影像清單、大小或最後寫入時間與計畫時不同。");

            DateTimeOffset prunedAt = DateTimeOffset.UtcNow;
            foreach (ImageRetentionFile image in currentImages)
            {
                XElement element = loaded.Files[image.Name];
                element.SetAttributeValue("pruned", "true");
                element.SetAttributeValue("prunedAt", prunedAt.ToString("O", CultureInfo.InvariantCulture));
            }
            WriteManifestAtomic(Path.Combine(recordPath, "Manifest.xml"), loaded.Manifest);

            int deleted = 0;
            long bytes = 0;
            var skipped = new List<string>();
            foreach (ImageRetentionFile image in currentImages)
            {
                string path = Path.Combine(recordPath, image.Name);
                try
                {
                    if (!File.Exists(path)) continue;
                    if (IsReparsePoint(path))
                    {
                        skipped.Add($"{image.Name}：reparse point，保留檔案。");
                        continue;
                    }
                    using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        if (held.Length != image.Length || File.GetLastWriteTimeUtc(path) != image.LastWriteTimeUtc)
                        {
                            skipped.Add($"{image.Name}：大小或最後寫入時間已變更。");
                            continue;
                        }
                    }
                    var confirmed = new FileInfo(path);
                    if (!confirmed.Exists || confirmed.Length != image.Length ||
                        confirmed.LastWriteTimeUtc != image.LastWriteTimeUtc)
                    {
                        skipped.Add($"{image.Name}：刪除前大小或最後寫入時間已變更。");
                        continue;
                    }
                    File.Delete(path);
                    deleted++;
                    bytes = checked(bytes + image.Length);
                }
                catch (Exception ex) when (IsFileAccessFailure(ex))
                {
                    skipped.Add($"{image.Name}：檔案被鎖定或無法刪除，已保留：{ex.Message}");
                }
            }

            _ = LoadRecord(resultsRoot, recordPath, verifyAll: true);
            return new(item.RequestId, item.Status, currentImages.Count, deleted, bytes, skipped,
                $"Manifest 已標記 {currentImages.Count} 個影像項目為 pruned。");
        }
        catch (Exception ex) when (IsFileAccessFailure(ex) || ex is InvalidDataException or XmlException or
            ArgumentException or FormatException or OverflowException or NotSupportedException)
        {
            return new(item.RequestId, item.Status, 0, 0, 0, [ex.Message],
                "紀錄驗證或計畫重驗失敗，未刪除其影像。");
        }
    }

    /// <summary>以 ResultFileCodec 解碼 Record.xml，並模擬 verifyAll 的清單、雜湊與 CSV 驗證。</summary>
    private static LoadedRecord LoadRecord(string resultsRoot, string directory, bool verifyAll)
    {
        XElement manifest = ResultFileCodec.ReadXml(Path.Combine(directory, "Manifest.xml"));
        XElement root = manifest;
        if (root.Name != "Manifest" || (string?)root.Attribute("format") != "1")
            throw new InvalidDataException("檢測 Manifest 無效。");
        var files = root.Elements("File").ToDictionary(
            element => (string?)element.Attribute("name") ?? throw new InvalidDataException("Manifest 缺少檔名."),
            element => element, StringComparer.Ordinal);
        var hashes = files.ToDictionary(pair => pair.Key,
            pair => (string?)pair.Value.Attribute("sha256") ?? throw new InvalidDataException("Manifest 缺少 SHA-256."),
            StringComparer.Ordinal);
        var pruned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in files)
        {
            string? marker = (string?)pair.Value.Attribute("pruned");
            string? prunedAt = (string?)pair.Value.Attribute("prunedAt");
            if (marker is not null && marker is not ("true" or "false"))
                throw new InvalidDataException("Manifest pruned 標記無效。");
            if (marker == "true")
            {
                if (!DateTimeOffset.TryParseExact(prunedAt, "O", CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out DateTimeOffset time) || time.Offset != TimeSpan.Zero)
                    throw new InvalidDataException("Manifest prunedAt 時間無效。");
                pruned.Add(pair.Key);
            }
            else if (prunedAt is not null)
                throw new InvalidDataException("Manifest 未 pruned 的項目含有 prunedAt。");
        }
        if (!hashes.TryGetValue("Record.xml", out string? recordHash) ||
            ResultFileCodec.HashFile(Path.Combine(directory, "Record.xml")) != recordHash)
            throw new InvalidDataException("檢測紀錄完整性檢查失敗。");
        ResultFileCodec.Stored stored = ResultFileCodec.Decode(ResultFileCodec.ReadXml(Path.Combine(directory, "Record.xml")));
        if (!ResultFileCodec.SafeSourceName(stored.SourceFile) || stored.OverlayFile is not (null or "Overlay.png") ||
            (stored.SourceFile is null) != string.IsNullOrEmpty(stored.Record.SourceHash) ||
            (stored.OverlayFile is null) != (stored.OverlayHash is null) ||
            (stored.Record.Status is InspectionStatus.OK or InspectionStatus.NG && stored.SourceFile is null))
            throw new InvalidDataException("檢測紀錄影像欄位不一致。");
        if (pruned.Any(name => name != stored.SourceFile && name != stored.OverlayFile))
            throw new InvalidDataException("Manifest 只允許標記來源影像或疊圖為 pruned。");

        var expected = new HashSet<string>(["Record.xml", "Inspection.csv", "Measurements.csv"], StringComparer.Ordinal);
        if (stored.SourceFile is not null && !pruned.Contains(stored.SourceFile)) expected.Add(stored.SourceFile);
        if (stored.OverlayFile is not null && !pruned.Contains(stored.OverlayFile)) expected.Add(stored.OverlayFile);
        if (!expected.SetEquals(hashes.Keys.Except(pruned, StringComparer.Ordinal)) ||
            (stored.SourceFile is not null && hashes[stored.SourceFile] != stored.Record.SourceHash) ||
            (stored.OverlayFile is not null && hashes[stored.OverlayFile] != stored.OverlayHash))
            throw new InvalidDataException("檢測 Manifest 與紀錄影像雜湊不一致。");

        if (verifyAll)
        {
            var required = expected.Append("Manifest.xml").ToHashSet(StringComparer.Ordinal);
            var allowed = required.Concat(pruned).ToHashSet(StringComparer.Ordinal);
            var present = Directory.EnumerateFiles(directory).Select(path => Path.GetFileName(path)!)
                .ToHashSet(StringComparer.Ordinal);
            if (!required.IsSubsetOf(present) || present.Except(allowed, StringComparer.Ordinal).Any())
                throw new InvalidDataException("檢測資料檔案缺少或多出。");
            foreach (var pair in hashes.Where(pair => !pruned.Contains(pair.Key)))
                if (ResultFileCodec.HashFile(Path.Combine(directory, pair.Key)) != pair.Value)
                    throw new InvalidDataException($"檢測檔案完整性檢查失敗：{pair.Key}");
            string relative = ToArchivePath(Path.GetRelativePath(resultsRoot, directory));
            if (File.ReadAllText(Path.Combine(directory, "Inspection.csv"), ResultFileCodec.Utf8) !=
                    ResultFileCodec.InspectionRow(stored, relative) + "\r\n" ||
                File.ReadAllText(Path.Combine(directory, "Measurements.csv"), ResultFileCodec.Utf8) !=
                    string.Concat(ResultFileCodec.MeasurementRows(stored).Select(row => row + "\r\n")))
                throw new InvalidDataException("檢測 CSV 與 Record.xml 不一致。");
        }
        return new(stored, manifest, files, pruned);
    }

    /// <summary>回傳 manifest 中仍可存取的來源與疊圖檔案及其計畫時 metadata。</summary>
    private static List<ImageRetentionFile> ListActiveImages(LoadedRecord loaded, string directory,
        bool requireExists)
    {
        var images = new List<ImageRetentionFile>();
        foreach (string? name in new[] { loaded.Stored.SourceFile, loaded.Stored.OverlayFile })
        {
            if (name is null || loaded.Pruned.Contains(name)) continue;
            if (!loaded.Files.ContainsKey(name)) throw new InvalidDataException($"Manifest 缺少影像項目：{name}");
            string path = Path.Combine(directory, name);
            if (!File.Exists(path))
            {
                if (requireExists) throw new InvalidDataException($"未標記 pruned 的影像檔案缺少：{name}");
                continue;
            }
            var info = new FileInfo(path);
            images.Add(new(name, info.Length, info.LastWriteTimeUtc));
        }
        return images;
    }

    /// <summary>原子替換單筆 Manifest，確保先落盤 pruned 標記再嘗試刪除影像。</summary>
    private static void WriteManifestAtomic(string path, XElement manifest)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                16 * 1024, FileOptions.WriteThrough))
            {
                using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
                {
                    Encoding = ResultFileCodec.Utf8,
                    Indent = true,
                    NewLineChars = "\n",
                    CloseOutput = false
                }))
                    manifest.Save(writer);
                stream.Flush(true);
            }
            File.Replace(temporary, path, null);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    /// <summary>檢查政策天數為非負且有限，允許 OK/NG 設定為立即到期。</summary>
    private static void ValidatePolicy(RetentionPolicy policy)
    {
        int[] values =
        [
            policy.ApplicationLogDays, policy.InspectionLogDays, policy.CameraLogDays,
            policy.CommunicationLogDays, policy.AlarmLogDays, policy.AuditLogDays,
            policy.InspectionCsvDays, policy.MeasurementCsvDays
        ];
        if (values.Any(days => days is < 1 or > 36500) ||
            policy.OkImageDays is < 0 or > 36500 || policy.NgImageDays is < 0 or > 36500)
            throw new ArgumentOutOfRangeException(nameof(policy), "Log/CSV 保留天數須為 1 至 36500，影像保留天數須為 0 至 36500。");
    }

    /// <summary>判斷檢測時間加上期限是否已到達清理時刻。</summary>
    private static bool IsExpired(DateTimeOffset timestamp, int days, DateTimeOffset nowUtc)
    {
        try { return timestamp.UtcDateTime.AddDays(days) <= nowUtc.UtcDateTime; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    /// <summary>依實際結果子目錄名稱解析可清理的 OK 與 NG 狀態。</summary>
    private static bool TryParseEligibleStatus(string name, out InspectionStatus status)
    {
        status = default;
        return (name == "OK" || name == "NG") &&
            Enum.TryParse(name, ignoreCase: false, out status) && Enum.IsDefined(status);
    }

    /// <summary>解析 YYYY/MM/DD 結果分區並確保路徑使用實際日曆日期。</summary>
    private static bool TryParseUtcDate(string year, string month, string day, out DateTime date)
    {
        string value = year + "/" + month + "/" + day;
        return DateTime.TryParseExact(value, "yyyy/MM/dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out date);
    }

    /// <summary>解析結果目錄中的 UTC ticks 與 RequestId。</summary>
    private static bool TryParseRecordFolder(string name, out DateTime timestampUtc, out Guid requestId)
    {
        timestampUtc = default;
        requestId = default;
        if (name.Length != 52 || name[19] != '-' ||
            !long.TryParse(name.AsSpan(0, 19), NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) ||
            !Guid.TryParseExact(name.AsSpan(20), "N", out requestId))
            return false;
        try { timestampUtc = new DateTime(ticks, DateTimeKind.Utc); }
        catch (ArgumentOutOfRangeException) { return false; }
        return true;
    }

    /// <summary>回傳日期分區目錄的直接子目錄，將列舉錯誤保留在預覽說明。</summary>
    private static string[] ChildDirectories(string path, List<string> notes)
    {
        try { return Directory.EnumerateDirectories(path).ToArray(); }
        catch (Exception ex) when (IsFileAccessFailure(ex))
        {
            notes.Add($"無法列舉 {path}：{ex.Message}");
            return [];
        }
    }

    /// <summary>檢查路徑分段是否為固定寬度十進位日期欄位。</summary>
    private static bool IsNumericPart(string value, int length) =>
        value.Length == length && value.All(char.IsAsciiDigit);

    /// <summary>確認結果目錄及其祖先均不經過 symlink 或 junction。</summary>
    private static void EnsureNoReparsePoints(string path)
    {
        string full = Path.GetFullPath(path);
        string drive = Path.GetPathRoot(full) ?? throw new IOException("無法判定結果資料根。");
        string current = drive;
        CheckReparse(current);
        foreach (string segment in full[drive.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (File.Exists(current) || Directory.Exists(current)) CheckReparse(current);
        }
    }

    /// <summary>拒絕指定路徑本身具有 reparse point 屬性。</summary>
    private static void CheckReparse(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"路徑包含 symlink 或 junction：{path}");
    }

    /// <summary>判斷路徑是否為 symlink 或 junction。</summary>
    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// <summary>確認結果目錄完整路徑位於 Results 子樹內。</summary>
    private static bool IsWithinDirectory(string directory, string path)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        return Path.GetFullPath(path).StartsWith(root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>將結果相對路徑轉成儲存契約使用的正斜線格式。</summary>
    private static string ToArchivePath(string path) => path.Replace('\\', '/');

    /// <summary>取得 OK/NG 狀態對應的可編輯影像期限。</summary>
    private static int RetentionDays(RetentionPolicy policy, InspectionStatus status) =>
        status switch
        {
            InspectionStatus.OK => policy.OkImageDays,
            InspectionStatus.NG => policy.NgImageDays,
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };

    /// <summary>將檔案系統存取錯誤轉成預覽或逐檔略過結果。</summary>
    private static bool IsFileAccessFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException;
}
