using System.Globalization;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro;

/// <summary>驗證備份略過分類、路徑隔離、自動保留、還原及影像 pruned 流程。</summary>
internal static class MaintenanceVerification
{
    /// <summary>在隔離資料根執行維護與資料安全回歸，任一不符即丟出例外。</summary>
    internal static void Run(string root)
    {
        string testRoot = Path.Combine(Path.GetFullPath(root), "case-" + Guid.NewGuid().ToString("N"));
        string dataRoot = Path.Combine(testRoot, "VisionPro");
        Directory.CreateDirectory(testRoot);
        VerifyPrimarySafetyRegressions(testRoot, DataMaintenance.DefaultRetentionPolicy,
            DateTimeOffset.UtcNow);
        Directory.CreateDirectory(dataRoot);
        string config = Path.Combine(dataRoot, "Config");
        string backupDirectory = Path.Combine(dataRoot, "Backup");
        string recovery = Path.Combine(dataRoot, "Recovery");
        string recipes = Path.Combine(dataRoot, "Recipes", "drafts");
        string calibration = Path.Combine(dataRoot, "Calibration");
        string licenses = Path.Combine(dataRoot, "Licenses");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(backupDirectory);
        Directory.CreateDirectory(Path.Combine(recovery, "Requests"));
        Directory.CreateDirectory(recipes);
        Directory.CreateDirectory(calibration);
        Directory.CreateDirectory(licenses);
        File.WriteAllText(Path.Combine(config, "Users.xml"), "<security />", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(config, "Users.audit.log"), "audit chain line\r\n", new UTF8Encoding(false));
        string[] protectedAuditPaths =
        [
            "Users.xml.tmp", "Users.xml.lock", "Users.audit.log.tmp", "Users.audit.log.lock",
            "Users-audit.csv", "Users-audit.csv.tmp", "Users-audit.csv.lock"
        ];
        foreach (string name in protectedAuditPaths)
            File.WriteAllText(Path.Combine(config, name), "protected audit fixture", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(config, "exclusive.locked"), "locked payload", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(recipes, "draft.recipe.xml"), "<recipe />", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(calibration, "calibration.xml"), "<calibration />", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(licenses, "license.xml"), "<license />", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(recovery, "Requests", Guid.NewGuid().ToString("N") + ".xml"), "<request />");
        File.WriteAllText(Path.Combine(recovery, "working.tmp"), "temporary");
        File.WriteAllText(Path.Combine(backupDirectory, "previous.zip"), "old backup");

        DateTimeOffset now = DateTimeOffset.UtcNow;
        RetentionPolicy defaults = DataMaintenance.DefaultRetentionPolicy;
        string[] logNames = ["Application", "Inspection", "Camera", "Communication", "Alarm", "Audit"];
        int[] retention = [defaults.ApplicationLogDays, defaults.InspectionLogDays, defaults.CameraLogDays,
            defaults.CommunicationLogDays, defaults.AlarmLogDays, defaults.AuditLogDays];
        var oldLogPaths = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < logNames.Length; index++)
        {
            string name = logNames[index];
            DateTime date = now.UtcDateTime.Date.AddDays(-retention[index] - 2);
            string directory = Path.Combine(dataRoot, "Logs", name);
            Directory.CreateDirectory(directory);
            string oldPath = Path.Combine(directory, name + "-" + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".txt");
            File.WriteAllText(oldPath, "expired log", new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(oldPath, date);
            oldLogPaths[name] = oldPath;
            string freshPath = Path.Combine(directory, name + "-" + now.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".txt");
            File.WriteAllText(freshPath, "current log", new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(freshPath, now.UtcDateTime);
        }
        string alarmAt365Days = Path.Combine(dataRoot, "Logs", "Alarm",
            "Alarm-" + now.UtcDateTime.Date.AddDays(-365).ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".txt");
        string alarmAt364Days = Path.Combine(dataRoot, "Logs", "Alarm",
            "Alarm-" + now.UtcDateTime.Date.AddDays(-364).ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".txt");
        File.WriteAllText(alarmAt365Days, "alarm at retention boundary", new UTF8Encoding(false));
        File.WriteAllText(alarmAt364Days, "alarm before retention boundary", new UTF8Encoding(false));

        string resultRoot = Path.Combine(dataRoot, "Results");
        var repository = new ResultRepository(resultRoot);
        byte[] sourceBytes = [0x41, 0x42, 0x43, 0x44, 0x45, 0x46];
        byte[] overlayBytes = [0x89, 0x50, 0x4E, 0x47, 0x00, 0x01];
        Guid okExpiredId = InsertResult(repository, now.AddDays(-9), InspectionStatus.OK, sourceBytes, overlayBytes);
        Guid okAtBoundaryId = InsertResult(repository, now.AddDays(-7), InspectionStatus.OK, sourceBytes, overlayBytes);
        Guid okBeforeBoundaryId = InsertResult(repository, now.AddDays(-7).AddSeconds(1), InspectionStatus.OK, sourceBytes, overlayBytes);
        Guid ng179Id = InsertResult(repository, now.AddDays(-179), InspectionStatus.NG, sourceBytes, overlayBytes);
        Guid ngAtBoundaryId = InsertResult(repository, now.AddDays(-180), InspectionStatus.NG, sourceBytes, overlayBytes);
        Guid ngBeforeBoundaryId = InsertResult(repository, now.AddDays(-180).AddSeconds(1), InspectionStatus.NG, sourceBytes, overlayBytes);
        Guid ng181Id = InsertResult(repository, now.AddDays(-181), InspectionStatus.NG, sourceBytes, overlayBytes);
        Guid errorId = InsertResult(repository, now.AddDays(-400), InspectionStatus.ERROR, sourceBytes, overlayBytes);
        Guid stillPresentId = InsertResult(repository, now.AddDays(-5), InspectionStatus.OK, sourceBytes, overlayBytes);
        Guid lockedId = InsertResult(repository, now.AddDays(-12), InspectionStatus.OK, sourceBytes, overlayBytes);
        Guid corruptId = InsertResult(repository, now.AddDays(-20), InspectionStatus.OK, sourceBytes, overlayBytes);

        string archive = Path.Combine(backupDirectory, "manual-full-root.zip");
        BackupReport backupReport;
        using (new FileStream(Path.Combine(config, "exclusive.locked"), FileMode.Open,
            FileAccess.ReadWrite, FileShare.None))
            backupReport = DataMaintenance.CreateBackup(dataRoot, archive);
        Require(backupReport.Skipped.Any(item => item.RelativePath == "Config/exclusive.locked"),
            "獨占鎖定檔未列入 skipped 回報。");
        Require(backupReport.FileCount > 0 && backupReport.TotalBytes > 0 &&
            backupReport.ManifestSha256.Length == 64, "全根備份報告缺少檔案數、位元組或 manifest 雜湊。");

        byte[] usersXml = File.ReadAllBytes(Path.Combine(config, "Users.xml"));
        using (var zip = ZipFile.OpenRead(archive))
        {
            ZipArchiveEntry manifestEntry = zip.GetEntry(DataMaintenance.ManifestEntryName)
                ?? throw new InvalidDataException("全根備份缺少 manifest.xml。");
            byte[] manifestBytes = ReadAll(manifestEntry);
            Require(Convert.ToHexString(SHA256.HashData(manifestBytes)) == backupReport.ManifestSha256,
                "備份報告的 manifest SHA-256 與實際 XML 不同。");
            XElement manifest = ReadXml(manifestBytes);
            XElement users = manifest.Element("Files")!.Elements("File")
                .Single(item => (string?)item.Attribute("path") == "Config/Users.xml");
            ZipArchiveEntry usersEntry = zip.GetEntry("data/Config/Users.xml")
                ?? throw new InvalidDataException("備份缺少 Config/Users.xml。");
            Require((string?)users.Attribute("length") == usersXml.LongLength.ToString(CultureInfo.InvariantCulture) &&
                (string?)users.Attribute("sha256") == Convert.ToHexString(SHA256.HashData(usersXml)) &&
                ReadAll(usersEntry).SequenceEqual(usersXml), "manifest 長度或雜湊與來源 Config/Users.xml 不符。");
            Require(zip.GetEntry("data/Config/Users.audit.log") is not null,
                "完整資料根備份未包含 K07 稽核鏈 Users.audit.log。");
            Require(zip.GetEntry("data/Recipes/drafts/draft.recipe.xml") is not null &&
                zip.GetEntry("data/Calibration/calibration.xml") is not null &&
                zip.GetEntry("data/Licenses/license.xml") is not null,
                "全根備份缺少 Recipe、Calibration 或 License 資料。");
            Require(zip.GetEntry("data/Backup/previous.zip") is null &&
                zip.GetEntry("data/Recovery/working.tmp") is null &&
                zip.GetEntry("data/Recovery/Requests/" + Directory.GetFiles(Path.Combine(recovery, "Requests")).Select(Path.GetFileName).Single()) is not null,
                "Backup ZIP 遞迴或 Recovery 暫存排除／正式 journal 備份不正確。");
            XElement skipped = manifest.Element("Skipped")!.Elements("Item")
                .Single(item => (string?)item.Attribute("path") == "Config/exclusive.locked");
            Require(!string.IsNullOrWhiteSpace((string?)skipped.Attribute("reason")),
                "manifest skipped 項目缺少鎖定原因。");
        }
        Require(DataMaintenance.VerifyBackup(archive).IsValid, "完整備份 ZIP 重新 SHA-256 驗證失敗。");
        VerifyReparseRestoreIsolation(Path.Combine(testRoot, "restore-reparse-regression"), archive, dataRoot);

        string volatileArchive = Path.Combine(backupDirectory, "volatile-audit.zip");
        int auditCopyAttempts = 0;
        BackupReport volatileReport = DataMaintenance.CreateBackupForVerification(dataRoot, volatileArchive,
            (path, attempt) =>
            {
                if (!string.Equals(Path.GetRelativePath(dataRoot, path).Replace('\\', '/'),
                    "Config/Users.audit.log", StringComparison.Ordinal))
                    return false;
                auditCopyAttempts++;
                return true;
            });
        using (var zip = ZipFile.OpenRead(volatileArchive))
        {
            XElement manifest = ReadXml(ReadAll(zip.GetEntry(DataMaintenance.ManifestEntryName)!));
            XElement audit = manifest.Element("Files")!.Elements("File")
                .Single(item => (string?)item.Attribute("path") == "Config/Users.audit.log");
            byte[] content = ReadAll(zip.GetEntry("data/Config/Users.audit.log")!);
            Require(auditCopyAttempts == 2 && (string?)audit.Attribute("volatile") == "true" &&
                (string?)audit.Attribute("sha256") == Convert.ToHexString(SHA256.HashData(content)) &&
                DataMaintenance.VerifyBackup(volatileArchive).IsValid &&
                volatileReport.Skipped.All(item => item.RelativePath != "Config/Users.audit.log"),
                "持續變動的稽核檔未重試並以 volatile 標記實際複製位元組。");
        }

        string damagedArchive = Path.Combine(testRoot, "tampered.zip");
        File.Copy(archive, damagedArchive);
        using (var zip = ZipFile.Open(damagedArchive, ZipArchiveMode.Update))
        {
            ZipArchiveEntry entry = zip.GetEntry("data/Config/Users.xml")!;
            entry.Delete();
            ZipArchiveEntry altered = zip.CreateEntry("data/Config/Users.xml");
            using var output = altered.Open();
            output.Write("<security tampered=\"true\" />"u8);
        }
        Require(!DataMaintenance.VerifyBackup(damagedArchive).IsValid,
            "竄改 ZIP 項目後仍通過 manifest SHA-256 驗證。");

        string restored = Path.Combine(testRoot, "restored-root");
        RestoreReport restoreReport = DataMaintenance.RestoreBackup(archive, restored, dataRoot);
        Require(restoreReport.FileCount == backupReport.FileCount &&
            File.ReadAllBytes(Path.Combine(restored, "Config", "Users.xml")).SequenceEqual(usersXml) &&
            !File.Exists(Path.Combine(restored, "Config", "exclusive.locked")),
            "全根備份還原內容或 skipped 檔案行為不正確。");
        string notEmpty = Path.Combine(testRoot, "not-empty");
        Directory.CreateDirectory(notEmpty);
        File.WriteAllText(Path.Combine(notEmpty, "keep.txt"), "must remain");
        ExpectFailure(() => DataMaintenance.RestoreBackup(archive, notEmpty, dataRoot),
            "全根還原允許覆寫非空目錄。");

        string slipArchive = Path.Combine(testRoot, "zip-slip.zip");
        using (var zip = ZipFile.Open(slipArchive, ZipArchiveMode.Create))
        {
            using (var manifestStream = zip.CreateEntry("manifest.xml").Open())
                manifestStream.Write(Encoding.UTF8.GetBytes(
                    $"<DataRootBackup format=\"1\" createdUtc=\"{DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)}\"><Files /><Skipped /></DataRootBackup>"));
            using var slip = zip.CreateEntry("../outside.txt").Open();
            slip.Write("escape"u8);
        }
        ExpectFailure(() => DataMaintenance.RestoreBackup(slipArchive,
            Path.Combine(testRoot, "slip-target"), dataRoot), "ZIP Slip 路徑未被拒絕。");

        var settings = new MaintenanceSettings
        {
            AutomaticBackupEnabled = true,
            AutomaticBackupLocalTime = TimeOnly.MinValue,
            AutomaticBackupDirectory = backupDirectory,
            AutomaticBackupRetentionCount = 14,
            RetentionPolicy = defaults
        };
        DataMaintenance.SaveMaintenanceSettings(dataRoot, settings);
        MaintenanceSettings loadedSettings = DataMaintenance.LoadMaintenanceSettings(dataRoot);
        Require(loadedSettings.AutomaticBackupEnabled &&
            loadedSettings.AutomaticBackupLocalTime == TimeOnly.MinValue &&
            loadedSettings.AutomaticBackupDirectory == backupDirectory &&
            loadedSettings.AutomaticBackupRetentionCount == 14 &&
            loadedSettings.RetentionPolicy == defaults &&
            File.Exists(Path.Combine(config, "Maintenance.xml")),
            "XML 自動備份或保留期限設定未原子保存／正確往返。");
        AutomaticBackupResult automatic = DataMaintenance.RunAutomaticBackupIfNeeded(dataRoot, loadedSettings, now);
        AutomaticBackupResult duplicateAutomatic = DataMaintenance.RunAutomaticBackupIfNeeded(dataRoot, loadedSettings, now);
        Require(automatic.Executed && automatic.Succeeded && automatic.Backup is not null &&
            !duplicateAutomatic.Executed && duplicateAutomatic.Succeeded &&
            duplicateAutomatic.Reason.Contains("已存在", StringComparison.Ordinal) &&
            DataMaintenance.VerifyBackup(automatic.ArchivePath!).IsValid,
            "每日自動備份未完成或非冪等。");
        VerifyAutomaticBackupRetention(Path.Combine(testRoot, "automatic-retention-regression"), now);

        CleanupPlan logPlan = DataMaintenance.Plan(dataRoot, defaults, now);
        Require(logPlan.Items.Count > 0 && logPlan.Items.All(item => item.RelativePath.StartsWith("Logs/", StringComparison.Ordinal)) &&
            logPlan.Items.Any(item => item.RelativePath == Path.GetRelativePath(dataRoot, alarmAt365Days).Replace('\\', '/')) &&
            logPlan.Items.All(item => item.RelativePath != Path.GetRelativePath(dataRoot, alarmAt364Days).Replace('\\', '/')) &&
            logPlan.Items.All(item => item.Category != "Audit Log") &&
            logPlan.Items.All(item => !item.RelativePath.StartsWith("Config/", StringComparison.Ordinal) &&
                !item.RelativePath.StartsWith("Recipes/", StringComparison.Ordinal) &&
                !item.RelativePath.StartsWith("Licenses/", StringComparison.Ordinal) &&
                !item.RelativePath.StartsWith("Calibration/", StringComparison.Ordinal) &&
                !item.RelativePath.StartsWith("Recovery/", StringComparison.Ordinal)),
            "Log 清理計畫包含稽核、保護目錄或非日誌類別。");
        string changedLog = oldLogPaths["Inspection"];
        string lockedLog = oldLogPaths["Alarm"];
        string freshUnplanned = Path.Combine(dataRoot, "Logs", "Application", "Application-20000101.txt");
        File.WriteAllText(freshUnplanned, "added after preview");
        File.SetLastWriteTimeUtc(freshUnplanned, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.AppendAllText(changedLog, "changed after preview");
        File.SetLastWriteTimeUtc(changedLog, now.UtcDateTime);
        CleanupReport logReport;
        using (new FileStream(lockedLog, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            logReport = DataMaintenance.Apply(logPlan);
        Require(logReport.Results.Any(item => item.Deleted) &&
            logReport.Results.Any(item => item.RelativePath == Path.GetRelativePath(dataRoot, lockedLog).Replace('\\', '/') && !item.Deleted) &&
            logReport.Results.Any(item => item.RelativePath == Path.GetRelativePath(dataRoot, changedLog).Replace('\\', '/') && !item.Deleted) &&
            File.Exists(lockedLog) && File.Exists(changedLog) && File.Exists(freshUnplanned) &&
            !File.Exists(oldLogPaths["Application"]) && File.Exists(oldLogPaths["Audit"]) &&
            !File.Exists(alarmAt365Days) && File.Exists(alarmAt364Days) &&
            File.Exists(Path.Combine(config, "Users.xml")) && File.Exists(Path.Combine(config, "Users.audit.log")) &&
            protectedAuditPaths.All(name => File.Exists(Path.Combine(config, name))) &&
            File.Exists(Path.Combine(recipes, "draft.recipe.xml")) &&
            File.Exists(Path.Combine(calibration, "calibration.xml")) &&
            File.Exists(Path.Combine(licenses, "license.xml")) &&
            File.Exists(Directory.GetFiles(Path.Combine(recovery, "Requests")).Single()),
            "清理未遵守 365 天界線，或誤刪鎖定、變動、計畫外或 Audit 檔案。");

        string imageOnlyRecord = ResultPath(resultRoot, now.AddDays(-5), InspectionStatus.OK, stillPresentId);
        string sourceForMarker = Path.Combine(imageOnlyRecord, "Source.bin");
        string overlayForMarker = Path.Combine(imageOnlyRecord, "Overlay.png");
        MarkPrunedButKeepImages(Path.Combine(imageOnlyRecord, "Manifest.xml"), ["Source.bin", "Overlay.png"], now);
        repository.CheckHealth();
        Require(repository.ReadSource(stillPresentId) is null && repository.ReadOverlay(stillPresentId) is null &&
            File.Exists(sourceForMarker) && File.Exists(overlayForMarker),
            "Manifest 已標記而影像仍在磁碟時未容忍，或 ReadBlob 未回傳 null。");

        string unmarkedRecord = ResultPath(resultRoot, now.AddDays(-9), InspectionStatus.OK, okExpiredId);
        string unmarkedSource = Path.Combine(unmarkedRecord, "Source.bin");
        byte[] retainedSource = File.ReadAllBytes(unmarkedSource);
        File.Delete(unmarkedSource);
        ExpectFailure(() => repository.ReadSource(okExpiredId), "Manifest 無 pruned 標記但影像缺失仍可讀取。");
        File.WriteAllBytes(unmarkedSource, retainedSource);

        byte[] recordBytes = File.ReadAllBytes(Path.Combine(unmarkedRecord, "Record.xml"));
        byte[] inspectionCsvBytes = File.ReadAllBytes(Path.Combine(unmarkedRecord, "Inspection.csv"));
        byte[] measurementCsvBytes = File.ReadAllBytes(Path.Combine(unmarkedRecord, "Measurements.csv"));
        string corruptRecord = ResultPath(resultRoot, now.AddDays(-20), InspectionStatus.OK, corruptId);
        byte[] corruptOriginal = File.ReadAllBytes(Path.Combine(corruptRecord, "Record.xml"));
        ImageRetentionPlan imagePlan = ResultImageRetention.Plan(dataRoot, defaults, now);
        Require(imagePlan.Records.Any(item => item.RequestId == okExpiredId) &&
            imagePlan.Records.Any(item => item.RequestId == okAtBoundaryId) &&
            !imagePlan.Records.Any(item => item.RequestId == okBeforeBoundaryId) &&
            imagePlan.Records.Any(item => item.RequestId == ng181Id) &&
            imagePlan.Records.Any(item => item.RequestId == ngAtBoundaryId) &&
            !imagePlan.Records.Any(item => item.RequestId == ngBeforeBoundaryId) &&
            !imagePlan.Records.Any(item => item.RequestId == ng179Id) &&
            !imagePlan.Records.Any(item => item.RequestId == errorId) &&
            !imagePlan.Records.Any(item => item.RequestId == stillPresentId) &&
            imagePlan.Days.Any(day => day.RecordCount > 0 && day.ImageBytes > 0),
            "OK/NG 影像計畫的期限邊界、ERROR 保護或逐日統計不正確。");
        VerifyStorageLockTimeout(Path.Combine(testRoot, "storage-lock-case"), defaults, now,
            sourceBytes, overlayBytes);
        File.WriteAllText(Path.Combine(corruptRecord, "Record.xml"), "<broken />", new UTF8Encoding(false));

        string lockedRecord = ResultPath(resultRoot, now.AddDays(-12), InspectionStatus.OK, lockedId);
        string lockedImage = Path.Combine(lockedRecord, "Source.bin");
        ImageRetentionApplyReport imageReport;
        using (new FileStream(lockedImage, FileMode.Open, FileAccess.Read, FileShare.Read))
            imageReport = ResultImageRetention.Apply(imagePlan, VisionPro.Security.SecurityRole.Administrator);
        Require(imageReport.Results.Any(item => item.RequestId == corruptId && item.Skipped.Count > 0) &&
            File.ReadAllText(Path.Combine(corruptRecord, "Record.xml")) == "<broken />" &&
            imageReport.Results.Any(item => item.RequestId == lockedId && item.Skipped.Count > 0) &&
            File.Exists(lockedImage) && imageReport.ImagesDeleted > 0,
            "影像清理未保留損毀紀錄或被鎖定檔案，或沒有刪除到期影像。");
        ExpectFailure(() => ResultImageRetention.Apply(imagePlan, VisionPro.Security.SecurityRole.Engineer),
            "非 Administrator 成功套用影像清理。");
        File.WriteAllBytes(Path.Combine(corruptRecord, "Record.xml"), corruptOriginal);

        string ng179Record = ResultPath(resultRoot, now.AddDays(-179), InspectionStatus.NG, ng179Id);
        string ngBoundaryRecord = ResultPath(resultRoot, now.AddDays(-180), InspectionStatus.NG, ngAtBoundaryId);
        string ngBeforeBoundaryRecord = ResultPath(resultRoot, now.AddDays(-180).AddSeconds(1), InspectionStatus.NG, ngBeforeBoundaryId);
        string ng181Record = ResultPath(resultRoot, now.AddDays(-181), InspectionStatus.NG, ng181Id);
        string okBoundaryRecord = ResultPath(resultRoot, now.AddDays(-7), InspectionStatus.OK, okAtBoundaryId);
        string okBeforeBoundaryRecord = ResultPath(resultRoot, now.AddDays(-7).AddSeconds(1), InspectionStatus.OK, okBeforeBoundaryId);
        string errorRecord = ResultPath(resultRoot, now.AddDays(-400), InspectionStatus.ERROR, errorId);
        Require(File.Exists(Path.Combine(ng179Record, "Source.bin")) &&
            !File.Exists(Path.Combine(ngBoundaryRecord, "Source.bin")) &&
            File.Exists(Path.Combine(ngBeforeBoundaryRecord, "Source.bin")) &&
            !File.Exists(Path.Combine(ng181Record, "Source.bin")) &&
            !File.Exists(Path.Combine(okBoundaryRecord, "Source.bin")) &&
            File.Exists(Path.Combine(okBeforeBoundaryRecord, "Source.bin")) &&
            File.Exists(Path.Combine(errorRecord, "Source.bin")) &&
            File.Exists(lockedImage) &&
            !File.Exists(Path.Combine(unmarkedRecord, "Source.bin")) &&
            File.Exists(Path.Combine(unmarkedRecord, "Record.xml")) &&
            new[] { okExpiredId, okAtBoundaryId, okBeforeBoundaryId, ng179Id, ngAtBoundaryId,
                ngBeforeBoundaryId, ng181Id, errorId, stillPresentId, lockedId, corruptId }
                .All(id => File.Exists(Path.Combine(ResultPathForId(resultRoot, repository, id), "Record.xml"))) &&
            File.ReadAllBytes(Path.Combine(unmarkedRecord, "Record.xml")).SequenceEqual(recordBytes) &&
            File.ReadAllBytes(Path.Combine(unmarkedRecord, "Inspection.csv")).SequenceEqual(inspectionCsvBytes) &&
            File.ReadAllBytes(Path.Combine(unmarkedRecord, "Measurements.csv")).SequenceEqual(measurementCsvBytes),
            "OK 7 天、NG 180 天界線、ERROR、鎖定影像或永久保留的 Record/CSV 行為不符。");
        repository.CheckHealth();
        Require(repository.Query(new ResultRepository.Filter(RequestId: okExpiredId)).Single().RequestId == okExpiredId &&
            repository.ReadSource(okExpiredId) is null && repository.ReadOverlay(okExpiredId) is null,
            "影像清理後結果查詢、Record 載入或 pruned ReadBlob 回傳不正確。");

        string postRetentionArchive = Path.Combine(backupDirectory, "after-image-retention.zip");
        DataMaintenance.CreateBackup(dataRoot, postRetentionArchive);
        string restoredDataRoot = Path.Combine(testRoot, "restored-after-image-retention");
        DataMaintenance.RestoreBackup(postRetentionArchive, restoredDataRoot, dataRoot);
        var restoredRepository = new ResultRepository(Path.Combine(restoredDataRoot, "Results"));
        restoredRepository.CheckHealth();
        Require(restoredRepository.ReadSource(okExpiredId) is null &&
            restoredRepository.Query(new ResultRepository.Filter(RequestId: okExpiredId)).Count == 1,
            "pruned 影像備份還原後健康檢查、查詢或 ReadSource 失敗。");

        DiskSpaceStatus disk = DataMaintenance.GetDiskSpaceStatus(dataRoot, long.MaxValue);
        Require(disk.IsWarning && disk.FreeBytes < disk.WarningThresholdBytes,
            "極大容量門檻沒有觸發磁碟警示。");
        Console.WriteLine("PASS data maintenance: full-root backup/restore, SHA-256, volatile audit, automatic backup idempotence, retention, pruned images, disk warning");
    }

    /// <summary>執行 junction 隔離及自動備份完整性回歸，保留每項明確結果。</summary>
    private static void VerifyPrimarySafetyRegressions(string testRoot, RetentionPolicy policy,
        DateTimeOffset now)
    {
        var failures = new List<string>();
        Run("junction", () => VerifyLogJunctionIsolation(Path.Combine(testRoot, "junction-regression"), policy, now));
        Run("partial backup", () =>
        {
            VerifyPartialAutomaticBackup(Path.Combine(testRoot, "partial-backup-regression"), now);
            return true;
        });
        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));

        void Run(string name, Func<bool> check)
        {
            try
            {
                if (check()) Console.WriteLine($"PASS safety regression: {name}");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                string failure = $"FAIL safety regression {name}: {ex.Message}";
                Console.WriteLine(failure);
                failures.Add(failure);
            }
        }
    }

    /// <summary>以 Logs junction 指向根外誘餌，檢查預覽與套用都不觸及外部檔案。</summary>
    private static bool VerifyLogJunctionIsolation(string testRoot, RetentionPolicy policy, DateTimeOffset now)
    {
        string dataRoot = Path.Combine(testRoot, "data");
        string outsideRoot = Path.Combine(testRoot, "outside");
        string junction = Path.Combine(dataRoot, "Logs");
        string outsideLogs = Path.Combine(outsideRoot, "Application");
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(outsideLogs);
        DateTime date = now.UtcDateTime.Date.AddDays(-policy.ApplicationLogDays - 2);
        string bait = Path.Combine(outsideLogs,
            "Application-" + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".txt");
        byte[] original = Encoding.UTF8.GetBytes("outside junction bait");
        File.WriteAllBytes(bait, original);
        File.SetLastWriteTimeUtc(bait, date);

        if (!TryCreateJunction(junction, outsideRoot, out string createOutput))
        {
            Console.WriteLine($"NOT_RUN: junction regression; cmd /c mklink /J failed: {createOutput}");
            return false;
        }

        try
        {
            CleanupPlan plan = DataMaintenance.Plan(dataRoot, policy, now);
            bool plannedOutsideLog = plan.Items.Any(item =>
                item.RelativePath.StartsWith("Logs/Application/", StringComparison.Ordinal));
            CleanupReport report = DataMaintenance.Apply(plan);
            bool baitUnchanged = File.Exists(bait) && File.ReadAllBytes(bait).SequenceEqual(original);
            Require(!plannedOutsideLog &&
                plan.Notes.Any(note => note.Contains("reparse", StringComparison.OrdinalIgnoreCase)) &&
                baitUnchanged &&
                report.Results.All(item => !item.Deleted),
                "Logs junction 外部誘餌進入清理計畫或被刪除，或缺少 reparse 略過原因。");
            return true;
        }
        finally
        {
            RemoveJunction(junction, outsideRoot);
        }
    }

    /// <summary>一般資料檔未能備份時標示失敗，獨占鎖定檔的預期略過仍成功。</summary>
    private static void VerifyPartialAutomaticBackup(string testRoot, DateTimeOffset now)
    {
        string dataRoot = Path.Combine(testRoot, "partial-data");
        string backupDirectory = Path.Combine(testRoot, "partial-backups");
        string config = Path.Combine(dataRoot, "Config");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(backupDirectory);
        string blockedPath = Path.Combine(config, "ordinary.dat");
        File.WriteAllText(blockedPath, "ordinary protected data", new UTF8Encoding(false));
        string lockPath = Path.Combine(config, "fixture.lock");
        File.WriteAllText(lockPath, "expected lock file", new UTF8Encoding(false));
        var settings = AutomaticSettings(backupDirectory);
        AutomaticBackupResult partial;
        using (new FileStream(blockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            partial = DataMaintenance.RunAutomaticBackupIfNeeded(dataRoot, settings, now);
        Require(!partial.Succeeded &&
            partial.Backup?.UnexpectedSkipCount == 1 && partial.Backup.ExpectedSkipCount == 1 &&
            partial.Reason.Contains("1 個檔案未能備份", StringComparison.Ordinal) &&
            partial.Problems.Any(problem => problem.StartsWith("Config/ordinary.dat — ", StringComparison.Ordinal)),
            "一般資料檔未能備份仍回報自動備份成功，或缺少相對路徑與原因。");
        AutomaticBackupResult existingPartial =
            DataMaintenance.RunAutomaticBackupIfNeeded(dataRoot, settings, now);
        Require(!existingPartial.Executed && !existingPartial.Succeeded &&
            existingPartial.UnexpectedSkipCount == 1 &&
            existingPartial.Problems.Any(problem => problem.StartsWith("Config/ordinary.dat — ", StringComparison.Ordinal)),
            "當日已有有效 ZIP 但包含非預期略過時仍回報成功。");

        string lockOnlyRoot = Path.Combine(testRoot, "lock-only-data");
        string lockOnlyBackupDirectory = Path.Combine(testRoot, "lock-only-backups");
        string lockOnlyConfig = Path.Combine(lockOnlyRoot, "Config");
        Directory.CreateDirectory(lockOnlyConfig);
        Directory.CreateDirectory(lockOnlyBackupDirectory);
        string onlyLock = Path.Combine(lockOnlyConfig, "State.lock.txt");
        File.WriteAllText(onlyLock, "expected lock file", new UTF8Encoding(false));
        AutomaticBackupResult expectedSkip;
        using (new FileStream(onlyLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            expectedSkip = DataMaintenance.RunAutomaticBackupIfNeeded(lockOnlyRoot,
                AutomaticSettings(lockOnlyBackupDirectory), now);
        Require(expectedSkip.Succeeded && expectedSkip.Backup is not null &&
            expectedSkip.ExpectedSkipCount == 1 && expectedSkip.UnexpectedSkipCount == 0 &&
            expectedSkip.Backup.Skipped.Single(item => item.RelativePath == "Config/State.lock.txt").Kind ==
                BackupSkipKind.Expected &&
            DataMaintenance.VerifyBackup(expectedSkip.ArchivePath!).ExpectedSkipCount == 1,
            "預期略過的鎖定檔使自動備份被標示失敗。");
    }

    /// <summary>驗證還原目的地、作用中資料根與備份資料根含 junction 時均拒絕。</summary>
    private static void VerifyReparseRestoreIsolation(string testRoot, string archive, string activeRoot)
    {
        Directory.CreateDirectory(testRoot);
        string outside = Path.Combine(testRoot, "outside");
        Directory.CreateDirectory(outside);
        string targetParentLink = Path.Combine(testRoot, "restore-parent-link");
        if (!TryCreateJunction(targetParentLink, outside, out string targetCreateOutput))
            Console.WriteLine($"NOT_RUN: restore destination reparse regression; cmd /c mklink /J failed: {targetCreateOutput}");
        else
        {
            try
            {
                ExpectReparseRejected(() => DataMaintenance.RestoreBackup(archive,
                    Path.Combine(targetParentLink, "restored"), activeRoot),
                    "還原允許經由 junction 寫入目的地。");
                Console.WriteLine("PASS safety regression: restore destination reparse point rejected");
            }
            finally { RemoveJunction(targetParentLink, outside); }
        }

        string activeRootLink = Path.Combine(testRoot, "active-root-link");
        if (!TryCreateJunction(activeRootLink, activeRoot, out string activeCreateOutput))
            Console.WriteLine($"NOT_RUN: active data-root reparse regression; cmd /c mklink /J failed: {activeCreateOutput}");
        else
        {
            try
            {
                string restoreParent = Path.Combine(testRoot, "active-alias-target");
                Directory.CreateDirectory(restoreParent);
                ExpectReparseRejected(() => DataMaintenance.RestoreBackup(archive,
                    Path.Combine(restoreParent, "restored"), activeRootLink),
                    "還原接受含 junction 的作用中資料根。");
                string backupOutput = Path.Combine(restoreParent, "must-not-create.zip");
                ExpectReparseRejected(() => DataMaintenance.CreateBackup(activeRootLink, backupOutput),
                    "備份接受含 junction 的資料根。");
                Console.WriteLine("PASS safety regression: active data-root reparse point rejected for restore and backup");
            }
            finally { RemoveJunction(activeRootLink, activeRoot); }
        }
    }

    /// <summary>建立指向測試用外部目錄的 Windows junction 並回傳建立命令輸出。</summary>
    private static bool TryCreateJunction(string junction, string target, out string output)
    {
        output = RunCommand("cmd.exe", "/c mklink /J \"" + junction + "\" \"" + target + "\"");
        return Directory.Exists(junction);
    }

    /// <summary>只用 cmd /c rmdir 移除測試 junction，並確認目標目錄仍在。</summary>
    private static void RemoveJunction(string junction, string target)
    {
        string output = RunCommand("cmd.exe", "/c rmdir \"" + junction + "\"");
        if (Directory.Exists(junction))
            throw new IOException("cmd /c rmdir 未移除 junction：" + output);
        if (!Directory.Exists(target))
            throw new IOException("cmd /c rmdir 不應刪除 junction 目標目錄：" + target);
    }

    /// <summary>確認操作是因路徑 reparse point 被拒絕，而非其他驗證錯誤。</summary>
    private static void ExpectReparseRejected(Action action, string message)
    {
        try { action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ex.Message.Contains("symlink", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("junction", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("reparse", StringComparison.OrdinalIgnoreCase))
                return;
            throw new InvalidOperationException($"{message} 實際錯誤不是 reparse 拒絕：{ex.Message}", ex);
        }
        throw new InvalidOperationException(message);
    }

    /// <summary>驗證同名非應用程式 ZIP 保留，且當日有效備份分支仍清理超額有效舊檔。</summary>
    private static void VerifyAutomaticBackupRetention(string testRoot, DateTimeOffset now)
    {
        string dataRoot = Path.Combine(testRoot, "data");
        string destination = Path.Combine(testRoot, "backups");
        Directory.CreateDirectory(Path.Combine(dataRoot, "Config"));
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(dataRoot, "Config", "state.xml"), "<state />", new UTF8Encoding(false));
        DateTimeOffset localNow = now.ToLocalTime();
        var settings = AutomaticSettings(destination) with { AutomaticBackupRetentionCount = 1 };
        AutomaticBackupResult first = DataMaintenance.RunAutomaticBackupIfNeeded(dataRoot, settings, now);
        Require(first.Succeeded && first.ArchivePath is not null,
            "保留清理回歸無法建立有效當日 ZIP。");

        string oldPath = Path.Combine(destination, "VisionPro-data-" +
            localNow.Date.AddDays(-1).ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".zip");
        BackupReport oldBackup = DataMaintenance.CreateBackup(dataRoot, oldPath);
        Require(DataMaintenance.VerifyBackup(oldBackup.ArchivePath).IsValid,
            "保留清理回歸建立的舊應用程式 ZIP 無效。");
        string userZip = Path.Combine(destination, "VisionPro-data-" +
            localNow.Date.AddDays(-2).ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".zip");
        byte[] userBytes = Encoding.UTF8.GetBytes("user-owned ZIP payload");
        File.WriteAllBytes(userZip, userBytes);

        AutomaticBackupResult existing = DataMaintenance.RunAutomaticBackupIfNeeded(dataRoot, settings, now);
        Require(!existing.Executed && existing.Succeeded == false &&
            existing.Problems.Any(problem => problem.Contains("非應用程式備份，未清理", StringComparison.Ordinal)) &&
            File.Exists(first.ArchivePath) && !File.Exists(oldPath) &&
            File.Exists(userZip) && File.ReadAllBytes(userZip).SequenceEqual(userBytes),
            "已有當日有效備份時未執行保留清理，或刪除非應用程式同名 ZIP。");
        Console.WriteLine("PASS safety regression: non-application ZIP preserved; existing valid daily ZIP still prunes excess valid backups");
    }

    /// <summary>建立本機目的地、自動備份啟用且已到執行時間的固定測試設定。</summary>
    private static MaintenanceSettings AutomaticSettings(string directory) => new()
    {
        AutomaticBackupEnabled = true,
        AutomaticBackupLocalTime = TimeOnly.MinValue,
        AutomaticBackupDirectory = directory,
        AutomaticBackupRetentionCount = 14
    };

    /// <summary>執行只含已知測試路徑的 cmd 操作並回傳兩條輸出。</summary>
    private static string RunCommand(string fileName, string arguments)
    {
        var start = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using Process process = Process.Start(start) ?? throw new IOException($"無法啟動 {fileName}。");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return $"exit={process.ExitCode}; stdout={stdout.Trim()}; stderr={stderr.Trim()}";
    }

    /// <summary>建立具有效 Frame metadata 的結果紀錄並透過正式 Repository 寫入來源及疊圖位元組。</summary>
    private static Guid InsertResult(ResultRepository repository, DateTimeOffset timestamp,
        InspectionStatus status, byte[] source, byte[] overlay)
    {
        Guid request = Guid.NewGuid();
        Guid trigger = Guid.NewGuid();
        var record = new InspectionRecord(request, "MAINT-" + request.ToString("N"), "K06", timestamp.ToUniversalTime(),
            Guid.NewGuid(), 1, "recipe-hash", "source", ResultFileCodec.Hash(source),
            status, 1, "maintenance verification", [])
        {
            Actor = "maintenance-test",
            CameraId = "offline-file",
            TriggerId = trigger,
            Frame = new FrameMetadata("offline-file", Guid.NewGuid(), trigger, request,
                timestamp.ToUniversalTime(), FramePixelFormat.Bgr24, 1, 1, 3)
        };
        repository.Insert(record, source, overlay);
        return request;
    }

    /// <summary>驗證 Storage.lock 忙碌超時只略過當筆，並讓後續紀錄繼續清理。</summary>
    private static void VerifyStorageLockTimeout(string testRoot, RetentionPolicy policy,
        DateTimeOffset now, byte[] source, byte[] overlay)
    {
        string dataRoot = Path.Combine(testRoot, "VisionPro");
        var repository = new ResultRepository(Path.Combine(dataRoot, "Results"));
        Guid blockedId = InsertResult(repository, now.AddDays(-10), InspectionStatus.OK, source, overlay);
        Guid availableId = InsertResult(repository, now.AddDays(-11), InspectionStatus.OK, source, overlay);
        ImageRetentionPlan plan = ResultImageRetention.Plan(dataRoot, policy, now);
        Require(plan.Records.Count == 2 && plan.Records.Any(item => item.RequestId == blockedId) &&
            plan.Records.Any(item => item.RequestId == availableId),
            "Storage.lock 回歸測試未建立可控順序的兩筆到期結果。");

        ImageRetentionRecord blocked = plan.Records[0];
        blockedId = blocked.RequestId;
        availableId = plan.Records[1].RequestId;
        string recordDirectory = Path.Combine(dataRoot, "Results",
            blocked.RelativeDirectory.Replace('/', Path.DirectorySeparatorChar));
        string manifestPath = Path.Combine(recordDirectory, "Manifest.xml");
        byte[] originalManifest = File.ReadAllBytes(manifestPath);
        var originalImages = blocked.Images.ToDictionary(image => image.Name,
            image => File.ReadAllBytes(Path.Combine(recordDirectory, image.Name)), StringComparer.Ordinal);
        string lockPath = Path.Combine(dataRoot, "Results", "Storage.lock");
        using var acquired = new ManualResetEventSlim();
        Task holder = Task.Run(() =>
        {
            using var held = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            acquired.Set();
            Thread.Sleep(TimeSpan.FromMilliseconds(5500));
        });
        if (!acquired.Wait(TimeSpan.FromSeconds(2)))
        {
            holder.GetAwaiter().GetResult();
            throw new InvalidOperationException("Storage.lock 回歸測試未能持有獨占鎖。");
        }

        var timer = System.Diagnostics.Stopwatch.StartNew();
        ImageRetentionApplyReport report;
        try { report = ResultImageRetention.Apply(plan, VisionPro.Security.SecurityRole.Administrator); }
        finally { holder.GetAwaiter().GetResult(); }
        timer.Stop();

        ImageRetentionRecordResult blockedResult = report.Results[0];
        Require(timer.Elapsed >= TimeSpan.FromSeconds(4) && timer.Elapsed < TimeSpan.FromSeconds(12) &&
            blockedResult.RequestId == blockedId && blockedResult.ImagesMarked == 0 &&
            blockedResult.ImagesDeleted == 0 && blockedResult.Skipped.Count > 0 &&
            blockedResult.Reason.Contains("5 秒", StringComparison.Ordinal) &&
            File.ReadAllBytes(manifestPath).SequenceEqual(originalManifest) &&
            originalImages.All(image => File.ReadAllBytes(Path.Combine(recordDirectory, image.Key))
                .SequenceEqual(image.Value)),
            "Storage.lock 等待超時未逐筆略過，或修改了被封鎖紀錄的 Manifest／影像。");
        Require(report.Results.Any(item => item.RequestId == availableId && item.ImagesDeleted > 0),
            "被封鎖紀錄超時後，後續未封鎖結果沒有繼續清理。");
    }

    /// <summary>依 Results UTC 分區、狀態、ticks 與 RequestId 建立結果紀錄目錄路徑。</summary>
    private static string ResultPath(string resultsRoot, DateTimeOffset timestamp,
        InspectionStatus status, Guid requestId)
    {
        DateTime utc = timestamp.UtcDateTime;
        string recordFolder = utc.Ticks.ToString("D19", CultureInfo.InvariantCulture) + "-" + requestId.ToString("N");
        return Path.Combine(resultsRoot, utc.ToString("yyyy", CultureInfo.InvariantCulture),
            utc.ToString("MM", CultureInfo.InvariantCulture), utc.ToString("dd", CultureInfo.InvariantCulture),
            status.ToString(), recordFolder);
    }

    /// <summary>依結果查詢取得指定 RequestId 的 UTC 目錄並回傳 Record.xml 所在路徑。</summary>
    private static string ResultPathForId(string resultsRoot, ResultRepository repository, Guid requestId)
    {
        InspectionRecord record = repository.Query(new ResultRepository.Filter(RequestId: requestId)).Single();
        return ResultPath(resultsRoot, record.Timestamp, record.Status, requestId);
    }

    /// <summary>在測試資料中保留影像位元組並直接加入有效的 UTC pruned Manifest 標記。</summary>
    private static void MarkPrunedButKeepImages(string manifestPath, IReadOnlyList<string> names, DateTimeOffset time)
    {
        XElement manifest = ResultFileCodec.ReadXml(manifestPath);
        foreach (XElement element in manifest.Elements("File")
            .Where(element => names.Contains((string?)element.Attribute("name"), StringComparer.Ordinal)))
        {
            element.SetAttributeValue("pruned", "true");
            element.SetAttributeValue("prunedAt", time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        }
        using var stream = new FileStream(manifestPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = ResultFileCodec.Utf8,
            Indent = true,
            CloseOutput = false
        });
        manifest.Save(writer);
        writer.Flush();
        stream.Flush(true);
    }

    /// <summary>以 DTD 禁止設定解析測試用 ZIP manifest XML。</summary>
    private static XElement ReadXml(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 64 * 1024 * 1024
        });
        return XDocument.Load(reader).Root ?? throw new InvalidDataException("測試 XML 缺少根節點。");
    }

    /// <summary>讀取 ZIP 項目位元組，以便測試真實內容與 manifest 雜湊。</summary>
    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using Stream input = entry.Open();
        using var buffer = new MemoryStream();
        input.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>驗證條件不成立時使維護驗收失敗。</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>驗證指定操作在任一例外時都會被拒絕。</summary>
    private static void ExpectFailure(Action action, string message)
    {
        try { action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return; }
        throw new InvalidOperationException(message);
    }
}
