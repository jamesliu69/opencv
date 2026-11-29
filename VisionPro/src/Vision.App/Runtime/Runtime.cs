using System.Diagnostics;
using System.Drawing.Imaging;
using System.Security.Cryptography;

namespace VisionPro;

/// <summary>單工件執行，原生呼叫返回後才確認停止或逾時；完成紀錄持久化之前不回傳判定。</summary>
internal sealed class Runtime
{
    private readonly ResultRepository _results;
    private int _state = (int)RuntimeState.Ready;
    internal RuntimeState State => (RuntimeState)Volatile.Read(ref _state);
    internal Runtime(ResultRepository results) => _results = results;

    internal Task<InspectionOutput> InspectAsync(PublishedRecipe recipe, string source, string serial, string lot,
        TimeSpan timeout, CancellationToken token, bool persist = true, bool render = true)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentNullException.ThrowIfNull(lot);
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        // 無等待佇列：第二個請求必須由呼叫端重試，不會混用影像或覆寫上一個請求。
        if (Interlocked.CompareExchange(ref _state, (int)RuntimeState.Running,
                (int)RuntimeState.Ready) != (int)RuntimeState.Ready)
            throw new InvalidOperationException($"目前狀態 {State} 不接受新工件。");
        return Task.Run(() => Run(recipe, source, serial, lot, timeout, token, persist, render));
    }

    private InspectionOutput Run(PublishedRecipe snapshot, string source, string serial, string lot,
        TimeSpan timeout, CancellationToken token, bool persist, bool render)
    {
        Guid requestId = Guid.NewGuid();
        DateTimeOffset timestamp = DateTimeOffset.UtcNow;
        var timer = Stopwatch.StartNew();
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
            if (timer.Elapsed >= timeout)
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
                encoded = ReadImageBytes(source);
                sourceHash = Convert.ToHexString(SHA256.HashData(encoded));
                CheckBoundary();
                using var candidate = NativeInspector.Open(encoded);
                using var reference = copy.Recipe.Tools.Any(t => t.Enabled && t.Kind == ToolKind.GoldenDifference)
                    ? NativeInspector.Open(copy.GoldenSample!) : null;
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
                        native = NativeInspector.Inspect(candidate, reference, tool, render);
                        CheckBoundary();
                        var stepStatus = native.Passed ? InspectionStatus.OK : InspectionStatus.NG;
                        tools.Add(new(tool.Id, tool.Name, stepStatus, stepTimer.Elapsed.TotalMilliseconds,
                            native.Note, native.Findings));
                        // 顯示第一個失敗工具；無失敗時顯示最後一個成功工具。
                        if (native.Overlay is not null && (overlay is null || status == InspectionStatus.OK))
                        {
                            overlay?.Dispose();
                            overlay = native.Overlay;
                            overlayName = tool.Name;
                            native = native with { Overlay = null };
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
                status = error is TimeoutException ? InspectionStatus.TIMEOUT
                    : error is OperationCanceledException ? InspectionStatus.NOT_INSPECTED : InspectionStatus.ERROR;
                detail = error.Message;
                overlay?.Dispose();
                overlay = null;
                overlayBytes = null;
            }

            if (executionRecipe is not null)
                foreach (var tool in executionRecipe.Tools.Where(t => tools.All(r => r.ToolId != t.Id)))
                    tools.Add(new(tool.Id, tool.Name, InspectionStatus.NOT_INSPECTED, 0, "未執行。", []));

            var record = new InspectionRecord(requestId, serial, lot, timestamp, snapshot.Recipe.Id, snapshot.Recipe.Version,
                snapshot.Hash, source, sourceHash, status, timer.Elapsed.TotalMilliseconds, detail, tools.ToArray());
            if (persist)
            {
                try { _results.Insert(record, encoded, overlayBytes); }
                catch (Exception error)
                {
                    faulted = true;
                    throw new InvalidOperationException("檢測紀錄保存失敗，已停止接收新工件：" + error.Message, error);
                }
            }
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
