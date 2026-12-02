using System.Globalization;

namespace VisionPro
{
    internal sealed class LogRetentionService
    {
        private readonly TimeProvider            _clock;
        private readonly LogRetentionPolicyStore _store;
        private          int                     _applying;

        /// <summary>依指定政策建立 Log 保留服務並選用本機時鐘。</summary>
        internal LogRetentionService(LogRetentionPolicyStore store, TimeProvider? clock = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _clock = clock ?? TimeProvider.System;
        }

        private DateOnly Today { get => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime); }

        private static DateOnly Cutoff(DateOnly today, int days) => DateOnly.FromDayNumber(Math.Max(0, today.DayNumber - days));

        private DateOnly LocalDate(DateTimeOffset utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, _clock.LocalTimeZone).DateTime);

        internal static DateOnly? ParseName(string category, string name)
        {
            if(!LogQuery.Categories.Contains(category, StringComparer.Ordinal) || !name.StartsWith(category + "-", StringComparison.Ordinal) || !name.EndsWith(".txt", StringComparison.Ordinal))
            {
                return null;
            }
            string suffix = name[(category.Length + 1)..^4];

            if(suffix.Length < 8 || !DateOnly.TryParseExact(suffix.AsSpan(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day))
            {
                return null;
            }

            if(suffix.Length == 8)
            {
                return day;
            }

            // Serilog rolling size sequence is _001, _002, ... _1000 (D3, no superfluous zeros).
            if(suffix.Length < 12 || suffix[8] != '_' || !int.TryParse(suffix.AsSpan(9), NumberStyles.None, CultureInfo.InvariantCulture, out int seq) || seq <= 0 || suffix[9..] != seq.ToString("D3", CultureInfo.InvariantCulture))
            {
                return null;
            }
            return day;
        }

        internal PreviewResult Preview(LogRetentionPolicy policy, Func<bool> authorized, Func<bool> maintenanceReady)
        {
            LogRetentionPolicyStore.Require(authorized, maintenanceReady);
            policy.Validate();

            if(_store.Load() != policy)
            {
                throw new InvalidOperationException("Log 保留政策已變更。");
            }
            var today = Today;
            var items = new List<Item>();

            foreach(string category in LogQuery.Categories)
            {
                LogRetentionPolicyStore.Require(authorized, maintenanceReady);
                string      dir = Path.Combine(_store.DataRoot, "Logs", category);
                IDisposable pin;

                try
                {
                    pin = LogRetentionFiles.PinDirectory(dir);
                }
                catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    continue;
                }
                catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    items.Add(new Item(category, "(目錄)", null, false, "目錄不可安全存取：" + ex.Message, null));
                    continue;
                }

                using(pin)
                {
                    foreach(string path in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.Ordinal))
                    {
                        LogRetentionPolicyStore.Require(authorized, maintenanceReady);
                        string    name   = Path.GetFileName(path);
                        DateOnly? day    = ParseName(category, name);
                        string?   reason = day is null ? "非合法 rolling TXT 檔名" : day >= today ? "當日或未來日期" : policy.Days(category) == 0 ? "永久保留" : day >= Cutoff(today, policy.Days(category)) ? "未超過保留期限" : null;

                        if(reason is not null)
                        {
                            items.Add(new Item(category, name, day, false, reason, null));
                            continue;
                        }

                        try
                        {
                            using LogRetentionFiles.LockedFile file     = new(path);
                            LogRetentionFiles.Fingerprint      identity = file.Identity;

                            if(LocalDate(identity.LastWriteUtc) >= Cutoff(today, policy.Days(category)))
                            {
                                items.Add(new Item(category, name, day, false, "最後寫入時間未超過保留期限", null));
                            }
                            else
                            {
                                items.Add(new Item(category, name, day, true, "可清理", identity));
                            }
                        }
                        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException)
                        {
                            items.Add(new Item(category, name, day, false, "鎖定或不安全：" + ex.Message, null));
                        }
                    }
                }
            }
            LogRetentionPolicyStore.Require(authorized, maintenanceReady);

            if(Today != today || _store.Load() != policy)
            {
                throw new InvalidOperationException("日期或保留政策已變更，請重新預覽。");
            }
            return new PreviewResult(_store.DataRoot, policy, today, items.AsReadOnly());
        }

        /// <summary>在維護邊界重新驗證預覽、逐檔稽核並清理過期 Log。</summary>
        internal Report ApplyConfirmed(PreviewResult preview, Func<bool> authorized, Func<bool> maintenanceReady, bool confirmed, Action<string, string, string> audit, Func<IDisposable> suspendLogging)
        {
            ArgumentNullException.ThrowIfNull(preview);
            ArgumentNullException.ThrowIfNull(audit);
            ArgumentNullException.ThrowIfNull(suspendLogging);

            if(!confirmed)
            {
                throw new UnauthorizedAccessException("清理需要明確確認。");
            }
            LogRetentionPolicyStore.Require(authorized, maintenanceReady);

            if(Interlocked.CompareExchange(ref _applying, 1, 0) != 0)
            {
                throw new InvalidOperationException("已存在清理作業。");
            }
            List<string> deleted = new();
            string?      failure = null;
            long         deletedBytes = 0;
            int          skipped = preview.Items.Count(i => !i.Eligible);

            try
            {
                using IDisposable config = LogRetentionFiles.PinDirectory(Path.Combine(_store.DataRoot, "Config"));
                using FileStream  guard  = _store.Acquire();

                if(preview.DataRoot != _store.DataRoot || preview.LocalToday != Today || preview.Policy != _store.Load())
                {
                    throw new InvalidOperationException("預覽資料根、日期或政策已變更。");
                }

                // Revalidate before suspending logging: files held open by a rolling sink must stay
                // excluded, even if closing the sink would subsequently release them.
                PreviewResult current    = Preview(preview.Policy, authorized, maintenanceReady);
                Item[]        candidates = preview.Items.Where(i => i.Eligible).ToArray();

                if(!current.Items.Where(i => i.Eligible).SequenceEqual(candidates))
                {
                    throw new InvalidOperationException("待清理清單或檔案身分已變更，請重新預覽。");
                }

                if(candidates.Length != 0)
                {
                    audit("LogRetentionPurge", $"Count={candidates.Length};LocalDate={preview.LocalToday:yyyy-MM-dd}", "Confirmed");
                    LogRetentionPolicyStore.Require(authorized, maintenanceReady);

                    using(suspendLogging())
                    {
                        foreach(Item item in candidates)
                        {
                            LogRetentionPolicyStore.Require(authorized, maintenanceReady);
                            AppLog.RequireBackupHealthy();

                            if(Today != preview.LocalToday || _store.Load() != preview.Policy)
                            {
                                throw new InvalidOperationException("日期或政策已變更，停止清理。");
                            }
                            string                             dir  = Path.Combine(_store.DataRoot, "Logs", item.Category);
                            using IDisposable                  pin  = LogRetentionFiles.PinDirectory(dir);
                            using LogRetentionFiles.LockedFile file = new(Path.Combine(dir, item.Name));

                            if(file.Identity != item.Identity || ParseName(item.Category, item.Name) != item.Day)
                            {
                                throw new InvalidOperationException("檔案身分已變更，停止清理：" + item.RelativePath);
                            }

                            // Persist exact intended deletion before committing it. The authoritative
                            // audit is Config/Users.xml, outside the only deletion roots Logs/<category>.
                            string target = $"{item.RelativePath};SHA256={file.Identity.Sha256};Bytes={file.Identity.Bytes}";
                            audit("LogRetentionFile", target, "Requested");
                            LogRetentionPolicyStore.Require(authorized, maintenanceReady);
                            AppLog.RequireBackupHealthy();

                            if(Today != preview.LocalToday)
                            {
                                throw new InvalidOperationException("日期已變更，停止清理。");
                            }
                            file.DeleteConfirmed();
                            deleted.Add(item.RelativePath);
                            deletedBytes = checked(deletedBytes + item.Identity!.Bytes);
                            audit("LogRetentionFile", target, "Success");
                        }
                        AppLog.RequireBackupHealthy();
                    }
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                failure = $"{ex.GetType().Name}: {ex.Message}";
            }
            finally
            {
                Volatile.Write(ref _applying, 0);
            }

            if(failure is not null)
            {
                try
                {
                    audit("LogRetentionPurge", $"Deleted={deleted.Count}", "Failed: " + failure);
                }
                catch(Exception ex) when(ex is not OutOfMemoryException)
                {
                    failure += "；稽核回報失敗：" + ex.Message;
                }
            }
            else
            {
                try
                {
                    audit("LogRetentionPurge", $"Deleted={deleted.Count}", "Success");
                }
                catch(Exception ex) when(ex is not OutOfMemoryException)
                {
                    failure = "清理已提交，完成稽核失敗：" + ex.Message;
                }
            }
            try
            {
                AppLog.For("Application", "LogRetentionService", "RETENTION_SUMMARY").Information("Log 清理摘要：刪除 {Deleted} 檔、{Bytes} bytes、略過 {Skipped} 檔、失敗 {Failures} 次", deleted.Count, deletedBytes, skipped, failure is null ? 0 : 1);
            }
            catch(Exception)
            {
                // 診斷 Log 失敗不得覆蓋已完成或部分完成的清理報告。
            }
            return new Report(deleted.AsReadOnly(), failure);
        }

        internal sealed record Item(string Category, string Name, DateOnly? Day, bool Eligible, string Reason, LogRetentionFiles.Fingerprint? Identity)
        {
            internal string RelativePath { get => $"Logs/{Category}/{Name}"; }
        }

        internal sealed record PreviewResult(string DataRoot, LogRetentionPolicy Policy, DateOnly LocalToday, IReadOnlyList<Item> Items)
        {
            internal int  EligibleCount { get => Items.Count(i => i.Eligible); }
            internal long EligibleBytes { get => Items.Where(i => i.Eligible).Sum(i => i.Identity!.Bytes); }
        }

        internal sealed record Report(IReadOnlyList<string> Deleted, string? Failure)
        {
            internal bool Completed { get => Failure is null; }
        }
    }
}
