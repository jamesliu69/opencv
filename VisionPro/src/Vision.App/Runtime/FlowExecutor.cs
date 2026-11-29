using System.Diagnostics;

namespace VisionPro;

/// <summary>Runs bounded dependency waves. Stages own immutable native handles.
/// No native operation is abandoned when cancellation/timeout is requested.</summary>
internal static class FlowExecutor
{
    private const long MaximumStageBytes = 512L * 1024 * 1024;

    private sealed class NodeOutput : IDisposable
    {
        internal required ToolResult Result { get; init; }
        internal Exception? Failure { get; init; }
        internal VisionImage? Stage { get; init; }
        internal VisionImage? Reference { get; init; }
        internal Point? Fixture { get; init; }
        internal Bitmap? Overlay { get; set; }
        internal VisionImage? Display { get; set; }
        internal bool Processed { get; init; }
        public void Dispose()
        {
            Overlay?.Dispose();
            Display?.Dispose();
            Stage?.Dispose();
            Reference?.Dispose();
        }
    }

    internal sealed class Output : IDisposable
    {
        internal InspectionStatus Status { get; init; }
        internal Bitmap? Overlay { get; set; }
        internal VisionImage? Display { get; set; }
        internal bool Processed { get; set; }
        internal string OverlayName { get; set; } = "";
        public void Dispose() { Overlay?.Dispose(); Display?.Dispose(); }
    }

    internal static async Task<Output> RunAsync(Recipe recipe, VisionImage candidate, VisionImage? reference,
        List<ToolResult> rows, bool render, Guid? renderToolId, AiModelRepository? models,
        OcrDataRepository? ocr, string serial, string lot, CancellationToken deadlineToken,
        Action checkBoundary, Action<ToolResult> report)
    {
        FlowRules.Validate(recipe, false);
        int parallelism = recipe.FlowParallelism!.Value;
        // Conservative preflight: all potentially retained preprocess pairs, plus
        // at most four simultaneous image/overlay operations. Other native/AI
        // implementation limits remain independently enforced.
        long PairBytes(VisionImage a, VisionImage? b) =>
            (long)a.Stride * a.Height + (b is null ? 0 : (long)b.Stride * b.Height);
        int stageCount = recipe.Tools.Count(t => t.Enabled && t.Kind == ToolKind.Preprocess);
        long pairBytes = PairBytes(candidate, reference);
        long displayBytes = (long)candidate.Width * candidate.Height * 4;
        if (checked(pairBytes * stageCount + (pairBytes + displayBytes) * parallelism) > MaximumStageBytes)
            throw new InvalidDataException("DAG 影像階段預估保留空間超過 512 MiB；請減少前處理階段或平行數。");

        var completed = new Dictionary<Guid, NodeOutput>();
        var pending = new HashSet<Guid>(recipe.Tools.Select(t => t.Id));
        var output = new Output();
        bool transfer = false, judged = false, ng = false, overlayNg = false;
        try
        {
            foreach (var disabled in recipe.Tools.Where(t => !t.Enabled))
            {
                var skipped = Skip(disabled, "工具已停用。");
                completed.Add(disabled.Id, skipped);
                pending.Remove(disabled.Id);
                rows.Add(skipped.Result);
                report(skipped.Result);
            }
            while (pending.Count > 0)
            {
                checkBoundary();
                var wave = recipe.Tools.Where(t => pending.Contains(t.Id) &&
                    t.Flow!.Dependencies.All(completed.ContainsKey)).Take(parallelism).ToArray();
                if (wave.Length == 0) throw new InvalidDataException("DAG 無可執行節點。");
                // Only read the completed dictionary during a wave. All updates
                // and selection of display output are serialized afterward.
                var tasks = wave.Select(tool => Task.Run(() => Execute(tool))).ToArray();
                NodeOutput[] batch;
                try { batch = await Task.WhenAll(tasks).ConfigureAwait(false); }
                catch
                {
                    foreach (var task in tasks)
                        if (task.Status == TaskStatus.RanToCompletion) task.Result.Dispose();
                    throw;
                }
                try
                {
                    for (int i = 0; i < wave.Length; i++)
                    {
                        completed.Add(wave[i].Id, batch[i]);
                        pending.Remove(wave[i].Id);
                    }
                    foreach (var result in batch)
                    {
                        rows.Add(result.Result);
                        report(result.Result);
                    }
                    // All admitted native work has returned before surfacing a
                    // failure or cancellation; no partial result can become OK.
                    if (batch.FirstOrDefault(result => result.Failure is not null)?.Failure is { } error)
                        throw error;
                    checkBoundary();
                    for (int i = 0; i < batch.Length; i++)
                    {
                        var result = batch[i];
                        bool failed = result.Result.Status == InspectionStatus.NG;
                        judged |= wave[i].Kind != ToolKind.Preprocess &&
                            result.Result.Status is InspectionStatus.OK or InspectionStatus.NG;
                        ng |= failed;
                        if (result.Overlay is not null && (!overlayNg || output.Overlay is null))
                        {
                            output.Dispose();
                            output.Overlay = result.Overlay;
                            output.Display = result.Display;
                            output.Processed = result.Processed;
                            output.OverlayName = wave[i].Name;
                            result.Overlay = null;
                            result.Display = null;
                            overlayNg = failed;
                        }
                        result.Overlay?.Dispose();
                        result.Display?.Dispose();
                        result.Overlay = null;
                        result.Display = null;
                    }
                }
                catch
                {
                    foreach (var result in batch)
                        if (!completed.ContainsValue(result)) result.Dispose();
                    throw;
                }
            }
            var finished = new Output
            {
                Status = ng ? InspectionStatus.NG : judged ? InspectionStatus.OK : InspectionStatus.NOT_INSPECTED,
                Overlay = output.Overlay, Display = output.Display, Processed = output.Processed,
                OverlayName = output.OverlayName
            };
            transfer = true;
            return finished;
        }
        finally
        {
            foreach (var result in completed.Values) result.Dispose();
            if (!transfer) output.Dispose();
        }

        NodeOutput Execute(InspectionTool tool)
        {
            var watch = Stopwatch.StartNew();
            var node = tool.Flow!;
            NativeToolResult? native = null;
            VisionImage? stage = null, stageReference = null, display = null;
            try
            {
                checkBoundary();
                if (node.ConditionInput is { } condition)
                {
                    var conditionStatus = completed[condition].Result.Status;
                    if (conditionStatus is not (InspectionStatus.OK or InspectionStatus.NG))
                        throw new InvalidDataException("分支條件來源未完成有效判定。");
                    if ((node.Condition == FlowCondition.OnOk && conditionStatus != InspectionStatus.OK) ||
                        (node.Condition == FlowCondition.OnNg && conditionStatus != InspectionStatus.NG))
                        return Skip(tool, $"條件 {node.Condition} 不成立（來源 {conditionStatus}）。");
                }
                if (node.Dependencies.Any(id => completed[id].Result.Status is not (InspectionStatus.OK or InspectionStatus.NG)))
                    throw new InvalidDataException("必要 DAG 依賴未執行，不能繼續判定。");

                var input = node.ImageInput is { } id ? completed[id] : null;
                using var source = NativePixelAccess.Retain(input is null ? candidate :
                    input.Stage ?? throw new InvalidDataException("前處理影像不存在。"));
                var referenceSource = input is null ? reference : input.Reference;
                using var sourceReference = referenceSource is null ? null : NativePixelAccess.Retain(referenceSource);
                var effective = tool;
                if (tool.UseFixture)
                {
                    var offset = completed[node.FixtureInput!.Value].Fixture ??
                        throw new InvalidDataException("DAG Fixture 未建立有效平移。");
                    var roi = tool.Region!;
                    var shifted = roi with { X = checked(roi.X + offset.X), Y = checked(roi.Y + offset.Y) };
                    if (!shifted.Fits(source.Width, source.Height))
                        throw new InvalidDataException("Fixture 轉換後 ROI 超出影像範圍。");
                    effective = tool with { Region = shifted };
                }
                bool renderStep = render && (!renderToolId.HasValue || renderToolId == tool.Id);
                bool processed = input is not null || tool.Kind == ToolKind.Preprocess;
                if (tool.Kind == ToolKind.Preprocess)
                {
                    using var pipeline = new InspectionImagePipeline(source, sourceReference);
                    pipeline.Apply(tool.Preprocessing!, effective.Region, tool.Region);
                    stage = NativePixelAccess.Retain(pipeline.Candidate);
                    stageReference = pipeline.Reference is { } r ? NativePixelAccess.Retain(r) : null;
                    native = new NativeToolResult(true, "DAG 前處理完成（不單獨判定工件）。", [],
                        renderStep ? NativeInspector.Preview(stage) : null);
                }
                else native = ToolExecutor.Execute(source, sourceReference, effective, renderStep,
                    models, deadlineToken, recipe.PlanarCalibration, ocr, serial, lot);
                if (native.FixtureOffset.HasValue &&
                    (!native.Passed || tool.Template?.EstablishFixture != true ||
                     tool.Template.Pattern is { IsTranslationOnly: false }))
                    throw new InvalidDataException("DAG Fixture 必須為有效整像素平移。");
                checkBoundary();
                if (native.Overlay is not null && !(tool.Kind == ToolKind.GoldenDifference &&
                    tool.Alignment == AlignmentMode.Translation))
                    display = NativePixelAccess.Retain(stage ?? source);
                var result = new NodeOutput
                {
                    Result = new ToolResult(tool.Id, tool.Name, native.Passed ? InspectionStatus.OK : InspectionStatus.NG,
                        watch.Elapsed.TotalMilliseconds, native.Note, native.Findings)
                    {
                        Measurements = native.Measurements, Codes = native.Codes, AiObjects = native.AiObjects,
                        Barcodes = native.Barcodes, Ocr = native.Ocr, ToolVersion = ToolExecutor.Version(tool)
                    },
                    Stage = stage, Reference = stageReference, Fixture = native.FixtureOffset,
                    Overlay = native.Overlay, Display = display, Processed = processed
                };
                stage = stageReference = display = null;
                native = native with { Overlay = null };
                return result;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (error is OperationCanceledException)
                {
                    try { checkBoundary(); }
                    catch (Exception boundary) when (boundary is TimeoutException or OperationCanceledException) { error = boundary; }
                }
                return new NodeOutput
                {
                    Result = new(tool.Id, tool.Name, error is TimeoutException ? InspectionStatus.TIMEOUT :
                        error is OperationCanceledException ? InspectionStatus.NOT_INSPECTED : InspectionStatus.ERROR,
                        watch.Elapsed.TotalMilliseconds, error.Message, []),
                    Failure = error
                };
            }
            finally
            {
                native?.Overlay?.Dispose();
                display?.Dispose();
                stageReference?.Dispose();
                stage?.Dispose();
            }
        }
    }

    private static NodeOutput Skip(InspectionTool tool, string reason) =>
        new() { Result = new(tool.Id, tool.Name, InspectionStatus.NOT_INSPECTED, 0, reason, []) };
}
