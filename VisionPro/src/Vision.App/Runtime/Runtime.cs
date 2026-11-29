using System.Diagnostics;
using System.Drawing.Imaging;

namespace VisionPro;

/// <summary>單工件執行，原生呼叫返回後才確認停止或逾時；完成紀錄持久化之前不回傳判定。</summary>
internal sealed class Runtime
{
    private readonly ResultRepository _results;
    private readonly AiModelRepository? _models;
    private readonly MesProductionOutbox? _mes;
    private readonly OcrDataRepository? _ocr;
    private int _state = (int)RuntimeState.Ready;
    internal RuntimeState State => (RuntimeState)Volatile.Read(ref _state);
    internal Runtime(ResultRepository results, AiModelRepository? models = null, MesProductionOutbox? mes = null,
        OcrDataRepository? ocr = null)
    {
        _results = results;
        _models = models;
        _mes = mes;
        _ocr = ocr;
        if (_mes is not null)
        {
            Volatile.Write(ref _state, (int)RuntimeState.Initializing);
            try
            {
                int recovered = _mes.Recover();
                AppLog.For("Communication", "Runtime", "MES_RECOVERY").Information("MES 本機出站復原補入列 {Count} 筆", recovered);
                Volatile.Write(ref _state, (int)RuntimeState.Ready);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Volatile.Write(ref _state, (int)RuntimeState.Faulted);
                AppLog.For("Alarm", "Runtime", "MES_RECOVERY_FAULT").Error(error, "MES 本機出站復原失敗，停止接收新工件");
            }
        }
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
        Guid? requestId = null, Guid? renderToolId = null) => InspectAsync(recipe, new FileImageSource(source), source, serial, lot,
            timeout, token, persist, render, actor, requestId, renderToolId: renderToolId);

    internal Task<InspectionOutput> InspectAsync(PublishedRecipe recipe, IImageSource imageSource, string source,
        string serial, string lot, TimeSpan timeout, CancellationToken token, bool persist = true,
        bool render = true, string? actor = null, Guid? requestId = null, Guid? triggerId = null,
        Guid? renderToolId = null)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(imageSource);
        if (persist && imageSource is HistoryReplayImageSource)
            throw new InvalidOperationException("歷史重檢不得寫入正式生產紀錄。");
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentNullException.ThrowIfNull(lot);
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1L)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        if (requestId == Guid.Empty) throw new ArgumentException("RequestId 不可為空。", nameof(requestId));
        if (triggerId == Guid.Empty) throw new ArgumentException("TriggerId 不可為空。", nameof(triggerId));
        if (renderToolId.HasValue && (persist || !render ||
            !recipe.Recipe.Tools.Any(t => t.Id == renderToolId && t.Enabled)))
            throw new ArgumentException("指定工具影像僅限啟用工具的非持久化預覽。", nameof(renderToolId));
        string cameraId = imageSource.CameraId;
        ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);
        // 無等待佇列：第二個請求必須由呼叫端重試，不會混用影像或覆寫上一個請求。
        if (Interlocked.CompareExchange(ref _state, (int)RuntimeState.Running,
                (int)RuntimeState.Ready) != (int)RuntimeState.Ready)
            throw new InvalidOperationException($"目前狀態 {State} 不接受新工件。");
        try
        {
            if (persist) _results.RequireAdmission();
        }
        catch (Exception error)
        {
            Volatile.Write(ref _state, (int)RuntimeState.Faulted);
            AppLog.For("Alarm", "Runtime", "CAPACITY_ADMISSION").Error(error, "儲存容量健檢失敗，未接受新工件。");
            throw new InvalidOperationException("儲存容量健檢未通過，已停止接收新工件：" + error.Message, error);
        }
        Guid request = requestId ?? Guid.NewGuid();
        var timer = Stopwatch.StartNew();
        var timestamp = DateTimeOffset.UtcNow;
        return Task.Run(() => RunAsync(recipe, imageSource, source, serial, lot, timeout, token,
            persist, render, actor, new ImageRequest(request, triggerId ?? request), cameraId, timer, timestamp, renderToolId));
    }

    private async Task<InspectionOutput> RunAsync(PublishedRecipe snapshot, IImageSource imageSource,
        string source, string serial, string lot, TimeSpan timeout, CancellationToken token, bool persist,
        bool render, string? actor, ImageRequest request, string cameraId, Stopwatch timer, DateTimeOffset timestamp,
        Guid? renderToolId)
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
        VisionImage? displayImage = null;
        bool displayProcessed = false;
        PlanarImagePlane displayPlane = PlanarImagePlane.Raw;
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
                executionRecipe = copy.Recipe;
                if (imageSource is HistoryReplayImageSource replay)
                {
                    if (AcquisitionRules.HistoryBlockReason(copy.Recipe.Acquisition, replay.OriginalCameraId,
                        replay.OriginalFrame) is { } reason) throw new InvalidDataException(reason);
                }
                else if (persist) AcquisitionRules.CheckCamera(copy.Recipe.Acquisition, cameraId);
                using var frame = await imageSource.AcquireAsync(request, deadline.Token).ConfigureAwait(false);
                if (frame.Metadata.RequestId != requestId || frame.Metadata.TriggerId != request.TriggerId ||
                    frame.Metadata.CameraId != cameraId || frame.Metadata.FrameId == Guid.Empty ||
                    frame.Metadata.Timestamp == default)
                    throw new InvalidDataException("取像識別與工件請求不一致。");
                FramePixelFormat nativeFormat = AcquisitionRules.FormatOf(frame.Image);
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
                AcquisitionRules.CheckFrame(copy.Recipe.Acquisition, frameMetadata);
                CheckBoundary();
                using var corrected = copy.Recipe.Calibration?.Undistort(frame.Image, timestamp);
                var candidate = corrected ?? frame.Image;
                if (copy.Recipe.PlanarCalibration is { } planar)
                {
                    // Offline raw optical setup is declared by the engineer; image files cannot attest hardware geometry.
                    string planeIdentity = copy.Recipe.Calibration is { } intrinsics
                        ? PlanarCalibrationRepository.Hash(CalibrationRepository.Payload(intrinsics)) : planar.PlaneIdentity;
                    planar.RequireApplicable(candidate, timestamp,
                        corrected is null ? PlanarImagePlane.Raw : PlanarImagePlane.Undistorted, planeIdentity);
                }
                using var referenceOriginal = copy.Recipe.Tools.Any(t => t.Enabled &&
                    (RecipeRepository.RequiresGolden(t.Kind) || t.Preprocessing?.ApplyToGolden == true))
                    ? NativeInspector.Open(copy.GoldenSample!) : null;
                using var referenceCorrected = referenceOriginal is null ? null : copy.Recipe.Calibration?.Undistort(referenceOriginal, timestamp);
                var reference = referenceCorrected ?? referenceOriginal;
                if (copy.Recipe.FlowParallelism.HasValue)
                {
                    using var graph = await FlowExecutor.RunAsync(copy.Recipe, candidate, reference, tools,
                        render, renderToolId, _models, _ocr, serial, lot, deadline.Token, CheckBoundary,
                        row => log.Information("DAG 工具 {Tool} 判定 {Status}，耗時 {ElapsedMs:F3} ms，缺陷 {Count}",
                            row.Name, row.Status, row.ElapsedMs, row.Findings.Length)).ConfigureAwait(false);
                    status = graph.Status;
                    overlay = graph.Overlay;
                    displayImage = graph.Display;
                    graph.Overlay = null;
                    graph.Display = null;
                    displayProcessed = graph.Processed;
                    displayPlane = corrected is null ? PlanarImagePlane.Raw : PlanarImagePlane.Undistorted;
                    overlayName = graph.OverlayName;
                }
                else
                {
                using var pipeline = new InspectionImagePipeline(candidate, reference);
                bool processed = false;
                Point? fixtureOffset = null;
                bool judged = false;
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
                        var effectiveTool = tool;
                        bool renderStep = render && (!renderToolId.HasValue || tool.Id == renderToolId.Value);
                        if (tool.UseFixture)
                        {
                            if (fixtureOffset is not { } offset || tool.Region is not { } region)
                                throw new InvalidDataException("尚未建立有效 Fixture。");
                            var shifted = region with { X = checked(region.X + offset.X), Y = checked(region.Y + offset.Y) };
                            if (!shifted.Fits(candidate.Width, candidate.Height))
                                throw new InvalidDataException("Fixture 轉換後 ROI 超出影像範圍。");
                            effectiveTool = tool with { Region = shifted };
                        }
                        if (tool.Kind == ToolKind.Preprocess)
                        {
                            pipeline.Apply(tool.Preprocessing!, effectiveTool.Region, tool.Region);
                            processed = true;
                            native = new NativeToolResult(true, "前處理完成（不單獨判定工件）。", [],
                                renderStep ? NativeInspector.Preview(pipeline.Candidate) : null);
                        }
                        else
                            native = ToolExecutor.Execute(pipeline.Candidate, pipeline.Reference, effectiveTool, renderStep,
                                _models, deadline.Token, copy.Recipe.PlanarCalibration, _ocr, serial, lot);
                        if (native.FixtureOffset is { } established)
                        {
                            if (!native.Passed || tool.Template?.EstablishFixture != true ||
                                tool.Template.Pattern is { IsTranslationOnly: false })
                                throw new InvalidDataException("非有效平移定位不可建立 Fixture。");
                            fixtureOffset = established;
                        }
                        CheckBoundary();
                        var stepStatus = native.Passed ? InspectionStatus.OK : InspectionStatus.NG;
                        tools.Add(new(tool.Id, tool.Name, stepStatus, stepTimer.Elapsed.TotalMilliseconds,
                            native.Note, native.Findings) { Measurements = native.Measurements, Codes = native.Codes,
                                ToolVersion = ToolExecutor.Version(tool), AiObjects = native.AiObjects,
                                Barcodes = native.Barcodes, Ocr = native.Ocr });
                        log.Information("工具 {Tool} 判定 {Status}，耗時 {ElapsedMs:F3} ms，缺陷 {Count}",
                            tool.Name, stepStatus, stepTimer.Elapsed.TotalMilliseconds, native.Findings.Length);
                        // 顯示第一個失敗工具；無失敗時顯示最後一個成功工具。
                        if (native.Overlay is not null && (overlay is null || status == InspectionStatus.OK))
                        {
                            // Translation overlays are drawn in reference coordinates, including
                            // invalid borders. Do not associate candidate samples with them.
                            var nextDisplay = tool.Kind == ToolKind.GoldenDifference &&
                                tool.Alignment == AlignmentMode.Translation
                                ? null : NativePixelAccess.Retain(pipeline.Candidate);
                            displayImage?.Dispose();
                            displayImage = nextDisplay;
                            displayProcessed = processed;
                            displayPlane = corrected is null ? PlanarImagePlane.Raw : PlanarImagePlane.Undistorted;
                            overlay?.Dispose();
                            overlay = native.Overlay;
                            overlayName = tool.Name;
                            native = native with { Overlay = null };
                        }
                        if (stepStatus == InspectionStatus.NG) status = InspectionStatus.NG;
                        if (tool.Kind != ToolKind.Preprocess) judged = true;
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
                if (!judged && status == InspectionStatus.OK) status = InspectionStatus.NOT_INSPECTED;
                }
                detail = status == InspectionStatus.OK ? "所有啟用工具均符合允收規則。" :
                    status == InspectionStatus.NOT_INSPECTED ? "只執行影像前處理；未進行工件判定。" :
                    "未通過：" + string.Join("、", tools.Where(t => t.Status == InspectionStatus.NG).Select(t => t.Name));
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
                displayImage?.Dispose();
                displayImage = null;
                overlayBytes = null;
            }

            if (executionRecipe is not null)
            {
                foreach (var tool in executionRecipe.Tools.Where(t => tools.All(r => r.ToolId != t.Id)))
                    tools.Add(new(tool.Id, tool.Name, InspectionStatus.NOT_INSPECTED, 0, "未執行。", []));
                if (executionRecipe.FlowParallelism.HasValue)
                {
                    var byId = tools.ToDictionary(t => t.ToolId);
                    tools = executionRecipe.Tools.Select(t => byId[t.Id]).ToList();
                }
            }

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
                try
                {
                    // The committed record is immutable. A crash or failure after commit
                    // is recovered from the saved opt-in windows before another part is admitted.
                    // Cancellation after durable commit must not discard required outbox work.
                    if (_mes?.OnCommitted(record) is { } queued)
                        log.ForContext("PayloadHash", queued.PayloadHash).Information("MES 結果已本機持久入列（尚未送達）");
                }
                catch (Exception error)
                {
                    faulted = true;
                    AppLog.For("Alarm", "Runtime", "MES_OUTBOX_FAULT").ForContext("RequestId", requestId)
                        .Error(error, "檢測已提交，但必要 MES 出站入列失敗，進入 Faulted");
                    throw new InvalidOperationException("檢測已保存，但 MES 出站入列失敗；已停止新工件，請復原：" + error.Message, error);
                }
            }
            log.Information("檢測結束，結果 {Status}，耗時 {ElapsedMs:F3} ms，已提交 {Committed}", status, record.ElapsedMs, persist);
            transferred = true;
            return new(record, overlay) { DisplayImage = displayImage, DisplayProcessed = displayProcessed,
                DisplayPlane = displayPlane };
        }
        catch
        {
            faulted = true;
            throw;
        }
        finally
        {
            if (!transferred)
            {
                overlay?.Dispose();
                displayImage?.Dispose();
            }
            Volatile.Write(ref _state, (int)(faulted ? RuntimeState.Faulted : RuntimeState.Ready));
        }
    }

    internal void Recover()
    {
        if (Interlocked.CompareExchange(ref _state, (int)RuntimeState.Recovering,
                (int)RuntimeState.Faulted) != (int)RuntimeState.Faulted)
            throw new InvalidOperationException("只有 Faulted 狀態可執行復原。");
        try
        {
            _results.RequireAdmission();
            _results.CheckHealth();
            _ = NativeInspector.AbiVersion;
            _ = _mes?.Recover();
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
