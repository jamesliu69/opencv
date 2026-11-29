namespace VisionPro;

/// <summary>記住當日自動備份是否已完成，並在失敗後延後重試，避免 UI 計時器重複觸發全資料根備份或重複驗證既有 ZIP。</summary>
internal sealed class AutomaticBackupSchedule
{
    /// <summary>備份失敗或設定無法讀取時，下一次重試前的等待時間。</summary>
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(30);

    private readonly object _gate = new();
    private DateOnly? _completedOn;
    private DateTimeOffset? _retryAfterUtc;

    /// <summary>判斷此刻是否應執行自動備份：已啟用、已到本機設定時間、當日尚未完成且已過重試時間。</summary>
    internal bool ShouldRun(MaintenanceSettings settings, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            if (!settings.AutomaticBackupEnabled) return false;
            DateTimeOffset local = nowUtc.ToUniversalTime().ToLocalTime();
            return TimeOnly.FromDateTime(local.DateTime) >= settings.AutomaticBackupLocalTime &&
                _completedOn != DateOnly.FromDateTime(local.DateTime) &&
                (_retryAfterUtc is not { } retry || nowUtc >= retry);
        }
    }

    /// <summary>依執行結果更新狀態：成功或當日已有有效備份即視為完成，失敗則排定延後重試。</summary>
    internal void Report(AutomaticBackupResult result, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(result);
        lock (_gate)
        {
            DateOnly today = DateOnly.FromDateTime(nowUtc.ToUniversalTime().ToLocalTime().DateTime);
            if (result.Succeeded && (result.Executed || result.ArchivePath is not null))
            {
                _completedOn = today;
                _retryAfterUtc = null;
            }
            else if (!result.Succeeded)
                _retryAfterUtc = nowUtc + RetryDelay;
        }
    }
}
