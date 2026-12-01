using System.Globalization;

namespace VisionPro
{
    internal sealed record HistoryReviewPage(IReadOnlyList<InspectionRecord> Records, int Offset, int Limit, bool HasMore);

    /// <summary>Caller-owned review data; the service independently reloads the committed record for replay.</summary>
    internal sealed record HistoryReviewDetails(InspectionRecord Record, PublishedRecipe Recipe, byte[]? SourceBytes, byte[]? OverlayBytes, string? ReplayBlockedReason)
    {
        internal byte[]? GoldenBytes { get => Recipe.GoldenSample is { } bytes ? (byte[])bytes.Clone() : null; }
        internal bool    CanReplay   { get => ReplayBlockedReason is null; }
    }

    /// <summary>
    ///     Explicitly non-production output. The caller owns and must dispose Output.
    ///     攜帶唯讀歷史重檢結果及逐工具比對文字，由呼叫端釋放影像。
    /// </summary>
    internal sealed record HistoryReplayResult(Guid OriginalRequestId, InspectionOutput Output) : IDisposable
    {
        /// <summary>由服務重新載入原始紀錄後產生的工具與量測差異。</summary>
        internal string Comparison   { get; init; } = "";
        internal bool   IsProduction { get => false; }
        internal string Notice       { get => "歷史離線重檢；未保存為量產紀錄、不計入品質統計、不發送 MES。"; }
        public   void   Dispose()    => Output.Dispose();
    }

    /// <summary>
    ///     Bounded, cancellable background history reads. Reinspection uses the existing runtime admission
    ///     gate and never commits a result. Published recipe identity includes its exact historical hash.
    /// </summary>
    internal sealed class HistoryReviewService
    {
        private const    int              MaximumPageSize = 1000;
        private readonly RecipeRepository _recipes;
        private readonly ResultRepository _results;
        private readonly Runtime          _runtime;

        internal HistoryReviewService(ResultRepository results, RecipeRepository recipes, Runtime runtime)
        {
            _results = results ?? throw new ArgumentNullException(nameof(results));
            _recipes = recipes ?? throw new ArgumentNullException(nameof(recipes));
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        }

        internal Task<HistoryReviewPage> QueryAsync(ResultRepository.Filter filter, int limit = 200, int offset = 0, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(filter);

            if(limit is < 1 or > MaximumPageSize)
            {
                throw new ArgumentOutOfRangeException(nameof(limit));
            }

            if(offset < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            return Task.Run(() =>
            {
                IReadOnlyList<InspectionRecord> records = _results.Query(filter, limit + 1, offset, token);
                token.ThrowIfCancellationRequested();

                // Do not count the entire repository for every page. HasMore is a hint for
                // this query; subsequent pages may change if production is appending records.
                return new HistoryReviewPage(Array.AsReadOnly(records.Take(limit).ToArray()), offset, limit, records.Count > limit);
            }, token);
        }

        internal Task<ResultRepository.Aggregate> CountAsync(ResultRepository.Filter filter, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(filter);

            return Task.Run(() =>
            {
                ResultRepository.Aggregate result = _results.Count(filter, token);
                token.ThrowIfCancellationRequested();
                return result;
            }, token);
        }

        internal Task<HistoryReviewDetails> LoadAsync(Guid requestId, CancellationToken token = default(CancellationToken)) => Task.Run(() => Load(requestId, includeOverlay: true, token), token);

        private HistoryReviewDetails Load(Guid requestId, bool includeOverlay, CancellationToken token)
        {
            if(requestId == Guid.Empty)
            {
                throw new ArgumentException("Request ID 不可為空。", nameof(requestId));
            }
            token.ThrowIfCancellationRequested();
            IReadOnlyList<InspectionRecord> records = _results.Query(new ResultRepository.Filter(RequestId: requestId), limit: 1, token: token);

            if(records.Count != 1 || records[0].RequestId != requestId)
            {
                throw new FileNotFoundException("找不到已提交的歷史檢測紀錄：" + requestId.ToString("D"));
            }
            InspectionRecord record = records[0];
            PublishedRecipe  recipe = _recipes.LoadPublishedForArchive(record.RecipeId, record.RecipeVersion);
            RecipeRepository.VerifySnapshot(recipe, true);

            if(recipe.Recipe.Id != record.RecipeId || recipe.Recipe.Version != record.RecipeVersion || !string.Equals(recipe.Hash, record.RecipeHash, StringComparison.Ordinal))
            {
                throw new InvalidDataException("已發布配方版本的 SHA-256 與原始檢測紀錄不符，禁止替換或重檢。");
            }
            token.ThrowIfCancellationRequested();
            byte[]? source = _results.ReadSource(requestId);
            bool    pruned = source is null && _results.GetArtifactRetentionStates(requestId)?.Source == RetainedArtifact.State.Pruned;

            if(source is null)
            {
                if(!string.IsNullOrEmpty(record.SourceHash) && !pruned)
                {
                    throw new InvalidDataException("歷史原圖遺失或已無法讀取。");
                }
            }
            else if(source.Length is <= 0 or > RecipeRepository.MaxEncodedBytes || !string.Equals(ResultFileCodec.Hash(source), record.SourceHash, StringComparison.Ordinal))
            {
                throw new InvalidDataException("歷史原圖大小或 SHA-256 與原始紀錄不符。");
            }
            token.ThrowIfCancellationRequested();
            byte[]? overlay = includeOverlay ? _results.ReadOverlay(requestId) : null;
            token.ThrowIfCancellationRequested();

            // A retention operation may remove a record between individual repository reads.
            // Recheck presence before returning; this is not a global storage snapshot lock.
            if(_results.Query(new ResultRepository.Filter(RequestId: requestId), limit: 1, token: token).Count != 1)
            {
                throw new FileNotFoundException("歷史紀錄於讀取期間已不存在，請重新查詢。");
            }
            string? blocked = pruned ? "歷史原圖曾被清除，沒有可驗證的原始位元組，禁止重檢。" : source is null ? "原始檢測沒有保存影像，無法離線重檢。" : AcquisitionRules.HistoryBlockReason(recipe.Recipe.Acquisition, record.CameraId, record.Frame) ?? CalibrationBlockReason(recipe, DateTimeOffset.UtcNow);
            return new HistoryReviewDetails(record, recipe, source, overlay, blocked);
        }

        /// <summary>以歷史配方及驗證原圖進行唯讀重檢，並按 Tool ID 產生逐工具比較。</summary>
        internal async Task<HistoryReplayResult> ReplayAsync(Guid originalRequestId, TimeSpan timeout, CancellationToken token = default(CancellationToken), bool render = true, string? actor = null)
        {
            if(timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1L)
            {
                throw new ArgumentOutOfRangeException(nameof(timeout));
            }
            HistoryReviewDetails details = await Task.Run(() => Load(originalRequestId, includeOverlay: false, token), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string? blocked = details.ReplayBlockedReason ?? CalibrationBlockReason(details.Recipe, DateTimeOffset.UtcNow);

            if(blocked is not null)
            {
                throw new InvalidOperationException(blocked);
            }
            InspectionRecord         original  = details.Record;
            HistoryReplayImageSource source    = new(original, details.SourceBytes!);
            Guid                     requestId = Guid.NewGuid(), triggerId = Guid.NewGuid();
            token.ThrowIfCancellationRequested();

            // Do not create a second Runtime; its existing single-workpiece gate prevents
            // concurrent production/replay. persist:false bypasses storage and MES.
            InspectionOutput output = await _runtime.InspectAsync(details.Recipe, source, source.Source, original.Serial, original.Lot, timeout, token, persist: false, render: render, actor: actor, requestId: requestId, triggerId: triggerId).ConfigureAwait(false);

            try
            {
                if(output.Record.RequestId != requestId || output.Record.TriggerId != triggerId || output.Record.RecipeId != original.RecipeId || output.Record.RecipeVersion != original.RecipeVersion || output.Record.RecipeHash != original.RecipeHash || (output.Record.Status is InspectionStatus.OK or InspectionStatus.NG && output.Record.SourceHash != original.SourceHash))
                {
                    throw new InvalidDataException("歷史重檢回傳的工件或配方識別不符。");
                }
                return new HistoryReplayResult(originalRequestId, output) { Comparison = Compare(original, output.Record) };
            }
            catch
            {
                output.Dispose();
                throw;
            }
        }

        /// <summary>按不可變 Tool ID、量測名稱及單位配對，重複識別只顯示歧義並保留原值。</summary>
        internal static string Compare(InspectionRecord original, InspectionRecord replay)
        {
            List<string> lines = new() { $"工件判定　原始 {original.Status} → 重檢 {replay.Status}" };

            foreach(Guid id in original.Tools.Concat(replay.Tools).Select(tool => tool.ToolId).Distinct())
            {
                ToolResult[] before = original.Tools.Where(tool => tool.ToolId == id).ToArray();
                ToolResult[] after  = replay.Tools.Where(tool => tool.ToolId   == id).ToArray();
                string       name   = before.FirstOrDefault()?.Name ?? after[0].Name;
                lines.Add($"工具 {name} [{id:N}]");

                if(before.Length != 1 || after.Length != 1)
                {
                    lines.Add($"  Tool ID 無法唯一配對　原始 {before.Length} 筆／重檢 {after.Length} 筆");
                    continue;
                }
                lines.Add($"  判定　{before[0].Status} → {after[0].Status}　區域數　{before[0].Findings.Length} → {after[0].Findings.Length}");
                ImageMeasurement[] oldMeasurements = before[0].Measurements ?? [];
                ImageMeasurement[] newMeasurements = after[0].Measurements  ?? [];

                foreach((string Name, string Unit) key in oldMeasurements.Concat(newMeasurements).Select(value => (value.Name, value.Unit)).Distinct())
                {
                    ImageMeasurement[] oldValues = oldMeasurements.Where(value => value.Name == key.Name && value.Unit == key.Unit).ToArray();
                    ImageMeasurement[] newValues = newMeasurements.Where(value => value.Name == key.Name && value.Unit == key.Unit).ToArray();
                    string             status    = oldValues.Length == 1 && newValues.Length == 1 ? oldValues[0] == newValues[0] ? "一致" : "有異動" : "缺少或重複，無法唯一配對";
                    lines.Add($"  {key.Name} ({key.Unit})　{status}");
                    lines.Add("    原始　" + DescribeMeasurements(oldValues));
                    lines.Add("    重檢　" + DescribeMeasurements(newValues));
                }
            }
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>完整列出量測值、判定及當時保存的名目值與允收上下限。</summary>
        private static string DescribeMeasurements(ImageMeasurement[] values) => values.Length == 0 ? "無紀錄" : string.Join(" ／ ", values.Select(value => $"值 {Number(value.Value)}　判定 {value.Result?.ToString() ?? "未記錄"}" + $"　名目 {Number(value.Nominal)}　下限 {Number(value.LowerLimit)}　上限 {Number(value.UpperLimit)}"));

        /// <summary>以可往返的數值格式保留微小差異，未保存的規格顯示缺值。</summary>
        private static string Number(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? "未記錄";

        // Current-time validation matches Runtime's unchanged semantics. Viewing the original
        // record and its historical settings remains possible after calibration expiry.
        internal static string? CalibrationBlockReason(PublishedRecipe snapshot, DateTimeOffset now)
        {
            Recipe recipe = snapshot.Recipe;

            if(recipe.CalibrationReference is not null && snapshot.Calibration is null)
            {
                return "原始配方綁定校正尚未解析，禁止重檢。";
            }

            if((snapshot.Calibration ?? recipe.Calibration) is { } intrinsics && (now < intrinsics.CreatedUtc || now >= intrinsics.ExpiresUtc))
            {
                return "原始配方內參校正目前未生效或已過期；可回顧原紀錄，但禁止使用此校正重檢。";
            }

            if(recipe.PlanarCalibration is { } planar && (now < planar.CreatedUtc || now >= planar.ExpiresUtc))
            {
                return "原始配方平面校正目前未生效或已過期；可回顧原紀錄，但禁止使用此校正重檢。";
            }
            return null;
        }
    }
}
