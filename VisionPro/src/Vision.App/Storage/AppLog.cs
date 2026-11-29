using Serilog;
using Serilog.Debugging;
using Serilog.Events;

namespace VisionPro;

/// <summary>分流診斷記錄；正式檢測結果與稽核另由各自的持久化服務提交。</summary>
internal static class AppLog
{
    private static int _writeFailures;
    internal static int WriteFailures => Volatile.Read(ref _writeFailures);

    internal static void Initialize(string dataRoot)
    {
        Interlocked.Exchange(ref _writeFailures, 0);
        SelfLog.Enable(message =>
        {
            Interlocked.Increment(ref _writeFailures);
            System.Diagnostics.Trace.TraceError("VisionPro logging: {0}", message);
        });
        var configuration = new LoggerConfiguration().MinimumLevel.Information();
        foreach (string category in new[] { "Application", "Inspection", "Communication", "Alarm", "Camera", "Audit" })
        {
            string directory = Path.Combine(dataRoot, "Logs", category);
            Directory.CreateDirectory(directory);
            configuration.WriteTo.Logger(sub => sub
                .Filter.ByIncludingOnly(e => e.Properties.TryGetValue("Category", out var value) &&
                    value is ScalarValue { Value: string name } && name == category)
                .WriteTo.Async(sink => sink.File(Path.Combine(directory, category + "-.txt"),
                    rollingInterval: RollingInterval.Day, rollOnFileSizeLimit: true,
                    fileSizeLimitBytes: 20 * 1024 * 1024, retainedFileCountLimit: 120,
                    retainedFileTimeLimit: TimeSpan.FromDays(30),
                    outputTemplate: "{Timestamp:yyyy-MM-ddTHH:mm:ss.fffzzz} [{Level:u3}] [{Module}] EventId={EventId} RecordId={RecordId} RequestId={RequestId} FrameId={FrameId} RecipeVersion={RecipeVersion} {Message:lj}{NewLine}{Exception}"),
                    bufferSize: 4096, blockWhenFull: true));
        }
        Log.Logger = configuration.CreateLogger();
    }

    internal static ILogger For(string category, string module, string eventId) => Log.Logger
        .ForContext("Category", category)
        .ForContext("Module", module)
        .ForContext("EventId", eventId);

    internal static void Close()
    {
        Log.CloseAndFlush();
        SelfLog.Disable();
    }
}
