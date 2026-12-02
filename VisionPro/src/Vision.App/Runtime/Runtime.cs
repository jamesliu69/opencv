using Serilog;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;

namespace VisionPro
{
    /// <summary>指定工程預覽的取像原圖、單步前處理輸出或候選分割階段。</summary>
    internal readonly record struct ToolStagePreview(int? PreprocessingIndex, SegmentationPreviewStage? Segmentation, bool Original = false);

    /// <summary>單工件執行，原生呼叫返回後才確認停止或逾時；完成紀錄持久化之前不回傳判定。</summary>
    internal sealed class Runtime
    {
        /// <summary>結果磁碟剩餘空間低於此值時記錄儲存容量預警，檢測照常執行。</summary>
        internal const long StorageWarningBytes = 5L * 1024 * 1024 * 1024;

        /// <summary>結果磁碟剩餘空間低於此值時不取像、不執行工具且不回報 OK，並記錄磁碟空間不足警示。</summary>
        internal const long StorageCriticalBytes = 1L * 1024 * 1024 * 1024;

        private const double BytesPerMiB = 1024d * 1024d;

        // 結果磁碟剩餘空間的讀數來源；驗證以注入讀數重現空間不足，讀不到時為 null。
        private readonly Func<long?> _freeBytes;

        // 未注入讀數時，容量等級沿用結果存放區的維護設定（Warning/Minimum MiB），而非固定常數。
        private readonly bool                 _injectedFreeBytes;
        private readonly MesProductionOutbox? _mes;
        private readonly AiModelRepository?   _models;
        private readonly OcrDataRepository?   _ocr;

        private readonly ResultRepository _results;
        private          int              _spaceAlarms;

        // 上次已警示的容量等級：0 正常、1 預警、2 不足；等級未變時不重複寫 Alarm。
        private int _spaceLevel;

        private int _state = (int)RuntimeState.Ready;

        internal Runtime(ResultRepository results, AiModelRepository? models = null, MesProductionOutbox? mes = null, OcrDataRepository? ocr = null, Func<long?>? freeBytes = null)
        {
            _results           = results;
            _models            = models;
            _mes               = mes;
            _ocr               = ocr;
            _freeBytes         = freeBytes ?? (() => results.FreeBytes);
            _injectedFreeBytes = freeBytes is not null;

            if(_mes is not null)
            {
                Volatile.Write(ref _state, (int)RuntimeState.Initializing);

                try
                {
                    int recovered = _mes.Recover();
                    AppLog.For("Communication", "Runtime", "MES_RECOVERY").Information("MES 本機出站復原補入列 {Count} 筆", recovered);
                    Volatile.Write(ref _state, (int)RuntimeState.Ready);
                }
                catch(Exception error) when(error is not OutOfMemoryException)
                {
                    Volatile.Write(ref _state, (int)RuntimeState.Faulted);
                    AppLog.For("Alarm", "Runtime", "MES_RECOVERY_FAULT").Error(error, "MES 本機出站復原失敗，停止接收新工件");
                }
            }
        }

        /// <summary>本次程序因容量等級變化而寫入 Alarm 的次數。</summary>
        internal int SpaceAlarmCount { get => Volatile.Read(ref _spaceAlarms); }

        internal RuntimeState State { get => (RuntimeState)Volatile.Read(ref _state); }

        internal void PauseAtBoundary()
        {
            if(Interlocked.CompareExchange(ref _state, (int)RuntimeState.Paused, (int)RuntimeState.Ready) != (int)RuntimeState.Ready)
            {
                throw new InvalidOperationException("只有工件週期邊界的 Ready 狀態可以暫停。");
            }
        }

        internal void ResumeFromPause()
        {
            if(Interlocked.CompareExchange(ref _state, (int)RuntimeState.Ready, (int)RuntimeState.Paused) != (int)RuntimeState.Paused)
            {
                throw new InvalidOperationException("只有 Paused 狀態可以繼續。");
            }
        }

        internal Task<InspectionOutput> InspectAsync(PublishedRecipe recipe, string source, string serial, string lot, TimeSpan timeout, CancellationToken token, bool persist = true, bool render = true, string? actor = null, Guid? requestId = null, Guid? renderToolId = null, ToolStagePreview? toolStage = null) => InspectAsync(recipe, new FileImageSource(source), source, serial, lot, timeout, token, persist, render, actor, requestId, renderToolId: renderToolId, toolStage: toolStage);

        internal Task<InspectionOutput> InspectAsync(PublishedRecipe recipe, IImageSource imageSource, string source, string serial, string lot, TimeSpan timeout, CancellationToken token, bool persist = true, bool render = true, string? actor = null, Guid? requestId = null, Guid? triggerId = null, Guid? renderToolId = null, ToolStagePreview? toolStage = null)
        {
            ArgumentNullException.ThrowIfNull(recipe);
            ArgumentNullException.ThrowIfNull(imageSource);

            if(persist && imageSource is HistoryReplayImageSource)
            {
                throw new InvalidOperationException("歷史重檢不得寫入正式生產紀錄。");
            }
            ArgumentException.ThrowIfNullOrWhiteSpace(source);
            ArgumentException.ThrowIfNullOrWhiteSpace(serial);
            ArgumentNullException.ThrowIfNull(lot);

            if(timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1L)
            {
                throw new ArgumentOutOfRangeException(nameof(timeout));
            }

            if(requestId == Guid.Empty)
            {
                throw new ArgumentException("RequestId 不可為空。", nameof(requestId));
            }

            if(triggerId == Guid.Empty)
            {
                throw new ArgumentException("TriggerId 不可為空。", nameof(triggerId));
            }

            if(renderToolId.HasValue && (persist || !render || !recipe.Recipe.Tools.Any(t => t.Id == renderToolId && t.Enabled)))
            {
                throw new ArgumentException("指定工具影像僅限啟用工具的非持久化預覽。", nameof(renderToolId));
            }

            if(toolStage is { } stage)
            {
                var selected = recipe.Recipe.Tools.FirstOrDefault(t => t.Id == renderToolId);

                if(selected is null
                || (stage.PreprocessingIndex, stage.Segmentation, stage.Original) switch
                   {
                       (null, null, true)              => false,
                       (int index, null, false)        => index < 0                     || index >= (selected.PreprocessingSteps?.Length ?? 0),
                       (null, { } segmentation, false) => !Enum.IsDefined(segmentation) || !AdvancedToolRules.SupportsSegmentationPreview(selected),
                       var _                           => true,
                   })
                {
                    throw new ArgumentException("工具未提供指定的影像階段。", nameof(toolStage));
                }
            }
            string cameraId = imageSource.CameraId;
            ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);

            // 無等待佇列：第二個請求必須由呼叫端重試，不會混用影像或覆寫上一個請求。
            if(Interlocked.CompareExchange(ref _state, (int)RuntimeState.Running, (int)RuntimeState.Ready) != (int)RuntimeState.Ready)
            {
                throw new InvalidOperationException($"目前狀態 {State} 不接受新工件。");
            }

            try
            {
                if(persist)
                {
                    _results.RequireAdmission();
                }
            }
            catch(Exception error)
            {
                Volatile.Write(ref _state, (int)RuntimeState.Faulted);
                AppLog.For("Alarm", "Runtime", "CAPACITY_ADMISSION").Error(error, "儲存容量健檢失敗，未接受新工件。");
                throw new InvalidOperationException("儲存容量健檢未通過，已停止接收新工件：" + error.Message, error);
            }
            Guid request   = requestId ?? Guid.NewGuid();
            var  timer     = Stopwatch.StartNew();
            var  timestamp = DateTimeOffset.UtcNow;
            return Task.Run(() => RunAsync(recipe, imageSource, source, serial, lot, timeout, token, persist, render, actor, new ImageRequest(request, triggerId ?? request), cameraId, timer, timestamp, renderToolId, toolStage));
        }

        /// <summary>取得原始工件、先套用綁定校正，再執行工具並保存完整結果。</summary>
        private async Task<InspectionOutput> RunAsync(PublishedRecipe snapshot, IImageSource imageSource, string source, string serial, string lot, TimeSpan timeout, CancellationToken token, bool persist, bool render, string? actor, ImageRequest request, string cameraId, Stopwatch timer, DateTimeOffset timestamp, Guid? renderToolId, ToolStagePreview? toolStage)
        {
            Guid requestId = request.RequestId;
            var  log       = AppLog.For("Inspection", "Runtime", "INSPECTION").ForContext("RequestId", requestId).ForContext("RecordId", requestId).ForContext("RecipeVersion", snapshot.Recipe.Version);
            log.Information("開始檢測，Serial={Serial} Lot={Lot} Persist={Persist}", serial, lot, persist);
            using var deadline  = CancellationTokenSource.CreateLinkedTokenSource(token);
            TimeSpan  remaining = timeout - timer.Elapsed;

            if(remaining <= TimeSpan.Zero)
            {
                deadline.Cancel();
            }
            else
            {
                deadline.CancelAfter(remaining);
            }
            FrameMetadata?   frameMetadata    = null;
            var              tools            = new List<ToolResult>();
            Bitmap?          overlay          = null;
            VisionImage?     displayImage     = null;
            bool             displayProcessed = false;
            PlanarImagePlane displayPlane     = PlanarImagePlane.Raw;
            byte[]?          encoded          = null;
            byte[]?          overlayBytes     = null;
            string           sourceHash       = "";
            string           detail           = "";
            string           overlayName      = "";
            Guid?            overlayToolId    = null;
            Recipe?          executionRecipe  = null;
            InspectionStatus status           = InspectionStatus.NOT_INSPECTED;
            string?          outerFailureCode = null;
            bool             transferred      = false;
            bool             faulted          = false;

            void CheckBoundary()
            {
                token.ThrowIfCancellationRequested();

                if(timer.Elapsed >= timeout || deadline.IsCancellationRequested)
                {
                    throw new TimeoutException("檢測已超過設定時限。");
                }
            }

            try
            {
                try
                {
                    CheckBoundary();
                    outerFailureCode = InspectionErrorCodes.RecipeError;
                    RecipeRepository.VerifySnapshot(snapshot, persist);

                    // 複製並再次驗證快照，隔離呼叫端的可變陣列。
                    var copy = RecipeRepository.CreatePreview(snapshot.Recipe, snapshot.GoldenSample);

                    if(!string.Equals(copy.Hash, snapshot.Hash, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException("配方快照於讀取時變更。");
                    }
                    copy            = copy with { Calibration = snapshot.Calibration is { } resolved ? CalibrationRepository.Parse(CalibrationRepository.Payload(resolved)) : null };
                    executionRecipe = copy.Recipe;

                    // 容量不足時不取像、不執行工具，由下方統一轉為 ERROR 紀錄，絕不回報 OK。
                    outerFailureCode = InspectionErrorCodes.InternalError;
                    long? freeBefore  = _freeBytes();
                    int   levelBefore = CapacityLevel(freeBefore);
                    ReportStorageLevel(levelBefore, freeBefore, requestId);

                    if(levelBefore == 2)
                    {
                        outerFailureCode = InspectionErrorCodes.DiskSpace;
                        throw new IOException("磁碟空間不足（剩餘 " + MiB(freeBefore) + "，下限 " + (StorageCriticalBytes / BytesPerMiB).ToString("F0", CultureInfo.InvariantCulture) + " MiB），未執行檢測。");
                    }

                    outerFailureCode = InspectionErrorCodes.RecipeError;
                    if(imageSource is HistoryReplayImageSource replay)
                    {
                        if(AcquisitionRules.HistoryBlockReason(copy.Recipe.Acquisition, replay.OriginalCameraId, replay.OriginalFrame) is { } reason)
                        {
                            throw new InvalidDataException(reason);
                        }
                    }
                    else if(persist)
                    {
                        AcquisitionRules.CheckCamera(copy.Recipe.Acquisition, cameraId);
                    }
                    outerFailureCode = InspectionErrorCodes.AcquisitionError;
                    using var frame = await imageSource.AcquireAsync(request, deadline.Token).ConfigureAwait(false);

                    if(frame.Metadata.RequestId != requestId || frame.Metadata.TriggerId != request.TriggerId || frame.Metadata.CameraId != cameraId || frame.Metadata.FrameId == Guid.Empty || frame.Metadata.Timestamp == default(DateTimeOffset))
                    {
                        throw new InvalidDataException("取像識別與工件請求不一致。");
                    }
                    FramePixelFormat nativeFormat = AcquisitionRules.FormatOf(frame.Image);

                    if(frame.Metadata.PixelFormat != nativeFormat || frame.Metadata.Width != frame.Image.Width || frame.Metadata.Height != frame.Image.Height || frame.Metadata.Stride != frame.Image.Stride)
                    {
                        throw new InvalidDataException("取像 metadata 與原生影像不一致。");
                    }
                    byte[] captured = frame.CopyEncodedBytes();

                    if(captured.Length == 0 || ResultFileCodec.Hash(captured) != frame.SourceHash)
                    {
                        throw new InvalidDataException("取像原始資料雜湊不一致。");
                    }
                    frameMetadata = frame.Metadata;
                    encoded       = captured;
                    source        = frame.Source;
                    sourceHash    = frame.SourceHash;
                    log           = log.ForContext("FrameId", frameMetadata.FrameId);
                    AcquisitionRules.CheckFrame(copy.Recipe.Acquisition, frameMetadata);
                    outerFailureCode = InspectionErrorCodes.RecipeError;
                    CheckBoundary();
                    DateTimeOffset      preparationTime      = DateTimeOffset.UtcNow;
                    CalibrationVersion? effectiveCalibration = copy.Calibration ?? copy.Recipe.Calibration;

                    // A reference without a resolved snapshot is an error, never an implicit raw image.
                    using VisionImage? corrected = PrepareFrame(copy, frame.Image, preparationTime);
                    VisionImage        candidate = corrected ?? frame.Image;

                    if(copy.Recipe.PlanarCalibration is { } planar)
                    {
                        // Offline raw optical setup is declared by the engineer; image files cannot attest hardware geometry.
                        string planeIdentity = effectiveCalibration is { } intrinsics ? PlanarCalibrationRepository.Hash(CalibrationRepository.Payload(intrinsics)) : planar.PlaneIdentity;
                        planar.RequireApplicable(candidate, timestamp, corrected is null ? PlanarImagePlane.Raw : PlanarImagePlane.Undistorted, planeIdentity);
                    }
                    using VisionImage? referenceOriginal  = copy.Recipe.Tools.Any(t => t.Enabled && (RecipeRepository.RequiresGolden(t.Kind) || PreprocessingRules.UsesGolden(t))) ? NativeInspector.Open(copy.GoldenSample!) : null;
                    using VisionImage? referenceCorrected = referenceOriginal is null ? null : PrepareFrame(copy, referenceOriginal, preparationTime);
                    VisionImage?       reference          = referenceCorrected ?? referenceOriginal;
                    bool               renderTools        = render && toolStage?.Original != true;

                    if(copy.Recipe.FlowParallelism.HasValue)
                    {
                        using FlowExecutor.Output graph = await FlowExecutor.RunAsync(copy.Recipe, candidate, reference, tools, renderTools, renderToolId, _models, _ocr, serial, lot, deadline.Token, CheckBoundary, row => log.Information("DAG 工具 {Tool} 判定 {Status}，耗時 {ElapsedMs:F3} ms，缺陷 {Count}", row.Name, row.Status, row.ElapsedMs, row.Findings.Length), calibration: copy.Calibration ?? copy.Recipe.Calibration, toolStage: toolStage).ConfigureAwait(false);
                        status           = graph.Status;
                        overlay          = graph.Overlay;
                        displayImage     = graph.Display;
                        graph.Overlay    = null;
                        graph.Display    = null;
                        displayProcessed = graph.Processed;
                        displayPlane     = corrected is null ? PlanarImagePlane.Raw : PlanarImagePlane.Undistorted;
                        overlayName      = graph.OverlayName;
                        overlayToolId    = graph.OverlayToolId;
                    }
                    else
                    {
                        outerFailureCode = InspectionErrorCodes.RecipeError;
                        using InspectionImagePipeline pipeline      = new(candidate, reference);
                        bool                          processed     = false;
                        Point?                        fixtureOffset = null;
                        bool                          judged        = false;
                        status = InspectionStatus.OK;
                        outerFailureCode = InspectionErrorCodes.InternalError;

                        foreach(InspectionTool tool in copy.Recipe.Tools)
                        {
                            CheckBoundary();

                            if(!tool.Enabled)
                            {
                                tools.Add(new ToolResult(tool.Id, tool.Name, InspectionStatus.NOT_INSPECTED, 0, "工具已停用。", []));
                                continue;
                            }
                            Stopwatch         stepTimer = Stopwatch.StartNew();
                            NativeToolResult? native    = null;

                            try
                            {
                                InspectionTool    effectiveTool  = tool;
                                bool              renderStep     = renderTools && (!renderToolId.HasValue || tool.Id == renderToolId.Value);
                                ToolStagePreview? requestedStage = renderStep ? toolStage : null;

                                if(tool.UseFixture)
                                {
                                    if(fixtureOffset is not { } offset)
                                    {
                                        throw new InvalidDataException("尚未建立有效 Fixture。");
                                    }
                                    effectiveTool = TranslateFixture(tool, offset, pipeline.Candidate.Width, pipeline.Candidate.Height);
                                }
                                using InspectionImagePipeline local     = new(pipeline.Candidate, pipeline.Reference);
                                using VisionImage?            stepImage = local.ApplySequence(effectiveTool.PreprocessingSteps, requestedStage?.PreprocessingIndex, CheckBoundary);

                                if(tool.Kind == ToolKind.Preprocess)
                                {
                                    pipeline.Apply(tool.Preprocessing!, effectiveTool.Region, tool.Region);
                                    processed = true;
                                    native    = new NativeToolResult(true, "前處理完成（不單獨判定工件）。", [], renderStep ? NativeInspector.Preview(pipeline.Candidate) : null);
                                }
                                else
                                {
                                    native = ToolExecutor.Execute(local.Candidate, local.Reference, effectiveTool, renderStep && stepImage is null, _models, deadline.Token, copy.Recipe.PlanarCalibration, _ocr, serial, lot, calibration: copy.Calibration ?? copy.Recipe.Calibration, previewStage: requestedStage?.Segmentation);
                                }

                                if(stepImage is not null)
                                {
                                    native = native with { Overlay = NativeInspector.Preview(stepImage) };
                                }

                                if(native.FixtureOffset is { } established)
                                {
                                    if(!native.Passed || tool.Template?.EstablishFixture != true || tool.Template.Pattern is { IsTranslationOnly: false })
                                    {
                                        throw new InvalidDataException("非有效平移定位不可建立 Fixture。");
                                    }
                                    fixtureOffset = established;
                                }
                                CheckBoundary();
                                InspectionStatus stepStatus = native.StatusOverride ?? (native.Passed ? InspectionStatus.OK : InspectionStatus.NG);
                                string? toolErrorCode = stepStatus == InspectionStatus.ERROR ? native.ErrorCode ?? InspectionErrorCodes.ToolError : native.ErrorCode;
                                tools.Add(new ToolResult(tool.Id, tool.Name, stepStatus, stepTimer.Elapsed.TotalMilliseconds, native.Note, native.Findings) { ErrorCode = toolErrorCode, Measurements = native.Measurements, Codes = native.Codes, ToolVersion = ToolExecutor.Version(tool), AiObjects = native.AiObjects, Barcodes = native.Barcodes, Ocr = native.Ocr });
                                log.Information("工具 {Tool} 判定 {Status}，耗時 {ElapsedMs:F3} ms，缺陷 {Count}", tool.Name, stepStatus, stepTimer.Elapsed.TotalMilliseconds, native.Findings.Length);

                                // 顯示第一個失敗工具；無失敗時顯示最後一個成功工具。
                                if(native.Overlay is not null && (overlay is null || status == InspectionStatus.OK))
                                {
                                    // Translation overlays are drawn in reference coordinates, including
                                    // invalid borders. Do not associate candidate samples with them.
                                    VisionImage? nextDisplay = requestedStage?.Segmentation is not null || (stepImage is null && tool.Kind == ToolKind.GoldenDifference && tool.Alignment == AlignmentMode.Translation) ? null : NativePixelAccess.Retain(stepImage ?? (tool.Kind == ToolKind.Preprocess ? pipeline.Candidate : local.Candidate));
                                    displayImage?.Dispose();
                                    displayImage     = nextDisplay;
                                    displayProcessed = processed || tool.PreprocessingSteps is not null;
                                    displayPlane     = corrected is null ? PlanarImagePlane.Raw : PlanarImagePlane.Undistorted;
                                    overlay?.Dispose();
                                    overlay       = native.Overlay;
                                    overlayName   = tool.Name;
                                    overlayToolId = tool.Id;
                                    native        = native with { Overlay = null };
                                }

                                if(stepStatus == InspectionStatus.ERROR)
                                {
                                    status = InspectionStatus.ERROR;
                                    break;
                                }

                                if(stepStatus == InspectionStatus.NG)
                                {
                                    status = InspectionStatus.NG;
                                }

                                if(tool.Kind != ToolKind.Preprocess)
                                {
                                    judged = true;
                                }
                            }
                            catch(Exception error) when(error is not OutOfMemoryException)
                            {
                                bool timedOut = error is TimeoutException || error is OperationCanceledException && !token.IsCancellationRequested && (deadline.IsCancellationRequested || timer.Elapsed >= timeout);
                                bool callerCancelled = error is OperationCanceledException && token.IsCancellationRequested;
                                InspectionStatus failure = timedOut ? InspectionStatus.TIMEOUT : callerCancelled ? InspectionStatus.NOT_INSPECTED : InspectionStatus.ERROR;
                                string errorCode = timedOut ? InspectionErrorCodes.Timeout : callerCancelled ? InspectionErrorCodes.Cancelled : InspectionErrorCodes.ToolError;
                                tools.Add(new ToolResult(tool.Id, tool.Name, failure, stepTimer.Elapsed.TotalMilliseconds, error.Message, []) { ErrorCode = errorCode });
                                throw;
                            }
                            finally
                            {
                                native?.Overlay?.Dispose();
                            }
                        }
                        outerFailureCode = InspectionErrorCodes.InternalError;
                        CheckBoundary();

                        if(!judged && status == InspectionStatus.OK)
                        {
                            status = InspectionStatus.NOT_INSPECTED;
                        }
                    }

                    if(toolStage?.Original == true)
                    {
                        overlay      = NativeInspector.Preview(frame.Image);
                        displayImage = NativePixelAccess.Retain(frame.Image);
                        displayPlane = PlanarImagePlane.Raw;
                        overlayName  = "取像原圖";
                    }
                    outerFailureCode = InspectionErrorCodes.InternalError;
                    detail = status == InspectionStatus.OK ? "所有啟用工具均符合允收規則。" : status == InspectionStatus.NOT_INSPECTED ? "只執行影像前處理；未進行工件判定。" : "未通過：" + string.Join("、", tools.Where(t => t.Status is InspectionStatus.NG or InspectionStatus.ERROR).Select(t => t.Name));

                    if(overlay is not null)
                    {
                        detail += $" 疊圖：{overlayName}。";
                        using MemoryStream stream = new();
                        overlay.Save(stream, ImageFormat.Png);
                        overlayBytes = stream.ToArray();
                    }
                    CheckBoundary();
                }
                catch(Exception error) when(error is not OutOfMemoryException)
                {
                    if(error is ImageAcquisitionException acquisition && acquisition.Request == request)
                    {
                        encoded    = acquisition.CopyEncodedBytes();
                        source     = acquisition.SourcePath;
                        sourceHash = acquisition.SourceHash;
                    }
                    else if(error is ImageAcquisitionCanceledException cancelled && cancelled.Request == request)
                    {
                        encoded    = cancelled.CopyEncodedBytes();
                        source     = cancelled.SourcePath;
                        sourceHash = cancelled.SourceHash;
                    }
                    bool timedOut = error is TimeoutException || error is OperationCanceledException && !token.IsCancellationRequested && (deadline.IsCancellationRequested || timer.Elapsed >= timeout);
                    bool callerCancelled = error is OperationCanceledException && token.IsCancellationRequested;
                    status = timedOut ? InspectionStatus.TIMEOUT : callerCancelled ? InspectionStatus.NOT_INSPECTED : InspectionStatus.ERROR;
                    outerFailureCode = timedOut ? InspectionErrorCodes.Timeout : callerCancelled ? InspectionErrorCodes.Cancelled : outerFailureCode ?? InspectionErrorCodes.InternalError;
                    detail = error.Message;
                    log.Warning(error, "檢測未完成：{Status}", status);
                    overlay?.Dispose();
                    overlay = null;
                    displayImage?.Dispose();
                    displayImage = null;
                    overlayBytes = null;
                }

                // 判定完成後再讀一次：執行期間若已低於不足門檻，OK 不得回報為正常成功；NG 非成功判定，維持原狀。
                long? freeAfter = null;
                int   levelAfter;

                try
                {
                    freeAfter  = _freeBytes();
                    levelAfter = CapacityLevel(freeAfter);
                    ReportStorageLevel(levelAfter, freeAfter, requestId);
                }
                catch(Exception error) when(error is not OutOfMemoryException)
                {
                    outerFailureCode ??= InspectionErrorCodes.InternalError;

                    if(status == InspectionStatus.OK)
                    {
                        status = InspectionStatus.ERROR;
                        detail = error.Message;
                        overlay?.Dispose();
                        overlay      = null;
                        overlayBytes = null;
                        displayImage?.Dispose();
                        displayImage = null;
                    }
                    levelAfter = 0;
                    log.Warning(error, "檢測後容量讀取失敗");
                }

                if(status == InspectionStatus.OK && levelAfter == 2)
                {
                    status = InspectionStatus.ERROR;
                    detail = "磁碟空間不足（剩餘 " + MiB(freeAfter) + "，下限 " + (StorageCriticalBytes / BytesPerMiB).ToString("F0", CultureInfo.InvariantCulture) + " MiB），不採計 OK 判定。";
                    outerFailureCode = InspectionErrorCodes.DiskSpace;
                    overlay?.Dispose();
                    overlay      = null;
                    overlayBytes = null;
                    displayImage?.Dispose();
                    displayImage = null;
                }

                if(executionRecipe is not null)
                {
                    foreach(InspectionTool tool in executionRecipe.Tools.Where(t => tools.All(r => r.ToolId != t.Id)))
                    {
                        tools.Add(new ToolResult(tool.Id, tool.Name, InspectionStatus.NOT_INSPECTED, 0, "未執行。", []));
                    }

                    if(executionRecipe.FlowParallelism.HasValue)
                    {
                        Dictionary<Guid, ToolResult> byId = tools.ToDictionary(t => t.ToolId);
                        tools = executionRecipe.Tools.Select(t => byId[t.Id]).ToList();
                    }
                }
                string? recordErrorCode = tools.FirstOrDefault(tool => tool.ErrorCode is not null)?.ErrorCode;

                if(recordErrorCode is null && (status is InspectionStatus.ERROR or InspectionStatus.TIMEOUT || status == InspectionStatus.NOT_INSPECTED && outerFailureCode == InspectionErrorCodes.Cancelled))
                {
                    recordErrorCode = outerFailureCode ?? InspectionErrorCodes.InternalError;
                }
                InspectionRecord record = new(requestId, serial, lot, timestamp, snapshot.Recipe.Id, snapshot.Recipe.Version, snapshot.Hash, source, sourceHash, status, timer.Elapsed.TotalMilliseconds, detail, tools.ToArray()) { Actor = actor, CameraId = cameraId, TriggerId = request.TriggerId, Frame = frameMetadata, OverlayToolId = overlay is null ? null : overlayToolId, ErrorCode = recordErrorCode };

                if(persist)
                {
                    try
                    {
                        _results.Insert(record, encoded, overlayBytes);
                    }
                    catch(Exception error)
                    {
                        faulted = true;
                        AppLog.For("Alarm", "Runtime", "STORAGE_FAULT").ForContext("RequestId", requestId).Error(error, "必要檢測紀錄保存失敗，進入 Faulted");
                        throw new InvalidOperationException("檢測紀錄保存失敗，已停止接收新工件：" + error.Message, error);
                    }

                    try
                    {
                        // The committed record is immutable. A crash or failure after commit
                        // is recovered from the saved opt-in windows before another part is admitted.
                        // Cancellation after durable commit must not discard required outbox work.
                        if(_mes?.OnCommitted(record) is { } queued)
                        {
                            log.ForContext("PayloadHash", queued.PayloadHash).Information("MES 結果已本機持久入列（尚未送達）");
                        }
                    }
                    catch(Exception error)
                    {
                        faulted = true;
                        AppLog.For("Alarm", "Runtime", "MES_OUTBOX_FAULT").ForContext("RequestId", requestId).Error(error, "檢測已提交，但必要 MES 出站入列失敗，進入 Faulted");
                        throw new InvalidOperationException("檢測已保存，但 MES 出站入列失敗；已停止新工件，請復原：" + error.Message, error);
                    }
                }
                log.Information("檢測結束，結果 {Status}，耗時 {ElapsedMs:F3} ms，已提交 {Committed}", status, record.ElapsedMs, persist);
                transferred = true;
                return new InspectionOutput(record, overlay) { DisplayImage = displayImage, DisplayProcessed = displayProcessed, DisplayPlane = displayPlane };
            }
            catch
            {
                faulted = true;
                throw;
            }
            finally
            {
                if(!transferred)
                {
                    overlay?.Dispose();
                    displayImage?.Dispose();
                }
                Volatile.Write(ref _state, (int)(faulted ? RuntimeState.Faulted : RuntimeState.Ready));
            }
        }

        /// <summary>依剩餘位元組數換算容量等級：0 正常、1 預警、2 不足；讀不到容量時視為正常。</summary>
        internal static int StorageLevel(long? freeBytes) => freeBytes is null ? 0 : freeBytes < StorageCriticalBytes ? 2 : freeBytes < StorageWarningBytes ? 1 : 0;

        /// <summary>未注入讀數時沿用結果存放區維護設定的容量等級；注入讀數時以固定門檻判定。</summary>
        private int CapacityLevel(long? freeBytes)
        {
            if(!_injectedFreeBytes)
            {
                return _results.Capacity.Level switch
                       {
                           StorageCapacityLevel.Critical => 2,
                           StorageCapacityLevel.Warning  => 1,
                           var _                         => 0,
                       };
            }
            return StorageLevel(freeBytes);
        }

        /// <summary>容量等級變化時寫入一筆 Alarm 並累計次數；等級不變時不寫入。</summary>
        private void ReportStorageLevel(int level, long? freeBytes, Guid requestId)
        {
            int previous = _spaceLevel;
            _spaceLevel = level;

            if(level == previous)
            {
                return;
            }
            Interlocked.Increment(ref _spaceAlarms);
            ILogger alarm = AppLog.For("Alarm", "Runtime", "DISK_SPACE").ForContext("RequestId", requestId).ForContext("FreeBytes", freeBytes);

            if(level == 2)
            {
                alarm.Error("磁碟空間不足（剩餘 {Free}，下限 {Limit} MiB）：不執行檢測、不回報正常成功。", MiB(freeBytes), StorageCriticalBytes / BytesPerMiB);
            }
            else if(level == 1)
            {
                alarm.Warning("儲存容量預警（剩餘 {Free}，門檻 {Limit} MiB）。", MiB(freeBytes), StorageWarningBytes / BytesPerMiB);
            }
            else
            {
                alarm.Information("磁碟空間恢復至門檻以上（剩餘 {Free}）。", MiB(freeBytes));
            }
        }

        /// <summary>把剩餘位元組數格式化為不因文化而異的 MiB 文字；讀不到時顯示未知。</summary>
        private static string MiB(long? freeBytes) => freeBytes is null ? "未知" : (freeBytes.Value / BytesPerMiB).ToString("F0", CultureInfo.InvariantCulture) + " MiB";

        /// <summary>確認綁定快照一致，並在有校正時回傳擁有者需釋放的去畸變影像。</summary>
        internal static VisionImage? PrepareFrame(PublishedRecipe recipe, VisionImage image, DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(recipe);
            ArgumentNullException.ThrowIfNull(image);

            if(recipe.Recipe.CalibrationReference is not null || recipe.Calibration is not null)
            {
                if(recipe.Calibration is { } resolved)
                {
                    RecipeRepository.ValidateCalibrationIdentity(recipe.Recipe, resolved);
                }
                return PrepareFrame(recipe.Recipe.CalibrationReference, recipe.Calibration, image, now);
            }
            return recipe.Recipe.Calibration?.Undistort(image, now);
        }

        /// <summary>Apply one proven integer translation to all ordered rectangles; never shift only the first ROI.</summary>
        internal static InspectionTool TranslateFixture(InspectionTool tool, Point offset, int width, int height)
        {
            if(tool.Region is not { } region || tool.Shapes is not null)
            {
                throw new InvalidDataException("Fixture 需要矩形 ROI。");
            }

            Roi Shift(Roi value)
            {
                Roi shifted = value with { X = checked(value.X + offset.X), Y = checked(value.Y + offset.Y) };

                if(!shifted.Fits(width, height))
                {
                    throw new InvalidDataException("Fixture 轉換後 ROI 超出影像範圍。");
                }
                return shifted;
            }

            Roi shiftedRegion = Shift(region);

            if(tool.Regions is not { } regions)
            {
                return tool with { Region = shiftedRegion };
            }

            if(regions.Count < 2 || regions[0] != region)
            {
                throw new InvalidDataException("Fixture 的 ROI 清單與首項不一致。");
            }
            return tool with { Region = shiftedRegion, Regions = regions.Select(Shift).ToArray() };
        }

        /// <summary>依參照與校正快照是否成對一致，原樣保留或回傳去畸變影像。</summary>
        internal static VisionImage? PrepareFrame(CalibrationReference? reference, CalibrationVersion? calibration, VisionImage image, DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(image);

            if(reference is null)
            {
                if(calibration is not null)
                {
                    throw new InvalidOperationException("未綁定校正的配方不可攜帶校正快照。");
                }
                return null;
            }

            if(calibration is null)
            {
                throw new InvalidOperationException("配方已綁定校正，但校正版本尚未解析，禁止執行。");
            }

            if(calibration.Id != reference.Id || calibration.Version != reference.Version)
            {
                throw new InvalidOperationException("配方參照與已解析的校正版本不一致。");
            }
            return calibration.Undistort(image, now);
        }

        internal void Recover()
        {
            if(Interlocked.CompareExchange(ref _state, (int)RuntimeState.Recovering, (int)RuntimeState.Faulted) != (int)RuntimeState.Faulted)
            {
                throw new InvalidOperationException("只有 Faulted 狀態可執行復原。");
            }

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
            using FileStream stream = new(source, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(stream.Length is <= 0 or > RecipeRepository.MaxEncodedBytes)
            {
                throw new InvalidDataException("影像檔案不可為空或超過 128 MiB。");
            }
            byte[] buffer = new byte[(int)stream.Length];
            stream.ReadExactly(buffer);
            return buffer;
        }
    }
}
