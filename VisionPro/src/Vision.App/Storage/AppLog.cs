using Serilog;
using Serilog.Debugging;
using Serilog.Events;
using System.Diagnostics;

namespace VisionPro
{
    /// <summary>分流診斷記錄；正式檢測結果與稽核另由各自的持久化服務提交。</summary>
    internal static class AppLog
    {
        private static readonly object       Gate = new();
        private static          string?      _dataRoot;
        private static          bool         _suspended;
        private static          BackupLease? _backupLease;
        private static          int          _suspendedFailures;
        private static          int          _writeFailures;
        internal static         int          WriteFailures { get => Volatile.Read(ref _writeFailures); }

        internal static bool IsInitialized
        {
            get
            {
                lock(Gate)
                    return _dataRoot is not null;
            }
        }

        internal static void Initialize(string dataRoot)
        {
            lock(Gate)
            {
                if(_dataRoot is not null)
                {
                    throw new InvalidOperationException("Log 已初始化。");
                }
                _dataRoot = Path.GetFullPath(dataRoot);

                try
                {
                    StartLogger(resetFailures: true);
                }
                catch
                {
                    _dataRoot = null;
                    SelfLog.Disable();
                    throw;
                }
            }
        }

        private static void StartLogger(bool resetFailures)
        {
            string dataRoot = _dataRoot ?? throw new InvalidOperationException("Log 尚未初始化。");

            if(resetFailures)
            {
                Interlocked.Exchange(ref _writeFailures, 0);
            }

            SelfLog.Enable(message =>
            {
                Interlocked.Increment(ref _writeFailures);
                Trace.TraceError("VisionPro logging: {0}", message);
            });
            var configuration = new LoggerConfiguration().MinimumLevel.Information();

            foreach(string category in new[] { "Application", "Inspection", "Communication", "Alarm", "Camera", "Audit" })
            {
                string directory = Path.Combine(dataRoot, "Logs", category);
                Directory.CreateDirectory(directory);

                configuration.WriteTo.Logger(sub => sub.Filter.ByIncludingOnly(e => e.Properties.TryGetValue("Category", out var value) && value is ScalarValue { Value: string name } && name == category)
                                                       .WriteTo.Async(sink => sink.File(Path.Combine(directory, category + "-.txt"), rollingInterval: RollingInterval.Day, rollOnFileSizeLimit: true,

                                                                                        // 保留政策僅能由管理員預覽及確認後執行；初始化與 resume 均不得自動刪除。
                                                                                        fileSizeLimitBytes: 20 * 1024 * 1024, retainedFileCountLimit: null, retainedFileTimeLimit: null, outputTemplate: "{Timestamp:yyyy-MM-ddTHH:mm:ss.fffzzz} [{Level:u3}] [{Module}] EventId={EventId} RecordId={RecordId} RequestId={RequestId} FrameId={FrameId} RecipeVersion={RecipeVersion} {Message:lj}{NewLine}{Exception}"), bufferSize: 4096, blockWhenFull: true));
            }
            Log.Logger = configuration.CreateLogger();
        }

        internal static ILogger For(string category, string module, string eventId)
        {
            lock(Gate)
            {
                if(_suspended)
                {
                    Interlocked.Increment(ref _writeFailures);
                    Trace.TraceError("Unexpected log during maintenance: {0}/{1}/{2}", category, module, eventId);
                }
                return Log.Logger.ForContext("Category", category).ForContext("Module", module).ForContext("EventId", eventId);
            }
        }

        /// <summary>Only at an exclusive maintenance boundary with no log writers.</summary>
        internal static IDisposable SuspendForBackup()
        {
            lock(Gate)
            {
                if(_dataRoot is null)
                {
                    throw new InvalidOperationException("Log 尚未初始化，無法建立維護租約。");
                }

                if(_suspended)
                {
                    throw new InvalidOperationException("Log 已處於維護暫停。");
                }
                _suspended         = true;
                _suspendedFailures = WriteFailures;
                var lease = new BackupLease();
                _backupLease = lease;

                try
                {
                    Log.CloseAndFlush();
                    RequireBackupHealthy();
                    return lease;
                }
                catch
                {
                    lease.Dispose();
                    throw;
                }
            }
        }

        internal static void RequireBackupHealthy()
        {
            lock(Gate)
                if(_suspended && WriteFailures != _suspendedFailures)
                {
                    throw new IOException("備份暫停期間 Log 寫入或 Flush 失敗，禁止發布快照。");
                }
        }

        internal static void Close()
        {
            lock(Gate)
            {
                Log.CloseAndFlush();
                SelfLog.Disable();
                _dataRoot    = null;
                _suspended   = false;
                _backupLease = null;
            }
        }

        private sealed class BackupLease : IDisposable
        {
            public void Dispose()
            {
                lock(Gate)
                {
                    if(!ReferenceEquals(_backupLease, this))
                    {
                        return;
                    }
                    _backupLease = null;

                    if(!_suspended || _dataRoot is null)
                    {
                        return;
                    }

                    try
                    {
                        StartLogger(resetFailures: false);
                        _suspended = false;
                    }
                    catch
                    {
                        Interlocked.Increment(ref _writeFailures);
                        throw;
                    }
                }
            }
        }
    }
}
