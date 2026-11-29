using System.Globalization;
using System.ComponentModel;
using VisionPro.Security;

namespace VisionPro;

/// <summary>提供全資料根備份、驗證、獨立還原及管理員限定的保留清理介面。</summary>
internal sealed partial class MaintenanceDialog : Form
{
    /// <summary>指定此視窗備份、還原及清理操作所使用的資料根。</summary>
    private readonly string _dataRoot;

    /// <summary>指定此視窗顯示與執行操作時採用的登入角色。</summary>
    private readonly SecurityRole _role;

    /// <summary>主代理提供的安全稽核壓縮回呼；未提供時一般清理不觸及稽核檔。</summary>
    private readonly Func<TimeSpan, string>? _compactAudit;

    /// <summary>主代理提供的安全稽核檔保護狀態查詢回呼。</summary>
    private readonly Func<string>? _readAuditProtectionStatus;

    /// <summary>保存最近一次預覽的 rolling Log 清理快照，供再次確認後重驗。</summary>
    private CleanupPlan? _cleanupPlan;

    /// <summary>保存最近一次預覽的結果影像清理快照，供再次確認後重驗。</summary>
    private ImageRetentionPlan? _imagePlan;

    /// <summary>標記是否有背景維護操作進行中，以停用重複操作與關閉視窗。</summary>
    private bool _busy;

    /// <summary>提供各維護操作結果與錯誤使用的稽核壓縮摘要。</summary>
    private sealed record CleanupExecution(CleanupReport? Logs, ImageRetentionApplyReport? Images,
        string? AuditSummary, Exception? LogError, Exception? ImageError, Exception? AuditError);

    /// <summary>取得維護視窗的固定繁體中文資源字串。</summary>
    private static readonly ComponentResourceManager UiResources = new(typeof(MaintenanceDialog));

    /// <summary>保存資料根、登入角色與稽核回呼並初始化固定控件，不在建構期間存取檔案。</summary>
    internal MaintenanceDialog(string dataRoot, SecurityRole role, Func<TimeSpan, string>? compactAudit = null,
        Func<string>? auditProtectionStatus = null)
    {
        _dataRoot = dataRoot ?? throw new ArgumentNullException(nameof(dataRoot));
        _role = role;
        _compactAudit = compactAudit;
        _readAuditProtectionStatus = auditProtectionStatus;
        InitializeComponent();
        DialogSizing.FitToWorkingArea(this);
        _auditProtectionLayout.Visible = _readAuditProtectionStatus is not null;
        SetRetentionNotes([_retentionNote.Text]);
        ApplyPermissions();
        Shown += LoadSettingsOnShown;
        FormClosing += CancelCloseWhileBusy;
    }

    /// <summary>背景資料操作進行時拒絕關閉視窗，避免完成回呼存取已釋放控件。</summary>
    private void CancelCloseWhileBusy(object? sender, FormClosingEventArgs e)
    {
        if (!_busy) return;
        e.Cancel = true;
        _status.Text = UiText("BusyClose");
    }

    /// <summary>在對話框顯示後於背景讀取 XML 維護設定並填入固定欄位。</summary>
    private async void LoadSettingsOnShown(object? sender, EventArgs e)
    {
        await RunBackground(UiText("LoadingSettings"),
            () => DataMaintenance.LoadMaintenanceSettings(_dataRoot),
            settings =>
            {
                _automaticEnabled.Checked = settings.AutomaticBackupEnabled;
                _automaticTime.Value = DateTime.Today.Add(settings.AutomaticBackupLocalTime.ToTimeSpan());
                _automaticDirectory.Text = settings.AutomaticBackupDirectory;
                _automaticRetention.Value = settings.AutomaticBackupRetentionCount;
                _automaticStatus.Text = UiText("SettingsLoaded");
                SetRetentionPolicy(settings.RetentionPolicy);
            });
        await RunBackground(UiText("CheckingDisk"),
            () => DataMaintenance.GetDiskSpaceStatus(_dataRoot),
            disk =>
            {
                _diskStatus.Text = disk.IsWarning
                    ? UiFormat("DiskWarning", FormatBytes(disk.FreeBytes), FormatBytes(disk.WarningThresholdBytes))
                    : UiFormat("DiskAvailable", FormatBytes(disk.FreeBytes));
                _diskStatus.ForeColor = disk.IsWarning ? Color.DarkRed : Color.DarkGreen;
            });
        if (_readAuditProtectionStatus is not null)
            await RunBackground(UiText("LoadingAuditProtection"),
                () => _readAuditProtectionStatus(),
                status =>
                {
                    _auditProtectionStatus.Text = string.IsNullOrWhiteSpace(status)
                        ? UiText("AuditProtectionEmpty")
                        : status;
                    _auditToolTip.SetToolTip(_auditProtectionStatus, _auditProtectionStatus.Text);
                    _auditProtectionStatus.AccessibleDescription = _auditProtectionStatus.Text;
                },
                error =>
                {
                    _auditProtectionStatus.Text = UiFormat("AuditProtectionFailed", error.Message);
                    _auditToolTip.SetToolTip(_auditProtectionStatus, _auditProtectionStatus.Text);
                    _auditProtectionStatus.AccessibleDescription = _auditProtectionStatus.Text;
                    LogAuditCallbackFailure(error, "AUDIT_PROTECTION_STATUS_FAILED");
                });
    }

    /// <summary>讓使用者選擇新的手動全資料根 ZIP 目的路徑。</summary>
    private void ChooseBackupClicked(object? sender, EventArgs e)
    {
        if (!CanMaintain()) return;
        using var picker = new SaveFileDialog
        {
            Filter = UiText("BackupZipFilter"),
            DefaultExt = "zip",
            AddExtension = true,
            OverwritePrompt = false,
            FileName = "VisionPro-data-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip"
        };
        if (Directory.Exists(Path.Combine(_dataRoot, "Backup")))
            picker.InitialDirectory = Path.Combine(_dataRoot, "Backup");
        if (picker.ShowDialog(this) == DialogResult.OK) _backupPath.Text = picker.FileName;
    }

    /// <summary>背景建立完整資料根備份並顯示檔數、位元組數、略過原因與 manifest 雜湊。</summary>
    private async void CreateBackupClicked(object? sender, EventArgs e)
    {
        if (!CanMaintain()) return;
        string path = _backupPath.Text.Trim();
        if (path.Length == 0)
        {
            MessageBox.Show(this, UiText("BackupPathRequired"), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        await RunBackground(UiText("CreatingBackup"),
            () => DataMaintenance.CreateBackup(_dataRoot, path),
            report =>
            {
                string skipped = report.Skipped.Count == 0 ? UiText("NoSkipped") :
                    string.Join(Environment.NewLine, report.Skipped.Select(item =>
                        UiFormat("BackupSkippedItem",
                            UiText(item.Kind == BackupSkipKind.Expected ? "ExpectedSkipLabel" : "UnexpectedSkipLabel"),
                            item.RelativePath, item.Reason)));
                _status.Text = UiFormat("BackupStatus", report.FileCount, report.TotalBytes,
                    report.ManifestSha256, report.Skipped.Count, report.ExpectedSkipCount,
                    report.UnexpectedSkipCount);
                MessageBox.Show(this, UiFormat("BackupDetails", report.FileCount, report.TotalBytes,
                        report.ManifestSha256, report.ExpectedSkipCount, report.UnexpectedSkipCount, skipped),
                    UiText("BackupMessageTitle"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
    }

    /// <summary>讓使用者選取欲驗證或還原的 ZIP。</summary>
    private void ChooseArchiveClicked(object? sender, EventArgs e)
    {
        if (!CanMaintain()) return;
        using var picker = new OpenFileDialog { Filter = UiText("BackupZipFilter"), CheckFileExists = true };
        if (picker.ShowDialog(this) == DialogResult.OK) _archivePath.Text = picker.FileName;
    }

    /// <summary>背景重新雜湊 ZIP 每個項目並顯示缺漏、額外項目或雜湊錯誤。</summary>
    private async void VerifyBackupClicked(object? sender, EventArgs e)
    {
        if (!CanMaintain()) return;
        string path = _archivePath.Text.Trim();
        if (path.Length == 0)
        {
            MessageBox.Show(this, UiText("ArchiveRequired"), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        await RunBackground(UiText("VerifyingBackup"),
            () => DataMaintenance.VerifyBackup(path),
            report =>
            {
                _status.Text = report.IsValid
                    ? UiFormat("BackupVerified", report.FileCount, report.TotalBytes, report.ManifestSha256,
                        report.ExpectedSkipCount, report.UnexpectedSkipCount)
                    : UiFormat("BackupVerificationFailed", string.Join(UiText("TextListSeparator"), report.Problems),
                        report.ExpectedSkipCount, report.UnexpectedSkipCount);
                if (!report.IsValid)
                    MessageBox.Show(this, string.Join(Environment.NewLine, report.Problems),
                        UiText("BackupVerificationFailureTitle"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            });
    }

    /// <summary>讓使用者選取新的或空的還原目的目錄。</summary>
    private void ChooseRestoreDestinationClicked(object? sender, EventArgs e)
    {
        if (!CanMaintain()) return;
        using var picker = new FolderBrowserDialog
        {
            Description = UiText("RestoreFolderDescription"),
            UseDescriptionForTitle = true
        };
        if (picker.ShowDialog(this) == DialogResult.OK) _restoreDestination.Text = picker.SelectedPath;
    }

    /// <summary>確認後於背景驗證備份並還原到與使用中資料根分離的目錄。</summary>
    private async void RestoreBackupClicked(object? sender, EventArgs e)
    {
        if (!CanMaintain()) return;
        string archive = _archivePath.Text.Trim();
        string destination = _restoreDestination.Text.Trim();
        if (archive.Length == 0 || destination.Length == 0)
        {
            MessageBox.Show(this, UiText("RestorePathsRequired"), Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (MessageBox.Show(this, UiFormat("RestoreConfirmation", destination),
                UiText("RestoreConfirmationTitle"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        await RunBackground(UiText("RestoringBackup"),
            () => DataMaintenance.RestoreBackup(archive, destination, _dataRoot),
            report => _status.Text = UiFormat("RestoreStatus", report.FileCount, report.TotalBytes, report.Destination));
    }

    /// <summary>讓使用者選取自動備份的目的資料夾。</summary>
    private void ChooseAutomaticDirectoryClicked(object? sender, EventArgs e)
    {
        if (!CanMaintain()) return;
        using var picker = new FolderBrowserDialog
        {
            Description = UiText("AutomaticBackupFolderDescription"),
            UseDescriptionForTitle = true
        };
        if (picker.ShowDialog(this) == DialogResult.OK) _automaticDirectory.Text = picker.SelectedPath;
    }

    /// <summary>背景原子保存每日自動備份及保留期限 XML 設定。</summary>
    private async void SaveAutomaticSettingsClicked(object? sender, EventArgs e)
    {
        if (!CanMaintain()) return;
        var settings = new MaintenanceSettings
        {
            AutomaticBackupEnabled = _automaticEnabled.Checked,
            AutomaticBackupLocalTime = TimeOnly.FromDateTime(_automaticTime.Value),
            AutomaticBackupDirectory = _automaticDirectory.Text.Trim(),
            AutomaticBackupRetentionCount = decimal.ToInt32(_automaticRetention.Value),
            RetentionPolicy = ReadRetentionPolicy()
        };
        await RunBackground(UiText("SavingSettings"),
            () => { DataMaintenance.SaveMaintenanceSettings(_dataRoot, settings); return true; },
            _ =>
            {
                _automaticStatus.Text = UiText("SettingsSaved");
                _status.Text = UiText("SettingsSaveComplete");
            });
    }

    /// <summary>背景產生 Log 清理與影像清理預覽，並列出每筆路徑、類別、位元組與日期理由。</summary>
    private async void PreviewCleanupClicked(object? sender, EventArgs e)
    {
        if (!CanMaintain()) return;
        RetentionPolicy policy;
        try { policy = ReadRetentionPolicy(); }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException)
        {
            MessageBox.Show(this, ex.Message, UiText("InvalidRetentionTitle"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        await RunBackground(UiText("PreviewingCleanup"),
            () => (DataMaintenance.Plan(_dataRoot, policy), ResultImageRetention.Plan(_dataRoot, policy)),
            plans =>
            {
                _cleanupPlan = plans.Item1;
                _imagePlan = plans.Item2;
                _cleanupList.Items.Clear();
                foreach (CleanupPlanItem item in _cleanupPlan.Items)
                    AddCleanupRow(item.RelativePath, item.Category, item.Length, item.LastWriteTimeUtc, item.Reason);
                foreach (ImageRetentionRecord record in _imagePlan.Records)
                foreach (ImageRetentionFile image in record.Images)
                    AddCleanupRow(Path.Combine("Results", record.RelativeDirectory, image.Name),
                        UiText(record.Status == InspectionStatus.OK ? "OkImageCategory" : "NgImageCategory"),
                        image.Length, image.LastWriteTimeUtc,
                        UiFormat("ImageRetentionReason",
                            record.Timestamp.ToString("O", CultureInfo.InvariantCulture)));
                var notes = _cleanupPlan.Notes.Concat(_imagePlan.Notes).Distinct(StringComparer.Ordinal).ToArray();
                _status.Text = UiFormat("CleanupPreviewStatus", _cleanupPlan.Items.Count,
                    _imagePlan.Records.Count, _imagePlan.Records.Sum(record => record.Images.Count), notes.Length);
                SetRetentionNotes(notes);
            });
    }

    /// <summary>再次確認後於背景套用 Log 與影像計畫，並回報每筆刪除與鎖定略過。</summary>
    private async void ApplyCleanupClicked(object? sender, EventArgs e)
    {
        if (_role != SecurityRole.Administrator || _busy) return;
        if (_cleanupPlan is null || _imagePlan is null)
        {
            MessageBox.Show(this, UiText("CleanupPlanRequired"), Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        CleanupPlan cleanupPlan = _cleanupPlan;
        ImageRetentionPlan imagePlan = _imagePlan;
        string confirmation = UiFormat("CleanupConfirmation", cleanupPlan.Items.Count,
            imagePlan.Records.Sum(record => record.Images.Count));
        if (MessageBox.Show(this, confirmation, UiText("CleanupConfirmationTitle"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        await RunBackground(UiText("ApplyingCleanup"),
            () =>
            {
                CleanupReport? logs = null;
                ImageRetentionApplyReport? images = null;
                string? auditSummary = null;
                Exception? logError = null;
                Exception? imageError = null;
                Exception? auditError = null;
                try { logs = DataMaintenance.Apply(cleanupPlan); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { logError = ex; }
                try { images = ResultImageRetention.Apply(imagePlan, _role); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { imageError = ex; }
                if (_compactAudit is not null)
                {
                    try
                    {
                        auditSummary = _compactAudit(TimeSpan.FromDays(cleanupPlan.Policy.AuditLogDays));
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        auditError = ex;
                        LogAuditCallbackFailure(ex, "AUDIT_COMPACTION_FAILED");
                    }
                }
                return new CleanupExecution(logs, images, auditSummary, logError, imageError, auditError);
            },
            result =>
            {
                var summaries = new List<string>();
                if (result.Logs is not null)
                    summaries.Add(UiFormat("CleanupLogResult",
                        result.Logs.Results.Count(item => item.Deleted), result.Logs.DeletedBytes));
                if (result.LogError is not null)
                    summaries.Add(UiFormat("CleanupLogFailed", result.LogError.Message));
                if (result.Images is not null)
                    summaries.Add(UiFormat("CleanupImageResult", result.Images.RecordsMarked,
                        result.Images.ImagesDeleted, result.Images.DeletedBytes, result.Images.SkippedCount));
                if (result.ImageError is not null)
                    summaries.Add(UiFormat("CleanupImageFailed", result.ImageError.Message));
                if (result.AuditSummary is not null)
                    summaries.Add(UiFormat("AuditCompactionCompleted", result.AuditSummary));
                if (result.AuditError is not null)
                    summaries.Add(UiFormat("AuditCompactionFailed", result.AuditError.Message));
                if (_compactAudit is null)
                    summaries.Add(UiText("AuditCompactionUnavailable"));
                _status.Text = string.Join(UiText("TextListSeparator"), summaries);

                string[] details = (result.Logs?.Results ?? [])
                    .Where(item => !item.Deleted)
                    .Select(item => UiFormat("CleanupLogSkipped", item.RelativePath, item.Reason))
                    .Concat((result.Images?.Results ?? [])
                        .SelectMany(item => item.Skipped.Select(reason =>
                            UiFormat("CleanupImageSkipped", item.RequestId.ToString("N"), item.Status, reason))))
                    .ToArray();
                if (details.Length > 0)
                    SetRetentionNotes([UiText("CleanupSkippedHeader"), .. details]);
                string[] failures =
                [
                    .. new[] { result.LogError, result.ImageError, result.AuditError }
                        .Where(error => error is not null)
                        .Select(error => error!.Message)
                ];
                if (failures.Length > 0)
                    MessageBox.Show(this, string.Join(Environment.NewLine, failures),
                        UiText("MaintenanceFailureTitle"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                _cleanupPlan = null;
                _imagePlan = null;
            });
    }

    /// <summary>背景執行耗時工作、停用操作按鈕並於 UI 執行緒顯示結果或錯誤。</summary>
    private async Task RunBackground<T>(string busyText, Func<T> operation, Action<T> completed,
        Action<Exception>? failed = null)
    {
        if (_busy) return;
        SetBusy(true);
        _status.Text = busyText;
        try { completed(await Task.Run(operation)); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _status.Text = UiFormat("OperationFailed", ex.Message);
            failed?.Invoke(ex);
            MessageBox.Show(this, ex.Message, UiText("MaintenanceFailureTitle"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { SetBusy(false); }
    }

    /// <summary>依目前角色與工作狀態重新啟用或停用全部固定操作控制項。</summary>
    private void SetBusy(bool busy)
    {
        _busy = busy;
        ApplyPermissions();
    }

    /// <summary>依 Admin/Engineer 權限設定可用操作並保留角色限制說明。</summary>
    private void ApplyPermissions()
    {
        bool canMaintain = _role is SecurityRole.Administrator or SecurityRole.Engineer;
        bool canClean = _role == SecurityRole.Administrator;
        foreach (Button button in new[]
        {
            _chooseBackup, _createBackup, _chooseArchive, _verifyBackup, _chooseRestoreDestination,
            _restoreBackup, _chooseAutomaticDirectory, _saveAutomaticSettings, _previewCleanup
        })
            button.Enabled = canMaintain && !_busy;
        _applyCleanup.Enabled = canClean && !_busy;
        _close.Enabled = !_busy;
        foreach (Control control in new Control[]
        {
            _backupPath, _archivePath, _restoreDestination, _automaticEnabled, _automaticTime,
            _automaticDirectory, _automaticRetention, _applicationLogDays, _inspectionLogDays,
            _cameraLogDays, _communicationLogDays, _alarmLogDays, _okImageDays, _ngImageDays
        })
            control.Enabled = canMaintain && !_busy;
        _auditLogDays.Enabled = false;
        _inspectionCsvDays.Enabled = false;
        _measurementCsvDays.Enabled = false;
        _permission.Text = canMaintain
            ? canClean
                ? UiText("AdministratorPermission")
                : UiText("EngineerPermission")
            : UiFormat("NoMaintenancePermission", _role);
        _cleanupPermission.Text = UiText("CleanupPermission");
    }

    /// <summary>將一般清理說明與缺少稽核壓縮入口的提示合併並同步完整文字提示。</summary>
    private void SetRetentionNotes(IEnumerable<string> notes)
    {
        string[] displayed = notes.Distinct(StringComparer.Ordinal).ToArray();
        if (_compactAudit is null && !displayed.Contains(UiText("AuditCompactionUnavailable"), StringComparer.Ordinal))
            displayed = [.. displayed, UiText("AuditCompactionUnavailable")];
        _retentionNote.Text = string.Join(Environment.NewLine, displayed);
        _auditToolTip.SetToolTip(_retentionNote, _retentionNote.Text);
        _retentionNote.AccessibleDescription = _retentionNote.Text;
    }

    /// <summary>記錄稽核回呼失敗；記錄器不可用時保留 Trace 診斷。</summary>
    private static void LogAuditCallbackFailure(Exception error, string eventName)
    {
        try
        {
            AppLog.For("Application", nameof(MaintenanceDialog), eventName)
                .Error(error, "維護對話框的稽核回呼失敗");
        }
        catch (Exception logError) when (logError is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceError("VisionPro audit callback failure: {0}; log error: {1}",
                error, logError);
        }
    }

    /// <summary>從維護對話框 .resx 取得非空白繁體中文資源字串。</summary>
    private static string UiText(string key) =>
        UiResources.GetString(key) ?? throw new InvalidDataException(key);

    /// <summary>使用目前文化特性格式化維護對話框資源字串。</summary>
    private static string UiFormat(string key, params object?[] values) =>
        string.Format(CultureInfo.CurrentCulture, UiText(key), values);

    /// <summary>建立目前欄位對應的保留政策並驗證每一個可修改天數。</summary>
    private RetentionPolicy ReadRetentionPolicy()
    {
        var policy = new RetentionPolicy
        {
            ApplicationLogDays = decimal.ToInt32(_applicationLogDays.Value),
            InspectionLogDays = decimal.ToInt32(_inspectionLogDays.Value),
            CameraLogDays = decimal.ToInt32(_cameraLogDays.Value),
            CommunicationLogDays = decimal.ToInt32(_communicationLogDays.Value),
            AlarmLogDays = decimal.ToInt32(_alarmLogDays.Value),
            AuditLogDays = 365,
            OkImageDays = decimal.ToInt32(_okImageDays.Value),
            NgImageDays = decimal.ToInt32(_ngImageDays.Value),
            InspectionCsvDays = 365,
            MeasurementCsvDays = 365
        };
        return policy;
    }

    /// <summary>將 XML 設定中的保留政策帶入對話框的固定天數欄位。</summary>
    private void SetRetentionPolicy(RetentionPolicy policy)
    {
        _applicationLogDays.Value = policy.ApplicationLogDays;
        _inspectionLogDays.Value = policy.InspectionLogDays;
        _cameraLogDays.Value = policy.CameraLogDays;
        _communicationLogDays.Value = policy.CommunicationLogDays;
        _alarmLogDays.Value = policy.AlarmLogDays;
        _okImageDays.Value = policy.OkImageDays;
        _ngImageDays.Value = policy.NgImageDays;
    }

    /// <summary>將一筆清理候選的相對路徑、類別、大小、時間與理由加入預覽清單。</summary>
    private void AddCleanupRow(string path, string category, long length, DateTime lastWriteUtc, string reason)
    {
        var row = new ListViewItem(path);
        row.SubItems.Add(category);
        row.SubItems.Add(length.ToString(CultureInfo.InvariantCulture));
        row.SubItems.Add(lastWriteUtc.ToString("O", CultureInfo.InvariantCulture));
        row.SubItems.Add(reason);
        _cleanupList.Items.Add(row);
    }

    /// <summary>檢查角色及工作狀態是否允許備份、驗證、還原或預覽操作。</summary>
    private bool CanMaintain() => !_busy &&
        _role is SecurityRole.Administrator or SecurityRole.Engineer;

    /// <summary>以適合狀態列閱讀的二進位單位格式化容量位元組數。</summary>
    private static string FormatBytes(long bytes)
    {
        string[] units =
        [
            UiText("BytesUnit"), UiText("KibibytesUnit"), UiText("MebibytesUnit"),
            UiText("GibibytesUnit"), UiText("TebibytesUnit")
        ];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes:N0} {units[unit]}" : $"{value:N1} {units[unit]}";
    }
}
