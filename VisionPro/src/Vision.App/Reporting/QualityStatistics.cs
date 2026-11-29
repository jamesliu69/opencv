using System.Globalization;

namespace VisionPro;

/// <summary>指定由工程師選定的子組對應方式。</summary>
internal enum SubgroupMode { None, ByLot, ByTimeWindow }

/// <summary>由完整且已篩選的正式檢測紀錄重算品質統計，不使用任何資料庫或摘要快取。</summary>
internal static partial class QualityStatistics
{
    internal const int MinimumCapabilitySamples = 100;
    internal const int MinimumSubgroups = 25;

    internal sealed record RecipeKey(Guid RecipeId, int RecipeVersion, string RecipeHash);
    internal sealed record ToolKey(RecipeKey Recipe, Guid ToolId, string ToolName);
    internal sealed record MeasurementKey(ToolKey Tool, string Measurement, string Unit);
    internal sealed record Counts(long OK, long NG, long Error, long Timeout, long NotInspected)
    {
        internal long Total => OK + NG + Error + Timeout + NotInspected;
        internal double? Yield => OK + NG == 0 ? null : (double)OK / (OK + NG);
    }
    internal sealed record Distribution(long Count, double? Mean, double? Minimum, double? Maximum,
        double? SampleStandardDeviation);
    internal sealed record Daily(DateOnly Date, Counts Counts, Distribution CycleTimeMs);
    internal sealed record ParetoItem(ToolKey Tool, long NgCount, long DefectCount,
        double Fraction, double CumulativeFraction);
    internal sealed record MeasurementSummary(MeasurementKey Key, Distribution Values,
        long ExpectedParts, long InvalidParts, long MissingParts);

    // 子組由工程師依實際生產條件指定；不能把日期、序號或排序位置當作合理子組。
    /// <summary>保存一項量測的規格、確認狀態及工程師指定的子組方式。</summary>
    internal sealed record CapabilitySpecification(MeasurementKey Key, double? LowerLimit, double? UpperLimit,
        string MeasurementConditions, bool ConditionsConfirmed, bool ProcessStable, bool DistributionSuitable,
        IReadOnlyDictionary<Guid, string>? Subgroups, SubgroupMode SubgroupMode = SubgroupMode.None,
        int? SubgroupWindowMinutes = null, DateTimeOffset? SubgroupAnchorUtc = null);
    internal sealed record SubgroupPoint(string Id, DateTimeOffset Start, DateTimeOffset End,
        int Count, double Mean, double Range);
    internal sealed record ControlChart(double XBarCenter, double XBarLower, double XBarUpper,
        double RangeCenter, double RangeLower, double RangeUpper, IReadOnlyList<SubgroupPoint> Points);
    /// <summary>回傳能力指標、限制原因、子組統計及未能對應子組的樣本數。</summary>
    internal sealed record Capability(MeasurementKey Key, double? LowerLimit, double? UpperLimit,
        string MeasurementConditions, int SampleCount, int SubgroupCount, int UnassignedSubgroupCount, int? SubgroupSize,
        double? WithinSigma, double? OverallSigma, double? Cp, double? Cpk, double? Pp, double? Ppk,
        string? UnavailableReason, ControlChart? Chart);
    internal sealed record Report(string TimeZoneId, Counts Totals, Distribution CycleTimeMs,
        long UnclassifiedNgParts, long UnidentifiedMeasurements, IReadOnlyList<Daily> DailyYield,
        IReadOnlyList<ParetoItem> NgPareto, IReadOnlyList<MeasurementSummary> Measurements,
        IReadOnlyList<Capability> Capabilities);

    /// <summary>保留每筆量測的請求識別、時間、Lot 與數值以建立明確子組。</summary>
    private sealed record Observation(Guid RequestId, DateTimeOffset Timestamp, string Lot, double Value);
    private sealed class Series
    {
        internal readonly List<Observation> Observations = [];
        internal long InvalidParts;
    }

    private sealed class Moments
    {
        private long _count;
        private double _mean, _m2, _min = double.PositiveInfinity, _max = double.NegativeInfinity;

        internal void Add(double value)
        {
            _count++;
            _min = Math.Min(_min, value);
            _max = Math.Max(_max, value);
            double delta = value - _mean;
            _mean += delta / _count;
            _m2 += delta * (value - _mean);
        }

        internal Distribution Result() => new(_count,
            _count == 0 ? null : Finite(_mean), _count == 0 ? null : _min, _count == 0 ? null : _max,
            _count < 2 || _m2 < 0 ? null : Finite(Math.Sqrt(_m2 / (_count - 1))));
    }

    private sealed class DailyAccumulator
    {
        internal readonly long[] Status = new long[Enum.GetValues<InspectionStatus>().Length];
        internal readonly Moments Cycle = new();
    }

    /// <summary>依篩選後的紀錄及指定規格重算報表，不推測未指定的子組。</summary>
    internal static Report Analyze(IEnumerable<InspectionRecord> filteredRecords, TimeZoneInfo timeZone,
        IEnumerable<CapabilitySpecification>? specifications = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(filteredRecords);
        ArgumentNullException.ThrowIfNull(timeZone);
        var specs = (specifications ?? []).ToDictionary(s => s.Key);
        var ids = new HashSet<Guid>();
        var totals = new long[Enum.GetValues<InspectionStatus>().Length];
        var cycle = new Moments();
        var daily = new SortedDictionary<DateOnly, DailyAccumulator>();
        var pareto = new Dictionary<ToolKey, (long Ng, long Defects)>();
        var recipeCounts = new Dictionary<RecipeKey, long>();
        var series = new Dictionary<MeasurementKey, Series>();
        long unclassified = 0, unidentified = 0;

        foreach (var record in filteredRecords)
        {
            token.ThrowIfCancellationRequested();
            if (record.RequestId == Guid.Empty || !ids.Add(record.RequestId))
                throw new InvalidDataException("檢測資料包含空白或重複 RequestId，無法正確統計。");
            if (!Enum.IsDefined(record.Status))
                throw new InvalidDataException("檢測資料包含無效狀態。");
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(record.Timestamp, timeZone).DateTime);
            if (!daily.TryGetValue(date, out var day)) daily.Add(date, day = new());
            totals[(int)record.Status]++;
            day.Status[(int)record.Status]++;
            if (record.Status is not (InspectionStatus.OK or InspectionStatus.NG)) continue;
            if (double.IsFinite(record.ElapsedMs) && record.ElapsedMs >= 0)
            {
                cycle.Add(record.ElapsedMs);
                day.Cycle.Add(record.ElapsedMs);
            }

            var recipe = new RecipeKey(record.RecipeId, record.RecipeVersion, record.RecipeHash);
            recipeCounts[recipe] = recipeCounts.GetValueOrDefault(recipe) + 1;
            var measured = new Dictionary<MeasurementKey, List<double>>();
            var toolIds = new HashSet<Guid>();
            bool hasNg = false;
            foreach (var tool in record.Tools)
            {
                if (!Enum.IsDefined(tool.Status))
                    throw new InvalidDataException("工具資料包含無效狀態。");
                if (!toolIds.Add(tool.ToolId))
                    throw new InvalidDataException("單一工件包含重複工具 ID，無法正確統計。");
                var key = new ToolKey(recipe, tool.ToolId, tool.Name);
                if (record.Status == InspectionStatus.NG && tool.Status == InspectionStatus.NG)
                {
                    hasNg = true;
                    var counts = pareto.GetValueOrDefault(key);
                    pareto[key] = (counts.Ng + 1, counts.Defects + tool.Findings.LongLength);
                }
                if (tool.Status is not (InspectionStatus.OK or InspectionStatus.NG)) continue;
                foreach (var measurement in tool.Measurements ?? [])
                {
                    if (string.IsNullOrWhiteSpace(measurement.Name) || string.IsNullOrWhiteSpace(measurement.Unit))
                    {
                        unidentified++;
                        continue;
                    }
                    var metric = new MeasurementKey(key, measurement.Name, measurement.Unit);
                    if (!measured.TryGetValue(metric, out var values)) measured.Add(metric, values = []);
                    values.Add(measurement.Value);
                }
            }
            if (record.Status == InspectionStatus.NG && !hasNg) unclassified++;
            foreach (var (key, values) in measured)
            {
                if (!series.TryGetValue(key, out var data)) series.Add(key, data = new());
                // 每個工件只可有一個相同量測特徵值，不能把重複讀值當獨立樣本。
                if (values.Count != 1 || !double.IsFinite(values[0])) data.InvalidParts++;
                else data.Observations.Add(new(record.RequestId, record.Timestamp, record.Lot, values[0]));
            }
        }

        // 連未出現的指定特徵也回傳明確的不可計算原因。
        foreach (var key in specs.Keys)
            if (!series.ContainsKey(key)) series.Add(key, new());

        long totalNg = pareto.Values.Sum(x => x.Ng), cumulative = 0;
        var paretoRows = pareto.OrderByDescending(x => x.Value.Ng).ThenBy(x => x.Key.Recipe.RecipeId)
            .ThenBy(x => x.Key.Recipe.RecipeVersion).ThenBy(x => x.Key.Recipe.RecipeHash, StringComparer.Ordinal)
            .ThenBy(x => x.Key.ToolId).ThenBy(x => x.Key.ToolName, StringComparer.Ordinal)
            .Select(x => new ParetoItem(x.Key, x.Value.Ng, x.Value.Defects, (double)x.Value.Ng / totalNg,
                (double)(cumulative += x.Value.Ng) / totalNg)).ToArray();
        var measurements = new List<MeasurementSummary>();
        var capabilities = new List<Capability>();
        foreach (var (key, data) in series.OrderBy(x => x.Key.Tool.Recipe.RecipeId)
            .ThenBy(x => x.Key.Tool.Recipe.RecipeVersion).ThenBy(x => x.Key.Tool.Recipe.RecipeHash, StringComparer.Ordinal)
            .ThenBy(x => x.Key.Tool.ToolId).ThenBy(x => x.Key.Tool.ToolName, StringComparer.Ordinal)
            .ThenBy(x => x.Key.Measurement, StringComparer.Ordinal).ThenBy(x => x.Key.Unit, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var moments = new Moments();
            foreach (var item in data.Observations) moments.Add(item.Value);
            var values = moments.Result();
            long expected = recipeCounts.GetValueOrDefault(key.Tool.Recipe);
            var summary = new MeasurementSummary(key, values, expected, data.InvalidParts,
                expected - values.Count - data.InvalidParts);
            measurements.Add(summary);
            var specification = specs.GetValueOrDefault(key);
            if (specification is not null)
                specification = specification with { Subgroups = MapSubgroups(specification, data.Observations) };
            capabilities.Add(CalculateCapability(summary, data.Observations, specification));
        }
        return new(timeZone.Id, ToCounts(totals), cycle.Result(), unclassified, unidentified,
            daily.Select(x => new Daily(x.Key, ToCounts(x.Value.Status), x.Value.Cycle.Result())).ToArray(),
            paretoRows, measurements.AsReadOnly(), capabilities.AsReadOnly());
    }

    private static Counts ToCounts(long[] counts) => new(counts[(int)InspectionStatus.OK], counts[(int)InspectionStatus.NG],
        counts[(int)InspectionStatus.ERROR], counts[(int)InspectionStatus.TIMEOUT], counts[(int)InspectionStatus.NOT_INSPECTED]);

    private static double? Finite(double value) => double.IsFinite(value) ? value : null;

    // 標準 X-bar/R 常數，依等大小合理子組 n = 2..10；within sigma = R-bar / d2。
    private static readonly (double D2, double A2, double D3, double D4)[] Constants =
    [
        (1.128, 1.880, 0, 3.267), (1.693, 1.023, 0, 2.574), (2.059, 0.729, 0, 2.282),
        (2.326, 0.577, 0, 2.114), (2.534, 0.483, 0, 2.004), (2.704, 0.419, 0.076, 1.924),
        (2.847, 0.373, 0.136, 1.864), (2.970, 0.337, 0.184, 1.816), (3.078, 0.308, 0.223, 1.777)
    ];

    /// <summary>僅依規格明確指定的 Lot 或 UTC 時間窗建立 RequestId 子組對照。</summary>
    private static IReadOnlyDictionary<Guid, string>? MapSubgroups(CapabilitySpecification specification,
        IReadOnlyList<Observation> observations)
    {
        switch (specification.SubgroupMode)
        {
            case SubgroupMode.None:
                return null;
            case SubgroupMode.ByLot:
                return observations.Where(x => !string.IsNullOrWhiteSpace(x.Lot))
                    .ToDictionary(x => x.RequestId, x => x.Lot);
            case SubgroupMode.ByTimeWindow:
                if (specification.SubgroupWindowMinutes is not > 0 ||
                    specification.SubgroupAnchorUtc is not DateTimeOffset anchor || anchor.Offset != TimeSpan.Zero)
                    return null;
                long windowTicks = checked((long)specification.SubgroupWindowMinutes.Value * TimeSpan.TicksPerMinute);
                var groups = new Dictionary<Guid, string>();
                foreach (var observation in observations)
                {
                    long delta = observation.Timestamp.UtcDateTime.Ticks - anchor.UtcDateTime.Ticks;
                    long bucket = Math.DivRem(delta, windowTicks, out long remainder);
                    if (remainder < 0) bucket--;
                    groups.Add(observation.RequestId, "UTC:" + bucket.ToString(CultureInfo.InvariantCulture));
                }
                return groups;
            default:
                return null;
        }
    }

    /// <summary>依規格前提計算 Cp、Cpk、Pp、Ppk，並保留未對應子組的數量。</summary>
    private static Capability CalculateCapability(MeasurementSummary summary, List<Observation> observations,
        CapabilitySpecification? spec)
    {
        var result = new Capability(summary.Key, spec?.LowerLimit, spec?.UpperLimit,
            spec?.MeasurementConditions ?? "", observations.Count, 0, observations.Count, null, null,
            summary.Values.SampleStandardDeviation,
            null, null, null, null, null, null);
        Capability Reject(string reason) => result with { UnavailableReason = reason };
        var subgroupMap = spec?.Subgroups;
        Observation[] assigned = subgroupMap is null
            ? Array.Empty<Observation>()
            : observations.Where(o => subgroupMap.TryGetValue(o.RequestId, out string? id) &&
                !string.IsNullOrWhiteSpace(id)).ToArray();
        IGrouping<string, Observation>[] groups = subgroupMap is null
            ? Array.Empty<IGrouping<string, Observation>>()
            : assigned.GroupBy(o => subgroupMap[o.RequestId]).ToArray();
        int unassigned = observations.Count - assigned.Length;
        result = result with { SubgroupCount = groups.Length, UnassignedSubgroupCount = unassigned };
        if (spec is null || spec.LowerLimit is not double lower || spec.UpperLimit is not double upper ||
            !double.IsFinite(lower) || !double.IsFinite(upper) || lower >= upper || !double.IsFinite(upper - lower))
            return Reject("未提供合法、明確的雙側規格上下限。");
        if (summary.Key.Tool.Recipe.RecipeId == Guid.Empty || summary.Key.Tool.Recipe.RecipeVersion < 1 ||
            string.IsNullOrWhiteSpace(summary.Key.Tool.Recipe.RecipeHash) || summary.Key.Tool.ToolId == Guid.Empty ||
            string.IsNullOrWhiteSpace(summary.Key.Measurement) || string.IsNullOrWhiteSpace(summary.Key.Unit))
            return Reject("Recipe、工具、量測特徵或單位識別不完整。");
        if (!spec.ConditionsConfirmed || string.IsNullOrWhiteSpace(spec.MeasurementConditions))
            return Reject("量測條件、校正及樣本一致性尚未確認。");
        if (summary.InvalidParts != 0 || summary.MissingParts != 0)
            return Reject("篩選範圍包含缺失、重複或無效的量測值，不能忽略後計算製程能力。");
        if (observations.Count < MinimumCapabilitySamples)
            return Reject($"有效樣本不足，至少需 {MinimumCapabilitySamples} 筆。");
        if (subgroupMap is null)
            return Reject("未指定合理子組方式，不能從時間或序號推測。");
        if (unassigned != 0)
            return Reject($"有 {unassigned} 筆量測無法對應子組，不能忽略後計算製程能力。");
        if (groups.Length < MinimumSubgroups)
            return Reject($"合理子組不足，至少需 {MinimumSubgroups} 組。");
        int size = groups[0].Count();
        if (size is < 2 or > 10 || groups.Any(g => g.Count() != size))
            return Reject("X-bar/R 需要每組等大小且每組 2 至 10 個獨立工件。");
        result = result with { SubgroupSize = size };
        var points = new List<SubgroupPoint>();
        foreach (var group in groups)
        {
            var moments = new Moments();
            foreach (var o in group) moments.Add(o.Value);
            var stats = moments.Result();
            double range = stats.Maximum!.Value - stats.Minimum!.Value;
            if (stats.Mean is not double mean || !double.IsFinite(range))
                return Reject("子組統計超出有效數值範圍。");
            points.Add(new(group.Key, group.Min(o => o.Timestamp), group.Max(o => o.Timestamp), size, mean, range));
        }
        points = points.OrderBy(x => x.Start).ThenBy(x => x.End).ThenBy(x => x.Id, StringComparer.Ordinal).ToList();
        for (int i = 1; i < points.Count; i++)
            if (points[i].Start < points[i - 1].End)
                return Reject("合理子組在時間上交錯，無法建立有效的時間順序。");
        var (d2, a2, d3, d4) = Constants[size - 2];
        double center = points.Average(x => x.Mean), rBar = points.Average(x => x.Range);
        double xLower = center - a2 * rBar, xUpper = center + a2 * rBar;
        double rLower = d3 * rBar, rUpper = d4 * rBar;
        if (new[] { center, rBar, xLower, xUpper, rLower, rUpper }.Any(x => !double.IsFinite(x)))
            return Reject("管制界限超出有效數值範圍。");
        double within = rBar / d2;
        result = result with { WithinSigma = within,
            Chart = new(center, xLower, xUpper, rBar, rLower, rUpper, points.AsReadOnly()) };
        if (!spec.ProcessStable || points.Any(p => p.Mean < xLower || p.Mean > xUpper || p.Range < rLower || p.Range > rUpper))
            return Reject("製程穩定性尚未確認，或 X-bar/R 點超出管制界限。");
        if (!spec.DistributionSuitable)
            return Reject("尚未確認連續量測資料適用常態製程能力方法。");
        if (within <= 0 || !double.IsFinite(within) ||
            result.OverallSigma is not double overall || overall <= 0 || summary.Values.Mean is not double average)
            return Reject("組內或整體標準差為零或無效，不能產生無限大或誤導性能力指標。");
        double cp = ((upper - lower) / within) / 6;
        double cpk = Math.Min((upper - average) / within, (average - lower) / within) / 3;
        double pp = ((upper - lower) / overall) / 6;
        double ppk = Math.Min((upper - average) / overall, (average - lower) / overall) / 3;
        if (new[] { cp, cpk, pp, ppk }.Any(x => !double.IsFinite(x)))
            return Reject("製程能力指標超出有效數值範圍。");
        return result with { Cp = cp, Cpk = cpk, Pp = pp, Ppk = ppk };
    }
}
