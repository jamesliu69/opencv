namespace VisionPro;

/// <summary>以注入時鐘驗證自動備份排程的到期、當日完成、延後重試與停用行為，不建立真實備份。</summary>
internal static class AutomaticBackupScheduleVerification
{
    /// <summary>執行排程狀態檢查，任一斷言不符即丟出例外。</summary>
    internal static void Run()
    {
        var enabled = new MaintenanceSettings { AutomaticBackupEnabled = true, AutomaticBackupLocalTime = new TimeOnly(2, 0) };
        var disabled = enabled with { AutomaticBackupEnabled = false };
        AutomaticBackupResult Ok(bool executed) => new(executed, true, "", executed ? @"X:\b.zip" : null, null, []);
        AutomaticBackupResult Existing() => new(false, true, "", @"X:\b.zip", null, []);
        AutomaticBackupResult Failed() => new(true, false, "失敗", null, null, ["失敗"]);

        var schedule = new AutomaticBackupSchedule();
        Require(!schedule.ShouldRun(disabled, Local(3, 0)), "停用時不得觸發。");
        Require(!schedule.ShouldRun(enabled, Local(1, 59)), "未到設定時間不得觸發。");
        Require(schedule.ShouldRun(enabled, Local(2, 0)), "到達設定時間應觸發。");

        schedule.Report(Existing(), Local(2, 0));
        Require(!schedule.ShouldRun(enabled, Local(2, 1)), "當日已有有效備份時不得重複觸發。");
        Require(!schedule.ShouldRun(enabled, Local(23, 59)), "當日已完成時全天不得再觸發。");
        Require(schedule.ShouldRun(enabled, Local(2, 0).AddDays(1)), "隔日應重新觸發。");

        var retry = new AutomaticBackupSchedule();
        Require(retry.ShouldRun(enabled, Local(2, 0)), "失敗案例的首次應觸發。");
        retry.Report(Failed(), Local(2, 0));
        Require(!retry.ShouldRun(enabled, Local(2, 10)), "失敗後十分鐘內不得重試。");
        Require(retry.ShouldRun(enabled, Local(2, 0).Add(AutomaticBackupSchedule.RetryDelay)), "超過重試間隔應重試。");
        retry.Report(Ok(executed: true), Local(2, 31));
        Require(!retry.ShouldRun(enabled, Local(2, 32)), "重試成功後當日不得再觸發。");

        var stale = new AutomaticBackupSchedule();
        stale.Report(Ok(executed: false), Local(2, 0));
        Require(stale.ShouldRun(enabled, Local(2, 1)), "結果既未執行也無備份檔時不得視為完成。");

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("自動備份排程檢查失敗：" + message);
        }

        static DateTimeOffset Local(int hour, int minute)
        {
            DateTime time = DateTime.Today.AddHours(hour).AddMinutes(minute);
            return new DateTimeOffset(time, TimeZoneInfo.Local.GetUtcOffset(time));
        }
    }
}
