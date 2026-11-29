using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;

namespace VisionPro;

/// <summary>單工件執行，原生呼叫返回後才確認停止或逾時；完成紀錄持久化之前不回傳判定。</summary>
internal sealed class Runtime
{
    /// <summary>結果磁碟剩餘空間低於此值時記錄儲存容量預警，檢測照常執行。</summary>
    internal const long StorageWarningBytes = 5L * 1024 * 1024 * 1024;

    /// <summary>結果磁碟剩餘空間低於此值時不取像、不執行工具且不回報 OK，並記錄磁碟空間不足警示。</summary>
    internal const long StorageCriticalBytes = 1L * 1024 * 1024 * 1024;

    private const double BytesPerMiB = 1024d * 1024d;

    private readonly ResultRepository _results;
    // 結果磁碟剩餘空間的讀數來源；驗證以注入讀數重現空間不足，讀不到時為 null。
    private readonly Func<long?> _freeBytes;
    // 上次已警示的容量等級：0 正常、1 預警、2 不足；等級未變時不重複寫 Alarm。
    private int _spaceLevel;
    private int _spaceAlarms;
    /// <summary>本次程序因容量等級變化而寫入 Alarm 的次數。</summary>
    internal int SpaceAlarmCount => Volatile.Read(ref _spaceAlarms);
    private int _state = (int)RuntimeState.Ready;
    internal RuntimeState State => (RuntimeState)Volatile.Read(ref _state);
    internal Runtime(ResultRepository results, Func<long?>? freeBytes = null)
    {
        _results = results;
        _freeBytes = freeBytes ?? (() => results.FreeBytes);
    }

    internal void PauseAtBoundary()
    {
        if (Interlocked.CompareExchange(ref _state, (int)RuntimeState.Paused,
                (int)RuntimeState.Ready) != (int)RuntimeState.Ready)
            throw new InvalidOperationException("只有工件週期邊界的 Ready 狀態可以暫停。");
    }

    internal void ResumeFromPause()
    {
        if (Interlocked.CompareExchange(ref _state, (int)RuntimeState.Ready,
                (int)RuntimeState.Paused) != (int)RuntimeState.Paused)
            throw new InvalidOperationException("只有 Paused 狀態可以繼續。");
    }

    internal Task<InspectionOutput> InspectAsync(PublishedRecipe recipe, string source, string serial, string lot,
        TimeSpan timeout, CancellationToken token, bool persist = true, bool render = true, string? actor = null,
        Guid? requestId = null) => InspectAsync(recipe, new FileImageSource(source), source, serial, lot,
            timeout, token, persist, render, actor, requestId);

    internal Task<InspectionOutput> InspectAsync(PublishedRecipe recipe, IImageSource imageSource, string source,
        string serial, string lot, TimeSpan timeout, CancellationToken token, bool persist = true,
        bool render = true, string? actor = null, Guid? requestId = null, Guid? triggerId = null)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(imageSource);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentNullException.ThrowIfNull(lot);
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1L)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        if (requestId == Guid.Empty) throw new ArgumentException("RequestId 不可為空。", nameof(requestId));
        if (triggerId == Guid.Empty) throw new ArgumentException("TriggerId 不可為空。", nameof(triggerId));
        string cameraId = imageSource.CameraId;
        ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);
        // 無等待佇列：第二個請求必須由呼叫端重試，不會混用影像或覆寫上一個請求。
        if (Interlocked.CompareExchange(ref _state, (int)RuntimeState.Running,
                (int)RuntimeState.Ready) != (int)RuntimeState.Ready)
            throw new InvalidOperationException($"目前狀態 {State} 不接受新工件。");
        Guid request = requestId ?? Guid.NewGuid();
        var timer = Stopwatch.StartNew();
        var timestamp = DateTimeOffset.UtcNow;
        return Task.Run(() => RunAsync(recipe, imageSource, source, serial, lot, timeout, token,
            persist, render, actor, new ImageRequest(request, triggerId ?? request), cameraId, timer, timestamp));
    }

    /// <summary>取得原始工件、先套用綁定校正，再執行工具並保存完整結果。</summary>
    private async Task<InspectionOutput> RunAsync(PublishedRecipe snapshot, IImageSource imageSource,
        string source, string serial, string lot, TimeSpan timeout, CancellationToken token, bool persist,
        bool render, string? actor, ImageRequest request, string cameraId, Stopwatch timer, DateTimeOffset timestamp)
    {
        Guid requestId = request.RequestId;
        var log = AppLog.For("Inspection", "Runtime", "INSPECTION")
            .ForContext("RequestId", requestId).ForContext("RecordId", requestId)
            .ForContext("RecipeVersion", snapshot.Recipe.Version);
        log.Information("開始檢測，Serial={Serial} Lot={Lot} Persist={Persist}", serial, lot, persist);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        TimeSpan remaining = timeout - timer.Elapsed;
        if (remaining <= TimeSpan.Zero) deadline.Cancel();
        else deadline.CancelAfter(remaining);
        FrameMetadata? frameMetadata = null;
        var tools = new List<ToolResult>();
        Bitmap? overlay = null;
        byte[]? encoded = null;
        byte[]? overlayBytes = null;
        string sourceHash = "";
        string detail = "";
        string overlayName = "";
        Recipe? executionRecipe = null;
        InspectionStatus status = InspectionStatus.NOT_INSPECTED;
        bool transferred = false;
        bool faulted = false;

        void CheckBoundary()
        {
            token.ThrowIfCancellationRequested();
            if (timer.Elapsed >= timeout || deadline.IsCancellationRequested)
                throw new TimeoutException("檢測已超過設定時限。");
        }

        try
        {
            try
            {
                CheckBoundary();
                RecipeRepository.VerifySnapshot(snapshot, persist);
                // 複製並再次驗證快照，隔離呼叫端的可變陣列。
                var copy = RecipeRepository.CreatePreview(snapshot.Recipe, snapshot.GoldenSample);
                if (!string.Equals(copy.Hash, snapshot.Hash, StringComparison.Ordinal))
                    throw new InvalidDataException("配方快照於讀取時變更。");
                copy = copy with { Calibration = snapshot.Calibration };
                executionRecipe = copy.Recipe;
                // 容量不足時不取像、不執行工具，由下方統一轉為 ERROR 紀錄，絕不回報 OK。
                long? freeBefore = _freeBytes();
                int levelBefore = StorageLevel(freeBefore);
                ReportStorageLevel(levelBefore, freeBefore, requestId);
                if (levelBefore == 2)
                    throw new IOException("磁碟空間不足（剩餘 " + MiB(freeBefore) + "，下限 " +
                        (StorageCriticalBytes / BytesPerMiB).ToString("F0", CultureInfo.InvariantCulture) +
                        " MiB），未執行檢測。");
                using var frame = await imageSource.AcquireAsync(request, deadline.Token).ConfigureAwait(false);
                if (frame.Metadata.RequestId != requestId || frame.Metadata.TriggerId != request.TriggerId ||
                    frame.Metadata.CameraId != cameraId || frame.Metadata.FrameId == Guid.Empty ||
                    frame.Metadata.Timestamp == default)
                    throw new InvalidDataException("取像識別與工件請求不一致。");
                FramePixelFormat nativeFormat = (frame.Image.Channels, frame.Image.BitDepth) switch
                {
                    (1, 8) => FramePixelFormat.Mono8, (1, 16) => FramePixelFormat.Mono16,
                    (3, 8) => FramePixelFormat.Bgr24, (3, 16) => FramePixelFormat.Bgr48,
                    _ => throw new InvalidDataException("原生影像像素格式無效。")
                };
                if (frame.Metadata.PixelFormat != nativeFormat || frame.Metadata.Width != frame.Image.Width ||
                    frame.Metadata.Height != frame.Image.Height || frame.Metadata.Stride != frame.Image.Stride)
                    throw new InvalidDataException("取像 metadata 與原生影像不一致。");
                byte[] captured = frame.CopyEncodedBytes();
                if (captured.Length == 0 || ResultFileCodec.Hash(captured) != frame.SourceHash)
                    throw new InvalidDataException("取像原始資料雜湊不一致。");
                frameMetadata = frame.Metadata;
                encoded = captured;
                source = frame.Source;
                sourceHash = frame.SourceHash;
                log = log.ForContext("FrameId", frameMetadata.FrameId);
                CheckBoundary();
                DateTimeOffset preparationTime = DateTimeOffset.UtcNow;
                using var prepared = PrepareFrame(copy, frame.Image, preparationTime);
                var candidate = prepared ?? frame.Image;
                using var rawReference = copy.Recipe.Tools.Any(t => t.Enabled && (t.Kind is ToolKind.GoldenDifference or ToolKind.TemplateLocation))
                    ? NativeInspector.Open(copy.GoldenSample!) : null;
                using var preparedReference = rawReference is null ? null : PrepareFrame(copy, rawReference, preparationTime);
                var reference = preparedReference ?? rawReference;
                status = InspectionStatus.OK;
                foreach (var tool in copy.Recipe.Tools)
                {
                    CheckBoundary();
                    if (!tool.Enabled)
                    {
                        tools.Add(new(tool.Id, tool.Name, InspectionStatus.NOT_INSPECTED, 0, "工具已停用。", []));
                        continue;
                    }
                    var stepTimer = Stopwatch.StartNew();
                    NativeToolResult? native = null;
                    try
                    {
                        native = ToolExecutor.Execute(candidate, reference, tool, render, copy.Calibration);
                        CheckBoundary();
                        var stepStatus = native.StatusOverride ??
                            (native.Passed ? InspectionStatus.OK : InspectionStatus.NG);
                        tools.Add(new(tool.Id, tool.Name, stepStatus, stepTimer.Elapsed.TotalMilliseconds,
                            native.Note, native.Findings) { Measurements = native.Measurements, Codes = native.Codes });
                        log.Information("工具 {Tool} 判定 {Status}，耗時 {ElapsedMs:F3} ms，缺陷 {Count}",
                            tool.Name, stepStatus, stepTimer.Elapsed.TotalMilliseconds, native.Findings.Length);
                        // 顯示第一個失敗工具；無失敗時顯示最後一個成功工具。
                        if (native.Overlay is not null && (overlay is null || status == InspectionStatus.OK))
                        {
                            overlay?.Dispose();
                            overlay = native.Overlay;
                            overlayName = tool.Name;
                            native = native with { Overlay = null };
                        }
                        if (stepStatus == InspectionStatus.ERROR)
                        {
                            status = InspectionStatus.ERROR;
                            break;
                        }
                        if (stepStatus == InspectionStatus.NG) status = InspectionStatus.NG;
                    }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        var failure = error is TimeoutException ? InspectionStatus.TIMEOUT
                            : error is OperationCanceledException ? InspectionStatus.NOT_INSPECTED : InspectionStatus.ERROR;
                        tools.Add(new(tool.Id, tool.Name, failure, stepTimer.Elapsed.TotalMilliseconds, error.Message, []));
                        throw;
                    }
                    finally { native?.Overlay?.Dispose(); }
                }
                CheckBoundary();
                detail = status == InspectionStatus.OK ? "所有啟用工具均符合允收規則。" :
                    "未通過：" + string.Join("、", tools.Where(t =>
                        t.Status is InspectionStatus.NG or InspectionStatus.ERROR).Select(t => t.Name));
                if (overlay is not null)
                {
                    detail += $" 疊圖：{overlayName}。";
                    using var stream = new MemoryStream();
                    overlay.Save(stream, ImageFormat.Png);
                    overlayBytes = stream.ToArray();
                }
                CheckBoundary();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (error is ImageAcquisitionException acquisition && acquisition.Request == request)
                {
                    encoded = acquisition.CopyEncodedBytes();
                    source = acquisition.SourcePath;
                    sourceHash = acquisition.SourceHash;
                }
                else if (error is ImageAcquisitionCanceledException cancelled && cancelled.Request == request)
                {
                    encoded = cancelled.CopyEncodedBytes();
                    source = cancelled.SourcePath;
                    sourceHash = cancelled.SourceHash;
                }
                status = error is TimeoutException || (error is OperationCanceledException &&
                    !token.IsCancellationRequested && (deadline.IsCancellationRequested || timer.Elapsed >= timeout)) ? InspectionStatus.TIMEOUT
                    : error is OperationCanceledException ? InspectionStatus.NOT_INSPECTED : InspectionStatus.ERROR;
                detail = error.Message;
                log.Warning(error, "檢測未完成：{Status}", status);
                overlay?.Dispose();
                overlay = null;
                overlayBytes = null;
            }

            // 判定完成後再讀一次：執行期間若已低於不足門檻，OK 不得回報為正常成功；NG 非成功判定，維持原狀。
            long? freeAfter = _freeBytes();
            int levelAfter = StorageLevel(freeAfter);
            ReportStorageLevel(levelAfter, freeAfter, requestId);
            if (status == InspectionStatus.OK && levelAfter == 2)
            {
                status = InspectionStatus.ERROR;
                detail = "磁碟空間不足（剩餘 " + MiB(freeAfter) + "，下限 " +
                    (StorageCriticalBytes / BytesPerMiB).ToString("F0", CultureInfo.InvariantCulture) +
                    " MiB），不採計 OK 判定。";
                overlay?.Dispose();
                overlay = null;
                overlayBytes = null;
            }

            if (executionRecipe is not null)
                foreach (var tool in executionRecipe.Tools.Where(t => tools.All(r => r.ToolId != t.Id)))
                    tools.Add(new(tool.Id, tool.Name, InspectionStatus.NOT_INSPECTED, 0, "未執行。", []));

            var record = new InspectionRecord(requestId, serial, lot, timestamp, snapshot.Recipe.Id, snapshot.Recipe.Version,
                snapshot.Hash, source, sourceHash, status, timer.Elapsed.TotalMilliseconds, detail, tools.ToArray())
                { Actor = actor, CameraId = cameraId, TriggerId = request.TriggerId, Frame = frameMetadata };
            if (persist)
            {
                try { _results.Insert(record, encoded, overlayBytes); }
                catch (Exception error)
                {
                    faulted = true;
                    AppLog.For("Alarm", "Runtime", "STORAGE_FAULT").ForContext("RequestId", requestId)
                        .Error(error, "必要檢測紀錄保存失敗，進入 Faulted");
                    throw new InvalidOperationException("檢測紀錄保存失敗，已停止接收新工件：" + error.Message, error);
                }
            }
            log.Information("檢測結束，結果 {Status}，耗時 {ElapsedMs:F3} ms，已提交 {Committed}", status, record.ElapsedMs, persist);
            transferred = true;
            return new(record, overlay);
        }
        catch
        {
            faulted = true;
            throw;
        }
        finally
        {
            if (!transferred) overlay?.Dispose();
            Volatile.Write(ref _state, (int)(faulted ? RuntimeState.Faulted : RuntimeState.Ready));
        }
    }

    /// <summary>依剩餘位元組數換算容量等級：0 正常、1 預警、2 不足；讀不到容量時視為正常。</summary>
    internal static int StorageLevel(long? freeBytes) =>
        freeBytes is null ? 0 : freeBytes < StorageCriticalBytes ? 2 : freeBytes < StorageWarningBytes ? 1 : 0;

    /// <summary>容量等級變化時寫入一筆 Alarm 並累計次數；等級不變時不寫入。</summary>
    private void ReportStorageLevel(int level, long? freeBytes, Guid requestId)
    {
        int previous = _spaceLevel;
        _spaceLevel = level;
        if (level == previous) return;
        Interlocked.Increment(ref _spaceAlarms);
        var alarm = AppLog.For("Alarm", "Runtime", "DISK_SPACE").ForContext("RequestId", requestId)
            .ForContext("FreeBytes", freeBytes);
        if (level == 2)
            alarm.Error("磁碟空間不足（剩餘 {Free}，下限 {Limit} MiB）：不執行檢測、不回報正常成功。",
                MiB(freeBytes), StorageCriticalBytes / BytesPerMiB);
        else if (level == 1)
            alarm.Warning("儲存容量預警（剩餘 {Free}，門檻 {Limit} MiB）。", MiB(freeBytes), StorageWarningBytes / BytesPerMiB);
        else
            alarm.Information("磁碟空間恢復至門檻以上（剩餘 {Free}）。", MiB(freeBytes));
    }

    /// <summary>把剩餘位元組數格式化為不因文化而異的 MiB 文字；讀不到時顯示未知。</summary>
    private static string MiB(long? freeBytes) => freeBytes is null ? "未知" :
        (freeBytes.Value / BytesPerMiB).ToString("F0", CultureInfo.InvariantCulture) + " MiB";

    /// <summary>確認綁定快照一致，並在有校正時回傳擁有者需釋放的去畸變影像。</summary>
    internal static VisionImage? PrepareFrame(PublishedRecipe recipe, VisionImage image, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        return PrepareFrame(recipe.Recipe.CalibrationReference, recipe.Calibration, image, now);
    }

    /// <summary>依參照與校正快照是否成對一致，原樣保留或回傳去畸變影像。</summary>
    internal static VisionImage? PrepareFrame(CalibrationReference? reference, CalibrationVersion? calibration,
        VisionImage image, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (reference is null)
        {
            if (calibration is not null)
                throw new InvalidOperationException("未綁定校正的配方不可攜帶校正快照。");
            return null;
        }
        if (calibration is null)
            throw new InvalidOperationException("配方已綁定校正，但校正版本尚未解析，禁止執行。");
        if (calibration.Id != reference.Id || calibration.Version != reference.Version)
            throw new InvalidOperationException("配方參照與已解析的校正版本不一致。");
        return calibration.Undistort(image, now);
    }

    internal void Recover()
    {
        if (Interlocked.CompareExchange(ref _state, (int)RuntimeState.Recovering,
                (int)RuntimeState.Faulted) != (int)RuntimeState.Faulted)
            throw new InvalidOperationException("只有 Faulted 狀態可執行復原。");
        try
        {
            _results.CheckHealth();
            _ = NativeInspector.AbiVersion;
            Volatile.Write(ref _state, (int)RuntimeState.Ready);
        }
        catch
        {
            Volatile.Write(ref _state, (int)RuntimeState.Faulted);
            throw;
        }
    }

    internal static byte[] ReadImageBytes(string source)
    {
        using var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > RecipeRepository.MaxEncodedBytes)
            throw new InvalidDataException("影像檔案不可為空或超過 128 MiB。");
        var buffer = new byte[(int)stream.Length];
        stream.ReadExactly(buffer);
        return buffer;
    }
}
