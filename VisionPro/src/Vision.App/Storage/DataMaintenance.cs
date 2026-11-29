using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro;

/// <summary>表示備份期間無法納入 ZIP 的路徑及其原因。</summary>
internal sealed record BackupSkip(string RelativePath, string Reason, BackupSkipKind Kind = BackupSkipKind.Unexpected);

/// <summary>分類設計排除項目與未能納入備份的一般資料檔。</summary>
internal enum BackupSkipKind
{
    /// <summary>依備份排除規則保留略過，不影響備份成功狀態。</summary>
    Expected,
    /// <summary>一般資料未能備份，必須反映為備份不完整。</summary>
    Unexpected
}

/// <summary>記錄全資料根備份的檔案數、位元組數、分類略過項目與清單雜湊。</summary>
internal sealed record BackupReport(string ArchivePath, int FileCount, long TotalBytes,
    IReadOnlyList<BackupSkip> Skipped, string ManifestSha256)
{
    /// <summary>取得依排除規則略過的項目數。</summary>
    internal int ExpectedSkipCount => Skipped.Count(item => item.Kind == BackupSkipKind.Expected);
    /// <summary>取得未能備份的一般資料項目數。</summary>
    internal int UnexpectedSkipCount => Skipped.Count(item => item.Kind == BackupSkipKind.Unexpected);
}

/// <summary>回報 ZIP 清單、完整性驗證與分類略過項目。</summary>
internal sealed record BackupVerification(bool IsValid, int FileCount, long TotalBytes,
    string? ManifestSha256, IReadOnlyList<string> Problems, IReadOnlyList<BackupSkip> Skipped)
{
    /// <summary>取得清單中依排除規則略過的項目數。</summary>
    internal int ExpectedSkipCount => Skipped.Count(item => item.Kind == BackupSkipKind.Expected);
    /// <summary>取得清單中未能備份的一般資料項目數。</summary>
    internal int UnexpectedSkipCount => Skipped.Count(item => item.Kind == BackupSkipKind.Unexpected);
}

/// <summary>記錄全資料根還原位置及通過雜湊檢查的檔案數量。</summary>
internal sealed record RestoreReport(string Destination, int FileCount, long TotalBytes,
    IReadOnlyList<BackupSkip> Skipped, string ManifestSha256);

/// <summary>保存依實際檔案日期語義設定的保留天數。</summary>
internal sealed record RetentionPolicy
{
    /// <summary>Application rolling Log 的保留天數。</summary>
    internal int ApplicationLogDays { get; init; } = 90;

    /// <summary>Inspection rolling Log 的保留天數。</summary>
    internal int InspectionLogDays { get; init; } = 180;

    /// <summary>Camera rolling Log 的保留天數。</summary>
    internal int CameraLogDays { get; init; } = 90;

    /// <summary>Communication rolling Log 的保留天數。</summary>
    internal int CommunicationLogDays { get; init; } = 90;

    /// <summary>Alarm rolling Log 的保留天數。</summary>
    internal int AlarmLogDays { get; init; } = 365;

    /// <summary>Audit rolling Log 檔案的保留天數。</summary>
    internal int AuditLogDays { get; init; } = 365;

    /// <summary>OK 檢測結果影像的保留天數。</summary>
    internal int OkImageDays { get; init; } = 7;

    /// <summary>NG 檢測結果影像的保留天數。</summary>
    internal int NgImageDays { get; init; } = 180;

    /// <summary>每日 Inspection CSV 投影的保留天數。</summary>
    internal int InspectionCsvDays { get; init; } = 365;

    /// <summary>每日 Measurements CSV 投影的保留天數。</summary>
    internal int MeasurementCsvDays { get; init; } = 365;
}

/// <summary>列出預覽時已過期且屬於支援清理類別的檔案。</summary>
internal sealed record CleanupPlanItem(string RelativePath, string Category, long Length,
    DateTime LastWriteTimeUtc, string Reason);

/// <summary>保留清理的唯讀預覽及不適用類別說明。</summary>
internal sealed record CleanupPlan(DateTimeOffset PlannedAtUtc, string DataRoot, RetentionPolicy Policy,
    IReadOnlyList<CleanupPlanItem> Items, IReadOnlyList<string> Notes);

/// <summary>記錄清理計畫中每個檔案的刪除或略過結果。</summary>
internal sealed record CleanupItemResult(string RelativePath, string Category, long Length,
    DateTime LastWriteTimeUtc, bool Deleted, string Reason);

/// <summary>回報逐檔清理結果與實際釋放的檔案位元組數。</summary>
internal sealed record CleanupReport(IReadOnlyList<CleanupItemResult> Results, long DeletedBytes);

/// <summary>回報資料根磁碟可用容量及是否低於警示門檻。</summary>
internal sealed record DiskSpaceStatus(string DriveRoot, long FreeBytes, long TotalBytes,
    long WarningThresholdBytes, bool IsWarning);

/// <summary>保存 XML 自動備份開關、本機執行時間、目的地及備份保留份數。</summary>
internal sealed record MaintenanceSettings
{
    /// <summary>是否在設定的每日時間執行全資料根備份。</summary>
    internal bool AutomaticBackupEnabled { get; init; }

    /// <summary>每日備份採用的本機時鐘時間。</summary>
    internal TimeOnly AutomaticBackupLocalTime { get; init; } = new(2, 0);

    /// <summary>自動備份 ZIP 的目的資料夾。</summary>
    internal string AutomaticBackupDirectory { get; init; } = "";

    /// <summary>目的資料夾中保留的自動備份份數。</summary>
    internal int AutomaticBackupRetentionCount { get; init; } = 14;

    /// <summary>與自動備份設定一同保存的檔案保留期限。</summary>
    internal RetentionPolicy RetentionPolicy { get; init; } = new();
}

/// <summary>回報自動備份執行狀態、預期排除數、未能備份問題及保留清理結果。</summary>
internal sealed record AutomaticBackupResult(bool Executed, bool Succeeded, string Reason,
    string? ArchivePath, BackupReport? Backup, IReadOnlyList<string> Problems)
{
    /// <summary>取得本次備份依排除規則略過的項目數。</summary>
    internal int ExpectedSkipCount => Backup?.ExpectedSkipCount ?? 0;
    /// <summary>取得本次備份未能納入的一般資料項目數。</summary>
    internal int UnexpectedSkipCount => Backup?.UnexpectedSkipCount ?? 0;
}

/// <summary>建立及驗證全資料根 ZIP、還原到隔離目錄，並提供受控清理與磁碟容量狀態。</summary>
internal static class DataMaintenance
{
    /// <summary>低於此可用容量時將資料磁碟標示為警示。</summary>
    internal const long DefaultDiskWarningThresholdBytes = 1024L * 1024 * 1024;

    /// <summary>備份 ZIP 內的完整性清單項目名稱。</summary>
    internal const string ManifestEntryName = "manifest.xml";

    private const string DataEntryPrefix = "data/";
    private const int MaximumManifestBytes = 64 * 1024 * 1024;

    private sealed record BackupFile(string RelativePath, string EntryPath, long Length, string Sha256, bool Volatile);
    private sealed record StagedInput(string Path, long Length, string Sha256, bool Volatile);
    private sealed record ManifestFile(string RelativePath, string EntryPath, long Length, string Sha256, bool Volatile);
    private sealed record ParsedArchive(IReadOnlyList<ManifestFile> Files,
        IReadOnlyList<BackupSkip> Skipped, IReadOnlyDictionary<string, ZipArchiveEntry> Entries,
        string ManifestSha256, long TotalBytes);
    private sealed record CleanupCandidate(string RelativePath, string Category, DateTime SemanticDateUtc,
        int RetentionDays, string Reason);

    private sealed class BackupInputException(string message, Exception? inner = null) : IOException(message, inner);

    /// <summary>提供依 todo.md 初始建議值建立的新保留政策實例。</summary>
    internal static RetentionPolicy DefaultRetentionPolicy => new();

    /// <summary>讀取 Config\\Maintenance.xml；檔案不存在時回傳停用自動備份的預設設定。</summary>
    internal static MaintenanceSettings LoadMaintenanceSettings(string dataRoot)
    {
        string path = Path.Combine(Path.GetFullPath(dataRoot), "Config", "Maintenance.xml");
        if (!File.Exists(path)) return new();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 1024 * 1024) throw new InvalidDataException("維護設定 XML 大小無效。");
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 1024 * 1024,
            MaxCharactersFromEntities = 0
        });
        XElement root = XDocument.Load(reader).Root ?? throw new InvalidDataException("維護設定 XML 缺少根節點。");
        if (root.Name != "MaintenanceSettings" || (string?)root.Attribute("format") != "1" ||
            root.Elements().Count() != 2 || root.Element("AutomaticBackup") is not { } backup ||
            root.Element("RetentionPolicy") is not { } retentionElement)
            throw new InvalidDataException("維護設定 XML 格式無效。");
        string enabledText = RequiredAttribute(backup, "enabled");
        string timeText = RequiredAttribute(backup, "localTime");
        string directory = (string?)backup.Attribute("destinationDirectory") ?? "";
        string retentionText = RequiredAttribute(backup, "retentionCount");
        if (!TimeOnly.TryParseExact(timeText, "HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out TimeOnly time) ||
            !int.TryParse(retentionText, NumberStyles.None, CultureInfo.InvariantCulture, out int retention))
            throw new InvalidDataException("維護設定時間或備份保留份數無效。");
        var policy = new RetentionPolicy
        {
            ApplicationLogDays = ParseSettingInt(retentionElement, "applicationLogDays"),
            InspectionLogDays = ParseSettingInt(retentionElement, "inspectionLogDays"),
            CameraLogDays = ParseSettingInt(retentionElement, "cameraLogDays"),
            CommunicationLogDays = ParseSettingInt(retentionElement, "communicationLogDays"),
            AlarmLogDays = ParseSettingInt(retentionElement, "alarmLogDays"),
            AuditLogDays = ParseSettingInt(retentionElement, "auditLogDays"),
            OkImageDays = ParseSettingInt(retentionElement, "okImageDays"),
            NgImageDays = ParseSettingInt(retentionElement, "ngImageDays"),
            InspectionCsvDays = ParseSettingInt(retentionElement, "inspectionCsvDays"),
            MeasurementCsvDays = ParseSettingInt(retentionElement, "measurementCsvDays")
        };
        MaintenanceSettings settings = new()
        {
            AutomaticBackupEnabled = XmlConvert.ToBoolean(enabledText),
            AutomaticBackupLocalTime = time,
            AutomaticBackupDirectory = directory,
            AutomaticBackupRetentionCount = retention,
            RetentionPolicy = policy
        };
        ValidateSettings(settings);
        return settings;
    }

    /// <summary>以 XML 與原子替換保存自動備份設定，不寫入 JSON 設定檔。</summary>
    internal static void SaveMaintenanceSettings(string dataRoot, MaintenanceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ValidateSettings(settings);
        string directory = Path.Combine(Path.GetFullPath(dataRoot), "Config");
        Directory.CreateDirectory(directory);
        EnsureNoReparsePoints(directory);
        string path = Path.Combine(directory, "Maintenance.xml");
        byte[] bytes = SerializeSettings(settings);
        RecipeRepository.WriteAtomic(path, bytes, replace: true);
    }

    /// <summary>到達每日本機時間後建立當日備份，驗證既有備份並依份數清理舊自動備份。</summary>
    internal static AutomaticBackupResult RunAutomaticBackupIfNeeded(string dataRoot,
        MaintenanceSettings settings, DateTimeOffset? nowUtc = null)
    {
        string? archive = null;
        try
        {
            ArgumentNullException.ThrowIfNull(settings);
            ValidateSettings(settings);
            if (!settings.AutomaticBackupEnabled)
                return new(false, true, "自動備份已停用。", null, null, []);

            DateTimeOffset localNow = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime().ToLocalTime();
            if (TimeOnly.FromDateTime(localNow.DateTime) < settings.AutomaticBackupLocalTime)
                return new(false, true, "尚未到達今日的本機自動備份時間。", null, null, []);

            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
            EnsureNoReparsePoints(root);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("資料根目錄不存在。");
            string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.AutomaticBackupDirectory));
            string protectedBackupDirectory = Path.Combine(root, "Backup");
            if (IsSameOrWithin(destination, root) && !IsSameOrWithin(destination, protectedBackupDirectory))
                throw new InvalidOperationException("自動備份目的地若位於資料根內，必須位於 Backup 子目錄。");
            Directory.CreateDirectory(destination);
            EnsureNoReparsePoints(destination);
            archive = Path.Combine(destination,
                "VisionPro-data-" + localNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".zip");

            if (File.Exists(archive))
            {
                BackupVerification existing = VerifyBackup(archive);
                if (existing.IsValid)
                {
                    BackupSkip[] existingUnexpected = existing.Skipped
                        .Where(item => item.Kind == BackupSkipKind.Unexpected).ToArray();
                    var existingProblems = existingUnexpected.Select(item =>
                        $"{item.RelativePath} — {item.Reason}").ToList();
                    List<string> existingRetentionProblems = PruneAutomaticBackups(destination,
                        settings.AutomaticBackupRetentionCount, archive);
                    existingProblems.AddRange(existingRetentionProblems);
                    if (existingProblems.Count > 0)
                        WriteAutomaticBackupWarning(string.Join("；", existingProblems));
                    string existingReason = existingUnexpected.Length > 0
                        ? $"{existingUnexpected.Length} 個檔案未能備份；當日 ZIP 雜湊驗證通過。"
                        : "當日備份已存在且 SHA-256 驗證通過。";
                    if (existingRetentionProblems.Count > 0)
                        existingReason += $" 舊備份保留清理另有 {existingRetentionProblems.Count} 個問題。";
                    var existingBackupReport = new BackupReport(archive, existing.FileCount,
                        existing.TotalBytes, existing.Skipped, existing.ManifestSha256!);
                    return new(false, existingProblems.Count == 0, existingReason,
                        archive, existingBackupReport, existingProblems);
                }
                throw new InvalidDataException("當日自動備份已存在但驗證失敗，保留原檔且不覆寫：" +
                    string.Join("；", existing.Problems));
            }

            BackupReport backup = CreateBackup(root, archive);
            BackupSkip[] unexpectedSkips = backup.Skipped
                .Where(item => item.Kind == BackupSkipKind.Unexpected).ToArray();
            var problems = unexpectedSkips.Select(item =>
                $"{item.RelativePath} — {item.Reason}").ToList();
            List<string> retentionProblems = PruneAutomaticBackups(
                destination, settings.AutomaticBackupRetentionCount, archive);
            problems.AddRange(retentionProblems);
            if (problems.Count > 0)
                WriteAutomaticBackupWarning(string.Join("；", problems));
            string reason = unexpectedSkips.Length > 0
                ? $"{unexpectedSkips.Length} 個檔案未能備份。"
                : "已完成當日全資料根備份及 SHA-256 驗證。";
            if (retentionProblems.Count > 0)
                reason += $" 舊備份保留清理另有 {retentionProblems.Count} 個問題。";
            return new(true, problems.Count == 0, reason, archive, backup, problems);
        }
        catch (Exception ex) when (IsFileAccessFailure(ex) || ex is InvalidDataException or ArgumentException or
            InvalidOperationException or FormatException or OverflowException or NotSupportedException)
        {
            WriteAutomaticBackupFailure(ex);
            return new(true, false, "自動備份發生錯誤：" + ex.Message, archive, null, [ex.Message]);
        }
    }

    /// <summary>將資料根內可讀檔案建立為單一 ZIP，並在發布前驗證其 SHA-256 清單。</summary>
    internal static BackupReport CreateBackup(string dataRoot, string archivePath)
        => CreateBackupCore(dataRoot, archivePath, null);

    /// <summary>以指定來源路徑模擬稽核檔變動觀察，驗證 volatile 清單欄位與內容雜湊流程。</summary>
    internal static BackupReport CreateBackupForVerification(string dataRoot, string archivePath,
        Func<string, int, bool> forceVolatile)
    {
        ArgumentNullException.ThrowIfNull(forceVolatile);
        return CreateBackupCore(dataRoot, archivePath, forceVolatile);
    }

    /// <summary>驗證資料根與其祖先後建立全根 ZIP，並可注入稽核檔變動觀察。</summary>
    private static BackupReport CreateBackupCore(string dataRoot, string archivePath,
        Func<string, int, bool>? forceVolatile)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
        string destination = Path.GetFullPath(archivePath);
        EnsureNoReparsePoints(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("資料根目錄不存在。");
        if (!string.Equals(Path.GetExtension(destination), ".zip", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("備份目的檔副檔名必須為 ZIP。", nameof(archivePath));
        string parent = Path.GetDirectoryName(destination) ?? throw new ArgumentException("備份目的路徑無效。");
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("備份目的資料夾不存在。");

        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var skipped = new List<BackupSkip>();
        var backupFiles = new List<BackupFile>();
        try
        {
            List<string> inputPaths = CollectBackupFiles(root, destination, temporary, skipped);
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 64 * 1024, FileOptions.WriteThrough))
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (string path in inputPaths)
                    {
                        string relative = ToArchivePath(Path.GetRelativePath(root, path));
                        EnsureNoReparsePoints(path);
                        bool isAuditChain = IsAuditChainPath(relative);
                        StagedInput? staged = null;
                        BackupInputException? inputFailure = null;
                        int attempts = isAuditChain ? 2 : 1;
                        for (int attempt = 0; attempt < attempts; attempt++)
                        {
                            try
                            {
                                bool forcedVolatile = forceVolatile?.Invoke(path, attempt) ?? false;
                                staged = StageBackupInput(path, forcedVolatile);
                            }
                            catch (BackupInputException ex)
                            {
                                inputFailure = ex;
                                break;
                            }
                            if (!staged.Volatile || attempt == attempts - 1) break;
                            File.Delete(staged.Path);
                            staged = null;
                        }
                        if (staged is null)
                        {
                            skipped.Add(new(relative, inputFailure?.Message ?? "來源檔案無法備份。"));
                            continue;
                        }
                        if (staged.Volatile && !isAuditChain)
                        {
                            File.Delete(staged.Path);
                            skipped.Add(new(relative, "備份期間檔案大小或最後寫入時間變動。"));
                            continue;
                        }

                        try
                        {
                            string entryPath = DataEntryPrefix + relative;
                            ZipArchiveEntry entry = zip.CreateEntry(entryPath, CompressionLevel.Optimal);
                            using var input = new FileStream(staged.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                            using Stream entryStream = entry.Open();
                            input.CopyTo(entryStream);
                            backupFiles.Add(new(relative, entryPath, staged.Length, staged.Sha256, staged.Volatile));
                        }
                        finally
                        {
                            if (File.Exists(staged.Path)) File.Delete(staged.Path);
                        }
                    }

                    byte[] manifestBytes = CreateManifest(backupFiles, skipped, DateTimeOffset.UtcNow);
                    var manifestEntry = zip.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                    using (var manifestStream = manifestEntry.Open()) manifestStream.Write(manifestBytes);
                    output.Flush(true);
                }
                output.Flush(true);
            }

            BackupVerification verification = VerifyBackup(temporary);
            if (!verification.IsValid)
                throw new InvalidDataException("備份 ZIP 完整性驗證失敗：" + string.Join("；", verification.Problems));
            File.Move(temporary, destination);
            return new(destination, backupFiles.Count, backupFiles.Sum(x => x.Length), skipped,
                verification.ManifestSha256!);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    /// <summary>重新讀取 ZIP 清單及每個資料項目，回報缺漏、額外項目或雜湊不符。</summary>
    internal static BackupVerification VerifyBackup(string archivePath)
    {
        try
        {
            using var stream = new FileStream(Path.GetFullPath(archivePath), FileMode.Open, FileAccess.Read, FileShare.Read);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            return VerifyZip(zip, out _);
        }
        catch (Exception ex) when (IsArchiveFailure(ex))
        {
            return new(false, 0, 0, null, [$"ZIP 無法驗證：{ex.Message}"], []);
        }
    }

    /// <summary>驗證後將資料還原到與目前資料根分離的新目錄，並逐檔核對 SHA-256。</summary>
    internal static RestoreReport RestoreBackup(string archivePath, string destination, string activeDataRoot)
    {
        string archive = Path.GetFullPath(archivePath);
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        string active = Path.TrimEndingDirectorySeparator(Path.GetFullPath(activeDataRoot));
        ValidateRestoreTarget(target, active);
        string parent = Path.GetDirectoryName(target) ?? throw new ArgumentException("還原目的路徑無效。");
        string stage = Path.Combine(parent, Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        bool published = false;
        try
        {
            Directory.CreateDirectory(stage);
            EnsureNoReparsePoints(stage);
            using var archiveStream = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var zip = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: false);
            BackupVerification verification = VerifyZip(zip, out ParsedArchive? parsed);
            if (!verification.IsValid || parsed is null)
                throw new InvalidDataException("備份驗證失敗：" + string.Join("；", verification.Problems));

            foreach (ManifestFile file in parsed.Files)
            {
                ZipArchiveEntry entry = parsed.Entries[file.EntryPath];
                string path = Path.GetFullPath(Path.Combine(stage,
                    file.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                if (!IsWithinDirectory(stage, path))
                    throw new InvalidDataException("備份路徑超出還原目錄。");
                string directory = Path.GetDirectoryName(path)!;
                Directory.CreateDirectory(directory);
                EnsureNoReparsePoints(directory);
                ExtractVerifiedEntry(entry, path, file);
            }

            EnsureRestoredResultDirectories(stage);

            EnsureNoReparsePoints(active);
            EnsureNoReparsePoints(target);
            if (Directory.Exists(target))
            {
                if (Directory.EnumerateFileSystemEntries(target).Any())
                    throw new IOException("還原目的目錄已不再是空目錄。");
                Directory.Delete(target, recursive: false);
            }
            Directory.Move(stage, target);
            published = true;

            foreach (ManifestFile file in parsed.Files)
            {
                string path = Path.Combine(target, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                var info = new FileInfo(path);
                if (!info.Exists || info.Length != file.Length ||
                    !string.Equals(HashFile(path), file.Sha256, StringComparison.Ordinal))
                    throw new InvalidDataException($"還原後檔案雜湊或長度不符：{file.RelativePath}");
            }
            return new(target, parsed.Files.Count, parsed.TotalBytes, parsed.Skipped, parsed.ManifestSha256);
        }
        catch
        {
            if (published && Directory.Exists(target) && !Directory.Exists(stage))
            {
                try { Directory.Move(target, stage); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    /// <summary>逐層檢查路徑後產生過期 rolling Log 計畫，檢測影像由 ResultImageRetention 分流處理。</summary>
    internal static CleanupPlan Plan(string dataRoot, RetentionPolicy policy, DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ValidatePolicy(policy);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
        DateTimeOffset now = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var items = new List<CleanupPlanItem>();
        var notes = new List<string>
        {
            "Config\\Users.xml 的稽核資料沒有可安全逐事件刪除的檔案日期，需由稽核壓縮功能管理。",
            "Audit Log 365 天由安全性稽核壓縮功能處理；維護清理不刪 Logs\\Audit、Users.xml 或 Users.audit.log。",
            "Recipes 草稿與發布歷史永久保留；Calibration、Licenses、Recovery、Config、Backup 均不由此清理。",
            "Record.xml、每筆 CSV、Manifest.xml 與每日 CSV 投影受結果完整性契約保護，不刪除；OK/NG 影像由 ResultImageRetention 管理。"
        };

        try { EnsureNoReparsePoints(root); }
        catch (Exception ex) when (IsFileAccessFailure(ex))
        {
            notes.Add($"資料根或其祖先包含 reparse point 或無法完成安全檢查，所有 Log 類別均略過：{ex.Message}");
            return new(now, root, policy, items, notes);
        }
        AddLogCandidates(root, policy, now, items, notes);

        return new(now, root, policy, items, notes);
    }

    /// <summary>僅刪除安全路徑下快照未變且可獨占開啟的檔案，並記錄清理摘要。</summary>
    internal static CleanupReport Apply(CleanupPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(plan.Policy);
        ValidatePolicy(plan.Policy);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.DataRoot));
        var results = new List<CleanupItemResult>();
        long deletedBytes = 0;
        var categorySafety = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (CleanupPlanItem item in plan.Items)
        {
            if (CleanupCategoryName(item.Category) is not { } category ||
                categorySafety.ContainsKey(item.Category)) continue;
            string? issue = GetLogCategorySafetyIssue(root, category);
            if (issue is not null) categorySafety[item.Category] = issue;
        }
        foreach (CleanupPlanItem item in plan.Items)
        {
            string reason;
            bool deleted = false;
            string path;
            try
            {
                if (categorySafety.TryGetValue(item.Category, out string? categoryIssue))
                {
                    results.Add(new(item.RelativePath, item.Category, item.Length,
                        item.LastWriteTimeUtc, false,
                        $"Logs\\{CleanupCategoryName(item.Category)} 類別安全檢查失敗，整個類別保留：{categoryIssue}"));
                    continue;
                }
                if (!TryResolvePlanPath(root, item.RelativePath, out path) ||
                    !TryClassifyAnyCleanupFile(root, path, plan.Policy, out CleanupCandidate? candidate) ||
                    candidate is null ||
                    !string.Equals(candidate.Category, item.Category, StringComparison.Ordinal) ||
                    !IsExpired(candidate, plan.PlannedAtUtc))
                {
                    results.Add(new(item.RelativePath, item.Category, item.Length,
                        item.LastWriteTimeUtc, false, "路徑不屬於此保留政策的過期清理類別。"));
                    continue;
                }

                if (!File.Exists(path))
                {
                    reason = "檔案已不存在。";
                }
                else if (IsReparsePoint(path))
                {
                    reason = "檔案是 reparse point，保留不刪除。";
                }
                else
                {
                    string? currentCategoryIssue = CleanupCategoryName(item.Category) is { } category
                        ? GetLogCategorySafetyIssue(root, category) : "清理類別無法辨識。";
                    if (currentCategoryIssue is not null)
                    {
                        reason = $"Log 類別安全檢查失敗，整個類別保留：{currentCategoryIssue}";
                        results.Add(new(item.RelativePath, item.Category, item.Length,
                            item.LastWriteTimeUtc, false, reason));
                        continue;
                    }
                    EnsureNoReparsePoints(path);
                    var current = new FileInfo(path);
                    if (current.Length != item.Length || current.LastWriteTimeUtc != item.LastWriteTimeUtc)
                    {
                        reason = "檔案大小或最後寫入時間已改變。";
                    }
                    else
                    {
                        try
                        {
                            using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                            {
                                if (held.Length != item.Length || File.GetLastWriteTimeUtc(path) != item.LastWriteTimeUtc)
                                    reason = "獨占檢查期間檔案大小或最後寫入時間已改變。";
                                else reason = "";
                            }

                            if (reason.Length == 0)
                            {
                                var confirmed = new FileInfo(path);
                                if (!confirmed.Exists || confirmed.Length != item.Length ||
                                    confirmed.LastWriteTimeUtc != item.LastWriteTimeUtc)
                                    reason = "刪除前檔案大小或最後寫入時間已改變。";
                                else
                                {
                                    string? finalIssue = CleanupCategoryName(item.Category) is { } finalCategory
                                        ? GetLogCategorySafetyIssue(root, finalCategory)
                                        : "清理類別無法辨識。";
                                    if (finalIssue is not null)
                                        reason = $"Log 類別安全檢查失敗，整個類別保留：{finalIssue}";
                                    else
                                    {
                                        EnsureNoReparsePoints(path);
                                        File.Delete(path);
                                        deleted = true;
                                        deletedBytes = checked(deletedBytes + item.Length);
                                        reason = "已刪除。";
                                    }
                                }
                            }
                        }
                        catch (Exception ex) when (IsFileAccessFailure(ex))
                        {
                            reason = "檔案被鎖定或無法獨占刪除：" + ex.Message;
                        }
                    }
                }
            }
            catch (Exception ex) when (IsFileAccessFailure(ex) || ex is ArgumentException or InvalidDataException)
            {
                path = item.RelativePath;
                reason = "安全檢查失敗，保留檔案：" + ex.Message;
            }
            results.Add(new(item.RelativePath, item.Category, item.Length, item.LastWriteTimeUtc, deleted, reason));
        }
        var report = new CleanupReport(results, deletedBytes);
        try
        {
            CleanupItemResult[] skipped = results.Where(item => !item.Deleted).ToArray();
            string[] skipSummary = skipped.GroupBy(item => item.Reason, StringComparer.Ordinal)
                .Select(group => $"{group.Key} × {group.Count().ToString(CultureInfo.InvariantCulture)}")
                .ToArray();
            AppLog.For("Application", nameof(DataMaintenance), "LOG_RETENTION")
                .Information("Log 保留清理完成：刪除數={Deleted}，位元組={Bytes}，略過/失敗數={Skipped}，摘要={Summary}",
                    results.Count(item => item.Deleted), deletedBytes, skipped.Length,
                    skipSummary.Length == 0 ? "無" : string.Join("；", skipSummary));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceError("VisionPro log-retention log failure: {0}", ex);
        }
        return report;
    }

    /// <summary>使用資料根所在磁碟的 DriveInfo 回報可用容量與門檻警示狀態。</summary>
    internal static DiskSpaceStatus GetDiskSpaceStatus(string dataRoot,
        long warningThresholdBytes = DefaultDiskWarningThresholdBytes)
    {
        if (warningThresholdBytes < 0) throw new ArgumentOutOfRangeException(nameof(warningThresholdBytes));
        string root = Path.GetFullPath(dataRoot);
        string driveRoot = Path.GetPathRoot(root) ?? throw new IOException("無法判定資料根所在磁碟。");
        var drive = new DriveInfo(driveRoot);
        if (!drive.IsReady) throw new IOException("資料根所在磁碟尚未就緒。");
        long free = drive.AvailableFreeSpace;
        return new(drive.Name, free, drive.TotalSize, warningThresholdBytes, free < warningThresholdBytes);
    }

    /// <summary>以唯讀方式列出可打包檔案，排除既有 Backup ZIP 與 Recovery 暫存。</summary>
    private static List<string> CollectBackupFiles(string root, string destination, string temporary,
        List<BackupSkip> skipped)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string directory = pending.Pop();
            EnsureNoReparsePoints(directory);
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(directory).OrderBy(Path.GetFileName, StringComparer.Ordinal).ToArray(); }
            catch (Exception ex) when (IsFileAccessFailure(ex))
            {
                if (string.Equals(Path.GetFullPath(directory), root, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("無法列舉資料根目錄，備份未完成：" + ex.Message, ex);
                skipped.Add(new(ToArchivePath(Path.GetRelativePath(root, directory)), "無法列舉資料夾：" + ex.Message));
                continue;
            }

            foreach (string path in entries)
            {
                string relative = ToArchivePath(Path.GetRelativePath(root, path));
                if (ExpectedBackupExclusion(relative, path, destination, temporary) is { } exclusion)
                {
                    skipped.Add(new(relative, exclusion, BackupSkipKind.Expected));
                    continue;
                }
                try
                {
                    FileAttributes attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        skipped.Add(new(relative, "reparse point 依安全規則不納入備份。",
                            BackupSkipKind.Expected));
                    }
                    else if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(path);
                    }
                    else
                    {
                        files.Add(path);
                    }
                }
                catch (Exception ex) when (IsFileAccessFailure(ex))
                {
                    skipped.Add(new(relative, "無法檢查路徑：" + ex.Message));
                }
            }
        }
        files.Sort((left, right) => StringComparer.Ordinal.Compare(
            ToArchivePath(Path.GetRelativePath(root, left)), ToArchivePath(Path.GetRelativePath(root, right))));
        skipped.Sort((left, right) => StringComparer.Ordinal.Compare(left.RelativePath, right.RelativePath));
        return files;
    }

    /// <summary>讀取來源檔到唯一暫存檔並計算雜湊；來源讀取失敗時由呼叫端列入 skipped。</summary>
    private static StagedInput StageBackupInput(string path, bool forceVolatile)
    {
        FileStream source;
        try { source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan); }
        catch (Exception ex) when (IsFileAccessFailure(ex))
        {
            throw new BackupInputException("無法讀取檔案（可能被鎖定或權限不足）：" + ex.Message, ex);
        }

        string stagedPath = Path.Combine(Path.GetTempPath(), "visionpro-backup-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (source)
            using (var staged = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.SequentialScan | FileOptions.WriteThrough))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                long expectedLength;
                DateTime lastWrite;
                try
                {
                    expectedLength = source.Length;
                    lastWrite = File.GetLastWriteTimeUtc(path);
                }
                catch (Exception ex) when (IsFileAccessFailure(ex))
                {
                    throw new BackupInputException("無法取得來源檔案資訊：" + ex.Message, ex);
                }

                byte[] buffer = new byte[64 * 1024];
                long copied = 0;
                while (true)
                {
                    int count;
                    try { count = source.Read(buffer, 0, buffer.Length); }
                    catch (Exception ex) when (IsFileAccessFailure(ex))
                    {
                        throw new BackupInputException("讀取來源檔案失敗：" + ex.Message, ex);
                    }
                    if (count == 0) break;
                    staged.Write(buffer, 0, count);
                    hash.AppendData(buffer, 0, count);
                    copied = checked(copied + count);
                }
                staged.Flush(true);
                bool volatileFile = forceVolatile;
                try
                {
                    volatileFile |= copied != expectedLength || new FileInfo(path).Length != expectedLength ||
                        File.GetLastWriteTimeUtc(path) != lastWrite;
                }
                catch (Exception ex) when (IsFileAccessFailure(ex))
                {
                    throw new BackupInputException("無法確認來源檔案狀態：" + ex.Message, ex);
                }
                return new(stagedPath, copied, Convert.ToHexString(hash.GetHashAndReset()), volatileFile);
            }
        }
        catch
        {
            if (File.Exists(stagedPath)) File.Delete(stagedPath);
            throw;
        }
    }

    /// <summary>將逐檔資料與略過原因序列化為 UTF-8 無 BOM 的固定格式 XML。</summary>
    private static byte[] CreateManifest(IReadOnlyList<BackupFile> files,
        IReadOnlyList<BackupSkip> skipped, DateTimeOffset createdUtc)
    {
        var document = new XDocument(
            new XComment("全資料根備份清單；時間採 UTC，檔案長度與 SHA-256 使用 invariant 格式。"),
            new XElement("DataRootBackup",
                new XAttribute("format", "1"),
                new XAttribute("createdUtc", createdUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
                new XElement("Files", files.Select(file => new XElement("File",
                new XAttribute("path", file.RelativePath),
                new XAttribute("entry", file.EntryPath),
                new XAttribute("length", file.Length.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("sha256", file.Sha256),
                new XAttribute("volatile", XmlConvert.ToString(file.Volatile))))),
                new XElement("Skipped", skipped.Select(item => new XElement("Item",
                    new XAttribute("path", item.RelativePath),
                    new XAttribute("reason", item.Reason),
                    new XAttribute("kind", item.Kind == BackupSkipKind.Expected ? "expected" : "unexpected"))))));
        using var buffer = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false, true),
            Indent = true,
            NewLineChars = "\n",
            CloseOutput = false
        };
        using (var writer = XmlWriter.Create(buffer, settings)) document.Save(writer);
        return buffer.ToArray();
    }

    /// <summary>檢查 ZIP 結構、安全路徑、清單宣告、項目長度與每項 SHA-256。</summary>
    private static BackupVerification VerifyZip(ZipArchive zip, out ParsedArchive? parsed)
    {
        parsed = null;
        var problems = new List<string>();
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        ZipArchiveEntry? manifestEntry = null;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (string.Equals(entry.FullName, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            {
                if (entry.FullName != ManifestEntryName || manifestEntry is not null)
                    throw new InvalidDataException("備份清單項目重複或大小寫不符合格式。");
                manifestEntry = entry;
                continue;
            }
            ValidateArchivePath(entry.FullName);
            if (entry.FullName.EndsWith('/'))
                throw new InvalidDataException("備份不可含有目錄項目。");
            if (!entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException($"ZIP 項目重複：{entry.FullName}");
        }
        if (manifestEntry is null) throw new InvalidDataException("ZIP 缺少 manifest.xml。");
        if (manifestEntry.Length is <= 0 or > MaximumManifestBytes)
            throw new InvalidDataException("manifest.xml 大小無效。");

        byte[] manifestBytes;
        using (var input = manifestEntry.Open())
        using (var memory = new MemoryStream())
        {
            input.CopyTo(memory);
            if (memory.Length > MaximumManifestBytes) throw new InvalidDataException("manifest.xml 超過大小限制。");
            manifestBytes = memory.ToArray();
        }
        string manifestHash = Convert.ToHexString(SHA256.HashData(manifestBytes));
        XDocument document;
        using (var memory = new MemoryStream(manifestBytes, writable: false))
        using (var reader = XmlReader.Create(memory, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumManifestBytes,
            MaxCharactersFromEntities = 0
        }))
            document = XDocument.Load(reader);

        XElement manifest = document.Root ?? throw new InvalidDataException("manifest.xml 缺少根節點。");
        if (manifest.Name != "DataRootBackup" || (string?)manifest.Attribute("format") != "1")
            throw new InvalidDataException("manifest.xml 格式無效。");
        string created = (string?)manifest.Attribute("createdUtc") ??
            throw new InvalidDataException("manifest.xml 缺少 UTC 建立時間。");
        DateTimeOffset createdUtc = DateTimeOffset.ParseExact(created, "O", CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind);
        if (createdUtc.Offset != TimeSpan.Zero)
            throw new InvalidDataException("manifest.xml 建立時間不是 UTC。");

        XElement filesElement = manifest.Element("Files") ?? throw new InvalidDataException("manifest.xml 缺少 Files。");
        XElement skippedElement = manifest.Element("Skipped") ?? throw new InvalidDataException("manifest.xml 缺少 Skipped。");
        var files = new List<ManifestFile>();
        var skipped = new List<BackupSkip>();
        var declaredPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (XElement element in filesElement.Elements("File"))
        {
            string path = RequiredAttribute(element, "path");
            string entryPath = RequiredAttribute(element, "entry");
            ValidateArchivePath(path);
            ValidateArchivePath(entryPath);
            if (!entryPath.StartsWith(DataEntryPrefix, StringComparison.Ordinal) ||
                !string.Equals(entryPath, DataEntryPrefix + path, StringComparison.Ordinal))
                throw new InvalidDataException("備份項目路徑與相對路徑不一致。");
            if (!declaredPaths.Add(path)) throw new InvalidDataException($"manifest.xml 路徑重複：{path}");
            if (!long.TryParse(RequiredAttribute(element, "length"), NumberStyles.None,
                CultureInfo.InvariantCulture, out long length) || length < 0)
                throw new InvalidDataException($"manifest.xml 檔案長度無效：{path}");
            string hash = RequiredAttribute(element, "sha256");
            if (hash.Length != 64 || hash.Any(ch => !Uri.IsHexDigit(ch)) ||
                !string.Equals(hash, hash.ToUpperInvariant(), StringComparison.Ordinal))
                throw new InvalidDataException($"manifest.xml SHA-256 格式無效：{path}");
            string volatileText = (string?)element.Attribute("volatile") ?? "false";
            bool isVolatile = XmlConvert.ToBoolean(volatileText);
            files.Add(new(path, entryPath, length, hash, isVolatile));
            total = checked(total + length);
        }
        foreach (XElement element in skippedElement.Elements("Item"))
        {
            string path = RequiredAttribute(element, "path");
            string reason = RequiredAttribute(element, "reason");
            ValidateArchivePath(path);
            if (string.IsNullOrWhiteSpace(reason) || !declaredPaths.Add(path))
                throw new InvalidDataException($"manifest.xml skipped 路徑或原因無效：{path}");
            string? kindText = (string?)element.Attribute("kind");
            BackupSkipKind kind = kindText switch
            {
                "expected" => BackupSkipKind.Expected,
                "unexpected" => BackupSkipKind.Unexpected,
                null => IsExpectedBackupSkip(path, reason)
                    ? BackupSkipKind.Expected : BackupSkipKind.Unexpected,
                _ => throw new InvalidDataException($"manifest.xml skipped 分類無效：{path}")
            };
            skipped.Add(new(path, reason, kind));
        }
        ValidateNoFileDirectoryCollisions(declaredPaths);

        foreach (ManifestFile file in files)
        {
            if (!entries.Remove(file.EntryPath, out ZipArchiveEntry? entry) || entry.FullName != file.EntryPath)
            {
                problems.Add($"備份項目缺漏：{file.RelativePath}");
                continue;
            }
            if (entry.Length != file.Length)
            {
                problems.Add($"備份項目長度不符：{file.RelativePath}");
                continue;
            }
            using Stream input = entry.Open();
            string hash = Convert.ToHexString(SHA256.HashData(input));
            if (!string.Equals(hash, file.Sha256, StringComparison.Ordinal))
                problems.Add($"備份 SHA-256 不符：{file.RelativePath}");
        }
        foreach (string extra in entries.Keys.Order(StringComparer.Ordinal))
            problems.Add($"ZIP 含有未列入清單的項目：{extra}");

        parsed = new(files, skipped, zip.Entries.Where(entry => entry.FullName != ManifestEntryName)
            .ToDictionary(entry => entry.FullName, StringComparer.Ordinal), manifestHash, total);
        return new(problems.Count == 0, files.Count, total, manifestHash, problems, skipped);
    }

    /// <summary>將已由 manifest 驗證的 ZIP 項目寫入新檔並檢查複製位元組數與 SHA-256。</summary>
    private static void ExtractVerifiedEntry(ZipArchiveEntry entry, string destination, ManifestFile file)
    {
        using Stream input = entry.Open();
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            64 * 1024, FileOptions.WriteThrough);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        long copied = 0;
        while (true)
        {
            int count = input.Read(buffer, 0, buffer.Length);
            if (count == 0) break;
            copied = checked(copied + count);
            if (copied > file.Length) throw new InvalidDataException($"ZIP 項目超過宣告長度：{file.RelativePath}");
            output.Write(buffer, 0, count);
            hash.AppendData(buffer, 0, count);
        }
        output.Flush(true);
        if (copied != file.Length ||
            !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), file.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException($"還原中檔案雜湊或長度不符：{file.RelativePath}");
    }

    /// <summary>拒絕資料根本身、其祖先或子樹作為還原目的地，並確認目標不存在或為空目錄。</summary>
    private static void ValidateRestoreTarget(string target, string activeRoot)
    {
        EnsureNoReparsePoints(activeRoot);
        if (!Directory.Exists(activeRoot))
            throw new DirectoryNotFoundException("作用中資料根不存在，無法驗證還原隔離。");
        EnsureNoReparsePoints(target);
        if (PathsOverlap(target, activeRoot))
            throw new InvalidOperationException("全資料根還原不得覆寫或放入目前使用中的資料根。");
        string parent = Path.GetDirectoryName(target) ?? throw new ArgumentException("還原目的路徑無效。");
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("還原目的父資料夾不存在。");
        EnsureNoReparsePoints(parent);
        if (File.Exists(target)) throw new IOException("還原目的地已存在同名檔案。");
        if (Directory.Exists(target))
        {
            EnsureNoReparsePoints(target);
            if (Directory.EnumerateFileSystemEntries(target).Any())
                throw new IOException("還原只允許新的或空的目錄。");
        }
    }

    /// <summary>還原結果資料庫時重建 ZIP 檔案清單無法表示的必要空白交易目錄。</summary>
    private static void EnsureRestoredResultDirectories(string stage)
    {
        string results = Path.Combine(stage, "Results");
        string layout = Path.Combine(results, "Layout.txt");
        if (!File.Exists(layout)) return;
        if (File.ReadAllText(layout, ResultFileCodec.Utf8) != "VisionPro.Results/2")
            throw new InvalidDataException("備份含有不支援的 Results 版面格式。");
        foreach (string name in new[] { "_index", "_pending", "_recovery" })
            Directory.CreateDirectory(Path.Combine(results, name));
    }

    /// <summary>驗證相對路徑安全字元，拒絕絕對路徑、磁碟代號、空白段與上層跳脫。</summary>
    private static void ValidateArchivePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.StartsWith('\\') ||
            path.Contains('\\') || path.Contains(':') || Path.IsPathRooted(path))
            throw new InvalidDataException($"備份路徑不是安全的相對路徑：{path}");
        string[] segments = path.Split('/');
        if (segments.Any(segment => segment.Length == 0 || segment is "." or ".." ||
            segment.EndsWith('.') || segment.EndsWith(' ') ||
            segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            segment.Contains('\0')))
            throw new InvalidDataException($"備份路徑包含不安全項目：{path}");
    }

    /// <summary>拒絕同一路徑同時被宣告為檔案與其子目錄。</summary>
    private static void ValidateNoFileDirectoryCollisions(IEnumerable<string> paths)
    {
        var files = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string path in files)
        {
            string parent = path;
            while (parent.Contains('/'))
            {
                parent = parent[..parent.LastIndexOf('/')];
                if (files.Contains(parent))
                    throw new InvalidDataException($"manifest.xml 同時將路徑宣告為檔案及目錄：{parent}");
            }
        }
    }

    /// <summary>回傳必須存在且非空白的 XML 屬性文字。</summary>
    private static string RequiredAttribute(XElement element, string name) =>
        (string?)element.Attribute(name) is { Length: > 0 } value
            ? value : throw new InvalidDataException($"manifest.xml 缺少 {name} 屬性。");

    /// <summary>依固定 rolling 檔名解析五類受控 Log 日期並加入已過期清理計畫。</summary>
    private static void AddLogCandidates(string root, RetentionPolicy policy, DateTimeOffset now,
        List<CleanupPlanItem> items, List<string> notes)
    {
        notes.Add("Audit rolling 檔與 Config\\Users.audit.log 由稽核壓縮功能管理，維護清理不刪除稽核資料。");
        (string Name, string Category, int Days)[] categories =
        [
            ("Application", "Application Log", policy.ApplicationLogDays),
            ("Inspection", "Inspection Log", policy.InspectionLogDays),
            ("Camera", "Camera Log", policy.CameraLogDays),
            ("Communication", "Communication Log", policy.CommunicationLogDays),
            ("Alarm", "Alarm Log", policy.AlarmLogDays)
        ];
        foreach ((string name, string category, int days) in categories)
        {
            string directory = Path.Combine(root, "Logs", name);
            string? safetyIssue = GetLogCategorySafetyIssue(root, name);
            if (safetyIssue is not null)
            {
                notes.Add($"Logs\\{name} 類別包含 reparse point 或無法完成安全檢查，整個類別已略過：{safetyIssue}");
                continue;
            }
            if (!Directory.Exists(directory)) continue;
            string[] paths;
            try { paths = Directory.EnumerateFiles(directory).ToArray(); }
            catch (Exception ex) when (IsFileAccessFailure(ex))
            {
                notes.Add($"無法檢查 Logs\\{name}：{ex.Message}");
                continue;
            }
            var categoryItems = new List<CleanupPlanItem>();
            var categoryNotes = new List<string>();
            bool unsafeCategory = false;
            foreach (string path in paths)
            {
                safetyIssue = GetLogCategorySafetyIssue(root, name);
                if (safetyIssue is not null)
                {
                    unsafeCategory = true;
                    break;
                }
                string stem = Path.GetFileNameWithoutExtension(path);
                string prefix = name + "-";
                if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase) ||
                    !stem.StartsWith(prefix, StringComparison.Ordinal) ||
                    !DateTime.TryParseExact(stem[prefix.Length..], "yyyyMMdd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out DateTime day))
                    continue;
                var candidate = new CleanupCandidate(ToArchivePath(Path.GetRelativePath(root, path)),
                    category, DateTime.SpecifyKind(day.Date, DateTimeKind.Utc), days,
                    $"rolling 檔名日期超過保留期限 {days.ToString(CultureInfo.InvariantCulture)} 天。");
                AddExpiredCandidate(root, path, candidate, now, categoryItems, categoryNotes);
            }
            if (unsafeCategory)
                notes.Add($"Logs\\{name} 類別包含 reparse point 或無法完成安全檢查，整個類別已略過：{safetyIssue}");
            else
            {
                items.AddRange(categoryItems);
                notes.AddRange(categoryNotes);
            }
        }
    }

    /// <summary>檢查資料根、Logs、指定類別及其直接內容，回報任何 reparse 或存取異常。</summary>
    private static string? GetLogCategorySafetyIssue(string root, string category)
    {
        try
        {
            EnsureNoReparsePoints(root);
            string logs = Path.Combine(root, "Logs");
            EnsureNoReparsePoints(logs);
            if (!Directory.Exists(logs)) return null;
            string directory = Path.Combine(logs, category);
            EnsureNoReparsePoints(directory);
            if (!Directory.Exists(directory)) return null;
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                EnsureNoReparsePoints(entry);
            return null;
        }
        catch (Exception ex) when (IsFileAccessFailure(ex) || ex is ArgumentException or NotSupportedException)
        {
            return ex.Message;
        }
    }

    /// <summary>依清理結果類別名稱取得對應的固定 Logs 子目錄名稱。</summary>
    private static string? CleanupCategoryName(string category) =>
        category switch
        {
            "Application Log" => "Application",
            "Inspection Log" => "Inspection",
            "Camera Log" => "Camera",
            "Communication Log" => "Communication",
            "Alarm Log" => "Alarm",
            _ => null
        };

    /// <summary>以資料根為基準分類受控 rolling 日誌，供 Apply 重驗路徑與保留規則。</summary>
    private static bool TryClassifyAnyCleanupFile(string root, string path, RetentionPolicy policy,
        out CleanupCandidate? candidate)
    {
        candidate = null;
        string relative = ToArchivePath(Path.GetRelativePath(root, path));
        string[] parts = relative.Split('/');
        if (parts.Length == 3 && parts[0] == "Logs")
        {
            string name = parts[1];
            (string Category, int Days)? rule = name switch
            {
                "Application" => ("Application Log", policy.ApplicationLogDays),
                "Inspection" => ("Inspection Log", policy.InspectionLogDays),
                "Camera" => ("Camera Log", policy.CameraLogDays),
                "Communication" => ("Communication Log", policy.CommunicationLogDays),
                "Alarm" => ("Alarm Log", policy.AlarmLogDays),
                _ => null
            };
            if (rule is not { } selected || Path.GetExtension(path) != ".txt") return false;
            string stem = Path.GetFileNameWithoutExtension(path);
            string prefix = name + "-";
            if (!stem.StartsWith(prefix, StringComparison.Ordinal) ||
                !DateTime.TryParseExact(stem[prefix.Length..], "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime date))
                return false;
            candidate = new(relative, selected.Category, DateTime.SpecifyKind(date.Date, DateTimeKind.Utc),
                selected.Days, $"rolling 檔名日期超過保留期限 {selected.Days.ToString(CultureInfo.InvariantCulture)} 天。");
            return true;
        }
        return false;
    }

    /// <summary>檢查候選日期是否已過保留期限，並讀取當下檔案大小與 UTC 寫入時間加入計畫。</summary>
    private static void AddExpiredCandidate(string root, string path, CleanupCandidate candidate,
        DateTimeOffset now, List<CleanupPlanItem> items, List<string> notes)
    {
        if (!IsExpired(candidate, now) || !File.Exists(path)) return;
        try
        {
            var info = new FileInfo(path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return;
            items.Add(new(ToArchivePath(Path.GetRelativePath(root, path)), candidate.Category, info.Length,
                info.LastWriteTimeUtc, candidate.Reason));
        }
        catch (Exception ex) when (IsFileAccessFailure(ex))
        {
            notes.Add($"無法讀取清理候選 {candidate.RelativePath}，已保留：{ex.Message}");
        }
    }

    /// <summary>依 UTC 日期語義與政策天數判斷檔案是否已到清理期限。</summary>
    private static bool IsExpired(CleanupCandidate candidate, DateTimeOffset nowUtc)
    {
        try { return candidate.SemanticDateUtc.AddDays(candidate.RetentionDays) <= nowUtc.UtcDateTime; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    /// <summary>檢查策略天數為 1 到 36500 天，避免無界期限或無意設定零天。</summary>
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
            throw new ArgumentOutOfRangeException(nameof(policy), "Log 保留天數須為 1 至 36500，影像保留天數須為 0 至 36500。");
    }

    /// <summary>驗證自動備份時間、目的地與保留份數在 XML 保存及執行時均可使用。</summary>
    private static void ValidateSettings(MaintenanceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings.RetentionPolicy);
        ValidatePolicy(settings.RetentionPolicy);
        if (settings.AutomaticBackupRetentionCount is < 1 or > 3650)
            throw new ArgumentOutOfRangeException(nameof(settings), "自動備份保留份數必須介於 1 至 3650。");
        if (!settings.AutomaticBackupEnabled) return;
        if (string.IsNullOrWhiteSpace(settings.AutomaticBackupDirectory) ||
            !Path.IsPathFullyQualified(settings.AutomaticBackupDirectory))
            throw new ArgumentException("啟用自動備份時必須指定完整的本機目的資料夾路徑。", nameof(settings));
        string full = Path.GetFullPath(settings.AutomaticBackupDirectory);
        string driveRoot = Path.GetPathRoot(full) ?? "";
        if (driveRoot.Length != 3 || driveRoot[1] != ':')
            throw new ArgumentException("自動備份目的地必須位於本機磁碟。", nameof(settings));
    }

    /// <summary>以 invariant culture 讀取指定的整數保留政策 XML 屬性。</summary>
    private static int ParseSettingInt(XElement element, string name)
    {
        if (!int.TryParse(RequiredAttribute(element, name), NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            throw new InvalidDataException($"維護設定 {name} 不是有效整數。");
        return value;
    }

    /// <summary>將自動備份設定序列化為 UTF-8 無 BOM、InvariantCulture 的 XML 文件。</summary>
    private static byte[] SerializeSettings(MaintenanceSettings settings)
    {
        var document = new XDocument(
            new XComment("VisionPro 資料維護設定；每日備份時間使用本機時區。"),
            new XElement("MaintenanceSettings",
                new XAttribute("format", "1"),
                new XElement("AutomaticBackup",
                    new XAttribute("enabled", XmlConvert.ToString(settings.AutomaticBackupEnabled)),
                    new XAttribute("localTime", settings.AutomaticBackupLocalTime.ToString("HH:mm", CultureInfo.InvariantCulture)),
                    new XAttribute("destinationDirectory", settings.AutomaticBackupDirectory),
                    new XAttribute("retentionCount", settings.AutomaticBackupRetentionCount.ToString(CultureInfo.InvariantCulture))),
                new XElement("RetentionPolicy",
                    new XAttribute("applicationLogDays", settings.RetentionPolicy.ApplicationLogDays.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("inspectionLogDays", settings.RetentionPolicy.InspectionLogDays.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("cameraLogDays", settings.RetentionPolicy.CameraLogDays.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("communicationLogDays", settings.RetentionPolicy.CommunicationLogDays.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("alarmLogDays", settings.RetentionPolicy.AlarmLogDays.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("auditLogDays", settings.RetentionPolicy.AuditLogDays.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("okImageDays", settings.RetentionPolicy.OkImageDays.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("ngImageDays", settings.RetentionPolicy.NgImageDays.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("inspectionCsvDays", settings.RetentionPolicy.InspectionCsvDays.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("measurementCsvDays", settings.RetentionPolicy.MeasurementCsvDays.ToString(CultureInfo.InvariantCulture)))));
        using var buffer = new MemoryStream();
        using (var writer = XmlWriter.Create(buffer, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false, true),
            Indent = true,
            NewLineChars = "\n",
            CloseOutput = false
        }))
            document.Save(writer);
        return buffer.ToArray();
    }

    /// <summary>只刪除 manifest 可識別的超額應用程式備份，並保留及回報其他同名 ZIP。</summary>
    private static List<string> PruneAutomaticBackups(string directory, int retentionCount, string currentArchive)
    {
        var problems = new List<string>();
        var files = new List<(string Path, DateTime Day)>();
        try
        {
            foreach (string path in Directory.EnumerateFiles(directory, "VisionPro-data-*.zip"))
            {
                string stem = Path.GetFileNameWithoutExtension(path);
                if (!DateTime.TryParseExact(stem, "'VisionPro-data-'yyyyMMdd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out DateTime day))
                {
                    problems.Add($"{Path.GetFileName(path)} — 非應用程式備份，未清理（檔名日期格式無效）。");
                    continue;
                }
                if (!TryVerifyApplicationBackupManifest(path, out string validationReason))
                {
                    problems.Add($"{Path.GetFileName(path)} — {validationReason}");
                    continue;
                }
                files.Add((path, day.Date));
            }
        }
        catch (Exception ex) when (IsFileAccessFailure(ex))
        {
            problems.Add($"無法列舉自動備份資料夾：{ex.Message}");
            return problems;
        }

        var ordered = files.OrderByDescending(item =>
                string.Equals(item.Path, currentArchive, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(item => item.Day)
            .ToArray();
        foreach (var old in ordered.Skip(retentionCount))
        {
            try
            {
                EnsureNoReparsePoints(old.Path);
                using (new FileStream(old.Path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                File.Delete(old.Path);
            }
            catch (Exception ex) when (IsFileAccessFailure(ex))
            {
                problems.Add($"無法清除舊自動備份 {Path.GetFileName(old.Path)}（可能被鎖定）：" + ex.Message);
            }
        }
        return problems;
    }

    /// <summary>只讀 ZIP 中央目錄與單一 manifest.xml，確認檔案屬於本應用程式備份。</summary>
    private static bool TryVerifyApplicationBackupManifest(string path, out string reason)
    {
        try
        {
            EnsureNoReparsePoints(path);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            ZipArchiveEntry[] manifests = zip.Entries
                .Where(entry => string.Equals(entry.FullName, ManifestEntryName, StringComparison.Ordinal))
                .ToArray();
            if (manifests.Length != 1 || manifests[0].Length is <= 0 or > MaximumManifestBytes)
            {
                reason = "非應用程式備份，未清理。";
                return false;
            }

            using Stream input = manifests[0].Open();
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumManifestBytes,
                MaxCharactersFromEntities = 0
            });
            XElement manifest = XDocument.Load(reader).Root!;
            if (manifest.Name != "DataRootBackup" || (string?)manifest.Attribute("format") != "1")
            {
                reason = "非應用程式備份，未清理。";
                return false;
            }
            reason = "";
            return true;
        }
        catch (Exception ex) when (IsArchiveFailure(ex))
        {
            reason = $"非應用程式備份，未清理（無法驗證 manifest：{ex.Message}）。";
            return false;
        }
    }

    /// <summary>記錄自動備份保留清理失敗的警告，並在記錄器異常時寫入 Trace。</summary>
    private static void WriteAutomaticBackupWarning(string message)
    {
        try { AppLog.For("Application", nameof(DataMaintenance), "AUTO_BACKUP_RETENTION").Warning("{Reason}", message); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceError("VisionPro automatic backup warning: {0}; {1}", message, ex);
        }
    }

    /// <summary>將自動備份失敗寫入 Application Log，確保呼叫端也會收到錯誤文字。</summary>
    private static void WriteAutomaticBackupFailure(Exception error)
    {
        try { AppLog.For("Application", nameof(DataMaintenance), "AUTO_BACKUP_FAILED").Error(error, "全資料根自動備份失敗"); }
        catch (Exception logError) when (logError is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceError("VisionPro automatic backup failed: {0}; log error: {1}", error, logError);
        }
    }

    /// <summary>辨識全根備份中需要重試且在持續變動時標為 volatile 的正式稽核鏈檔。</summary>
    private static bool IsAuditChainPath(string relative) =>
        string.Equals(relative, "Config/Users.audit.log", StringComparison.OrdinalIgnoreCase);

    /// <summary>依大小與 UTC 最後寫入時間確認並將已授權相對路徑解析到資料根內。</summary>
    private static bool TryResolvePlanPath(string root, string relative, out string path)
    {
        path = "";
        try
        {
            ValidateArchivePath(relative);
            path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            return IsWithinDirectory(root, path);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>確認候選完整路徑嚴格位於指定目錄子樹內。</summary>
    private static bool IsWithinDirectory(string directory, string path)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string full = Path.GetFullPath(path);
        string prefix = root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>拒絕互為祖先或相同的路徑，確保還原位置與作用中資料根隔離。</summary>
    private static bool PathsOverlap(string left, string right) =>
        IsSameOrWithin(left, right) || IsSameOrWithin(right, left);

    /// <summary>比較兩個正規化路徑是否相同或位於同一目錄子樹。</summary>
    private static bool IsSameOrWithin(string path, string directory)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>確認指定路徑及其存在的祖先均非 symlink 或 junction。</summary>
    private static void EnsureNoReparsePoints(string path)
    {
        string full = Path.GetFullPath(path);
        string drive = Path.GetPathRoot(full) ?? throw new IOException("無法判定檔案系統根目錄。");
        string current = drive;
        CheckReparse(current);
        foreach (string segment in full[drive.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            CheckReparse(current);
        }
    }

    /// <summary>拒絕目前路徑元件自身為 reparse point。</summary>
    private static void CheckReparse(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException)
        {
            if (HasLinkTarget(path)) throw new IOException($"路徑包含 symlink 或 junction：{path}");
            return;
        }
        catch (DirectoryNotFoundException)
        {
            if (HasLinkTarget(path)) throw new IOException($"路徑包含 symlink 或 junction：{path}");
            return;
        }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"路徑包含 symlink 或 junction：{path}");
    }

    /// <summary>在一般 Exists API 將斷裂連結視為不存在時，檢查其 LinkTarget。</summary>
    private static bool HasLinkTarget(string path) =>
        new FileInfo(path).LinkTarget is not null || new DirectoryInfo(path).LinkTarget is not null;

    /// <summary>判斷檔案或資料夾是否具有 reparse point 屬性。</summary>
    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// <summary>辨識不納入全根備份的輸出檔、鎖檔、暫存檔與受保護備份項目。</summary>
    private static string? ExpectedBackupExclusion(string relative, string fullPath,
        string destination, string temporary)
    {
        string full = Path.GetFullPath(fullPath);
        if ((!string.IsNullOrEmpty(destination) &&
                string.Equals(full, destination, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(temporary) &&
                string.Equals(full, temporary, StringComparison.OrdinalIgnoreCase)))
            return "目前備份輸出 ZIP 或其原子暫存檔不納入備份。";
        string fileName = Path.GetFileName(fullPath);
        if (fileName.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".lock.txt", StringComparison.OrdinalIgnoreCase))
            return "鎖定檔依備份排除規則略過。";
        if (fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".stage", StringComparison.OrdinalIgnoreCase))
            return "原子寫入或復原暫存檔依備份排除規則略過。";
        string[] parts = relative.Split('/');
        if (parts.Length > 1 && string.Equals(parts[0], "Backup", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetExtension(fullPath), ".zip", StringComparison.OrdinalIgnoreCase))
            return "Backup 目錄中的 ZIP 依備份排除規則略過。";
        if (parts.Length > 1 && string.Equals(parts[0], "Recovery", StringComparison.OrdinalIgnoreCase) &&
            parts.Skip(1).Any(IsRecoveryTemporaryName))
            return "Recovery 中間檔或還原暫存項目依備份排除規則略過。";
        return null;
    }

    /// <summary>依路徑或已記錄原因辨識舊 manifest 中的設計排除項目。</summary>
    private static bool IsExpectedBackupSkip(string relative, string reason) =>
        reason.Contains("reparse point 依安全規則不納入備份", StringComparison.Ordinal) ||
        reason.Contains("reparse point 不納入備份", StringComparison.Ordinal) ||
        ExpectedBackupExclusion(relative, Path.Combine("legacy", relative.Replace('/', Path.DirectorySeparatorChar)),
            "", "") is not null;

    /// <summary>辨識 Recovery 下以暫存副檔名或名稱標示的中間檔及中間資料夾。</summary>
    private static bool IsRecoveryTemporaryName(string name) =>
        name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".stage", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(".restore-", StringComparison.OrdinalIgnoreCase);

    /// <summary>將平台相對路徑轉成 manifest 使用的正斜線格式。</summary>
    private static string ToArchivePath(string path) => path.Replace('\\', '/');

    /// <summary>計算一般檔案的 SHA-256，並以唯讀分享模式開啟。</summary>
    private static string HashFile(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    /// <summary>識別資料檔或 ZIP 驗證期間應轉為報告的檔案系統錯誤。</summary>
    private static bool IsFileAccessFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException;

    /// <summary>識別 ZIP 結構、XML、安全路徑及檔案讀取錯誤。</summary>
    private static bool IsArchiveFailure(Exception error) =>
        IsFileAccessFailure(error) || error is InvalidDataException or XmlException or ArgumentException or
            NotSupportedException or FormatException or OverflowException;
}
