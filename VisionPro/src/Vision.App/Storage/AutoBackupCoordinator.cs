namespace VisionPro
{
    internal sealed class AutoBackupCoordinator
    {
        private readonly TimeProvider            _clock;
        private readonly StorageMaintenanceStore _store;
        private          int                     _running;

        internal AutoBackupCoordinator(StorageMaintenanceStore store, TimeProvider? clock = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _clock = clock ?? TimeProvider.System;
        }

        internal bool IsDue { get => Volatile.Read(ref _running) == 0 && Due(_store.Load(), _store.LoadStatus()); }

        private bool Due(StorageMaintenanceSettings settings, AutoBackupStatus? status)
        {
            if(!settings.AutoBackupEnabled)
            {
                return false;
            }

            if(status is null || status.SettingsHash != settings.Fingerprint)
            {
                return true;
            }

            // A backward wall-clock adjustment must not delay a scheduled job indefinitely.
            var elapsed = _clock.GetUtcNow() - status.AttemptUtc;
            return elapsed < TimeSpan.Zero || elapsed >= (status.Succeeded ? TimeSpan.FromHours(settings.IntervalHours) : TimeSpan.FromMinutes(settings.RetryMinutes));
        }

        /// <summary>
        ///     Host must hold exclusive maintenance ownership from lease acquisition to disposal.
        ///     Call only at an authorized maintenance boundary; null means disabled, not due or deferred.
        /// </summary>
        internal AutoBackupStatus? TryRunDue(Func<bool> authorized, Func<IDisposable?> tryAcquireMaintenance, Func<bool> maintenanceReady, Func<IDisposable> suspendLogging, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(authorized);
            ArgumentNullException.ThrowIfNull(tryAcquireMaintenance);
            ArgumentNullException.ThrowIfNull(maintenanceReady);
            ArgumentNullException.ThrowIfNull(suspendLogging);

            if(Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            {
                return null;
            }

            try
            {
                token.ThrowIfCancellationRequested();
                StorageMaintenanceSettings settings = _store.Load();
                AutoBackupStatus?          previous = _store.LoadStatus();

                if(!Due(settings, previous) || !authorized())
                {
                    return null;
                }
                using IDisposable? maintenance = tryAcquireMaintenance();

                if(maintenance is null || !maintenanceReady() || !authorized())
                {
                    return null;
                }

                // Re-read under host ownership so a settings change while waiting cannot start an obsolete job.
                settings = _store.Load();
                previous = _store.LoadStatus();

                if(!Due(settings, previous))
                {
                    return null;
                }
                string archive   = "";
                bool   published = false;
                bool   succeeded = false;
                string detail;

                try
                {
                    token.ThrowIfCancellationRequested();
                    _store.ValidateDestination(settings, requireExisting: true);
                    archive = Path.Combine(settings.DestinationDirectory, $"VisionPro-Auto-{_clock.GetUtcNow():yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");

                    bool Ready()
                    {
                        AppLog.RequireBackupHealthy();
                        return maintenanceReady();
                    }

                    using(suspendLogging())
                    {
                        _         = DataRootBackup.Create(_store.DataRoot, archive, authorized, Ready, token);
                        published = true;
                    }
                    succeeded = true;
                    detail    = "ZIP 已建立並通過完整性驗證。";
                }
                catch(Exception ex) when(ex is not OutOfMemoryException)
                {
                    detail = ex is OperationCanceledException ? "自動備份已取消。" : $"{ex.GetType().Name}: {ex.Message}";

                    if(published)
                    {
                        detail += " ZIP 已發布，但維護結束時失敗；保留既有 ZIP。";
                    }
                }

                // No status or audit writes are allowed while the data root is being scanned.
                // A crash before this atomic write leaves the previous result due for another unique ZIP.
                DateTimeOffset   completed = _clock.GetUtcNow();
                AutoBackupStatus result    = new(settings.Fingerprint, completed, succeeded, published ? archive : "", detail, succeeded ? completed : previous?.LastSuccessUtc, succeeded ? archive : previous?.LastSuccessArchive ?? "");
                _store.SaveStatus(result);
                return result;
            }
            finally
            {
                Volatile.Write(ref _running, 0);
            }
        }
    }
}
