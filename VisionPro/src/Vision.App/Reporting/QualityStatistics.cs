using System.Collections.ObjectModel;
using System.Globalization;

namespace VisionPro
{
    /// <summary>指定由工程師選定的子組對應方式。</summary>
    internal enum SubgroupMode
    {
        None,
        ByLot,
        ByTimeWindow,
        Explicit,
    }

    /// <summary>由完整且已篩選的正式檢測紀錄重算品質統計，不使用任何資料庫或摘要快取。</summary>
    internal static partial class QualityStatistics
    {
        internal const int MinimumCapabilitySamples = 100;
        internal const int MinimumSubgroups         = 25;

        // 標準 X-bar/R 常數，依等大小合理子組 n = 2..10；within sigma = R-bar / d2。
        private static readonly (double D2, double A2, double D3, double D4)[] Constants =
        [
            (1.128, 1.880, 0, 3.267), (1.693, 1.023, 0, 2.574), (2.059, 0.729, 0, 2.282),
            (2.326, 0.577, 0, 2.114), (2.534, 0.483, 0, 2.004), (2.704, 0.419, 0.076, 1.924),
            (2.847, 0.373, 0.136, 1.864), (2.970, 0.337, 0.184, 1.816), (3.078, 0.308, 0.223, 1.777),
        ];

        /// <summary>依篩選後的紀錄及指定規格重算報表，不推測未指定的子組。</summary>
        internal static Report Analyze(IEnumerable<InspectionRecord> filteredRecords, TimeZoneInfo timeZone, IEnumerable<CapabilitySpecification>? specifications = null, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(filteredRecords);
            ArgumentNullException.ThrowIfNull(timeZone);
            Dictionary<MeasurementKey, CapabilitySpecification> specs        = (specifications ?? []).ToDictionary(s => s.Key);
            HashSet<Guid>                                       ids          = new();
            long[]                                              totals       = new long[Enum.GetValues<InspectionStatus>().Length];
            Moments                                             cycle        = new();
            SortedDictionary<DateOnly, DailyAccumulator>        daily        = new();
            Dictionary<ToolKey, (long Ng, long Defects)>        pareto       = new();
            Dictionary<RecipeKey, long>                         recipeCounts = new();
            Dictionary<MeasurementKey, Series>                  series       = new();
            ProductionAccumulator                               trends       = new(timeZone);
            HistogramAccumulator                                histograms   = new();
            long                                                unclassified = 0, unidentified = 0;

            foreach(InspectionRecord record in filteredRecords)
            {
                token.ThrowIfCancellationRequested();

                if(record.RequestId == Guid.Empty || !ids.Add(record.RequestId))
                {
                    throw new InvalidDataException("檢測資料包含空白或重複 RequestId，無法正確統計。");
                }

                if(!Enum.IsDefined(record.Status))
                {
                    throw new InvalidDataException("檢測資料包含無效狀態。");
                }
                DateOnly date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(record.Timestamp, timeZone).DateTime);

                if(!daily.TryGetValue(date, out DailyAccumulator? day))
                {
                    daily.Add(date, day = new DailyAccumulator());
                }
                totals[(int)record.Status]++;
                day.Status[(int)record.Status]++;
                RecipeKey recipe = new(record.RecipeId, record.RecipeVersion, record.RecipeHash);
                trends.Add(recipe, record.Timestamp, record.Status);

                if(record.Status is not (InspectionStatus.OK or InspectionStatus.NG))
                {
                    continue;
                }

                if(double.IsFinite(record.ElapsedMs) && record.ElapsedMs >= 0)
                {
                    cycle.Add(record.ElapsedMs);
                    day.Cycle.Add(record.ElapsedMs);
                }
                recipeCounts[recipe] = recipeCounts.GetValueOrDefault(recipe) + 1;
                Dictionary<MeasurementKey, List<(ImageMeasurement Value, string? ToolVersion)>> measured = new();
                HashSet<Guid>                                                                   toolIds  = new();
                bool                                                                            hasNg    = false;

                foreach(ToolResult tool in record.Tools)
                {
                    if(!Enum.IsDefined(tool.Status))
                    {
                        throw new InvalidDataException("工具資料包含無效狀態。");
                    }

                    if(!toolIds.Add(tool.ToolId))
                    {
                        throw new InvalidDataException("單一工件包含重複工具 ID，無法正確統計。");
                    }
                    ToolKey key = new(recipe, tool.ToolId, tool.Name);

                    if(record.Status == InspectionStatus.NG && tool.Status == InspectionStatus.NG)
                    {
                        hasNg = true;
                        (long Ng, long Defects) counts = pareto.GetValueOrDefault(key);
                        pareto[key] = (counts.Ng + 1, counts.Defects + tool.Findings.LongLength);
                    }

                    if(tool.Status is not (InspectionStatus.OK or InspectionStatus.NG))
                    {
                        continue;
                    }

                    foreach(ImageMeasurement measurement in tool.Measurements ?? [])
                    {
                        if(string.IsNullOrWhiteSpace(measurement.Name) || string.IsNullOrWhiteSpace(measurement.Unit))
                        {
                            unidentified++;
                            continue;
                        }
                        MeasurementKey metric = new(key, measurement.Name, measurement.Unit);

                        if(!measured.TryGetValue(metric, out List<(ImageMeasurement Value, string? ToolVersion)>? values))
                        {
                            measured.Add(metric, values = []);
                        }
                        values.Add((measurement, tool.ToolVersion));
                    }
                }

                if(record.Status == InspectionStatus.NG && !hasNg)
                {
                    unclassified++;
                }

                foreach((MeasurementKey key, List<(ImageMeasurement Value, string? ToolVersion)> values) in measured)
                {
                    if(!series.TryGetValue(key, out Series? data))
                    {
                        series.Add(key, data = new Series());
                    }

                    // 每個工件只可有一個相同量測特徵值，不能把重複讀值當獨立樣本。
                    bool       valid  = values.Count == 1 && double.IsFinite(values[0].Value.Value);
                    SpcSample? sample = valid ? new SpcSample(record.RequestId, record.Timestamp, record.Serial, record.Lot, values[0].Value.Value) : null;

                    if(sample is null)
                    {
                        data.InvalidParts++;
                    }
                    else
                    {
                        data.Observations.Add(sample);
                    }
                    histograms.Add(key, record, values, sample);
                }
            }

            // 連未出現的指定特徵也回傳明確的不可計算原因。
            foreach(MeasurementKey key in specs.Keys)
            {
                if(!series.ContainsKey(key))
                {
                    series.Add(key, new Series());
                }
            }
            long                     totalNg      = pareto.Values.Sum(x => x.Ng), cumulative = 0;
            ParetoItem[]             paretoRows   = pareto.OrderByDescending(x => x.Value.Ng).ThenBy(x => x.Key.Recipe.RecipeId).ThenBy(x => x.Key.Recipe.RecipeVersion).ThenBy(x => x.Key.Recipe.RecipeHash, StringComparer.Ordinal).ThenBy(x => x.Key.ToolId).ThenBy(x => x.Key.ToolName, StringComparer.Ordinal).Select(x => new ParetoItem(x.Key, x.Value.Ng, x.Value.Defects, (double)x.Value.Ng / totalNg, (double)(cumulative += x.Value.Ng) / totalNg)).ToArray();
            List<MeasurementSummary> measurements = new();
            List<Capability>         capabilities = new();

            foreach((MeasurementKey key, Series data) in series.OrderBy(x => x.Key.Tool.Recipe.RecipeId).ThenBy(x => x.Key.Tool.Recipe.RecipeVersion).ThenBy(x => x.Key.Tool.Recipe.RecipeHash, StringComparer.Ordinal).ThenBy(x => x.Key.Tool.ToolId).ThenBy(x => x.Key.Tool.ToolName, StringComparer.Ordinal).ThenBy(x => x.Key.Measurement, StringComparer.Ordinal).ThenBy(x => x.Key.Unit, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                Moments moments = new();

                foreach(SpcSample item in data.Observations)
                {
                    moments.Add(item.Value);
                }
                Distribution       values   = moments.Result();
                long               expected = recipeCounts.GetValueOrDefault(key.Tool.Recipe);
                MeasurementSummary summary  = new(key, values, expected, data.InvalidParts, expected - values.Count - data.InvalidParts);
                measurements.Add(summary);
                capabilities.Add(CalculateCapability(summary, data.Observations, specs.GetValueOrDefault(key)));
            }
            return new Report(timeZone.Id, ToCounts(totals), cycle.Result(), unclassified, unidentified, daily.Select(x => new Daily(x.Key, ToCounts(x.Value.Status), x.Value.Cycle.Result())).ToArray(), paretoRows, measurements.AsReadOnly(), capabilities.AsReadOnly()) { SpcSamples = new ReadOnlyDictionary<MeasurementKey, IReadOnlyList<SpcSample>>(series.ToDictionary(x => x.Key, x => (IReadOnlyList<SpcSample>)x.Value.Observations.AsReadOnly())), ProductionTrend = trends.Build(token), Histograms = histograms.Build(token) };
        }

        /// <summary>只套用本次報表的量測特徵，不重新查詢資料、不改變篩選範圍。</summary>
        internal static Report ApplySpecifications(Report report, IEnumerable<CapabilitySpecification> specifications, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(report);
            ArgumentNullException.ThrowIfNull(specifications);
            Dictionary<MeasurementKey, CapabilitySpecification> specs        = specifications.ToDictionary(s => s.Key);
            Dictionary<MeasurementKey, Capability>              previous     = report.Capabilities.ToDictionary(c => c.Key);
            List<Capability>                                    capabilities = new();

            foreach(MeasurementSummary summary in report.Measurements)
            {
                token.ThrowIfCancellationRequested();

                if(!report.SpcSamples.TryGetValue(summary.Key, out IReadOnlyList<SpcSample>? samples) || samples.Count != summary.Values.Count)
                {
                    throw new InvalidDataException("報表缺少原始 SPC 樣本快照，請重新計算品質報表。");
                }

                // Explicit per-feature SPC assignments override only that feature;
                // retain already-calculated Recipe-level specifications for other keys.
                capabilities.Add(specs.TryGetValue(summary.Key, out CapabilitySpecification? specification) ? CalculateCapability(summary, samples, specification) : previous.GetValueOrDefault(summary.Key) ?? CalculateCapability(summary, samples, null));
            }
            return report with { Capabilities = capabilities.AsReadOnly() };
        }

        private static Counts ToCounts(long[] counts) => new(counts[(int)InspectionStatus.OK], counts[(int)InspectionStatus.NG], counts[(int)InspectionStatus.ERROR], counts[(int)InspectionStatus.TIMEOUT], counts[(int)InspectionStatus.NOT_INSPECTED]);

        private static double? Finite(double value) => double.IsFinite(value) ? value : null;

        /// <summary>依規格建立 RequestId 子組對照：Explicit 沿用工程師提供的明確對照，ByLot／ByTimeWindow 依指定條件推導，None 不建立子組。</summary>
        private static IReadOnlyDictionary<Guid, string>? MapSubgroups(CapabilitySpecification specification, IReadOnlyList<SpcSample> observations)
        {
            switch(specification.SubgroupMode)
            {
                case SubgroupMode.None:
                    return null;
                case SubgroupMode.Explicit:
                    return specification.Subgroups;
                case SubgroupMode.ByLot:
                    return observations.Where(x => !string.IsNullOrWhiteSpace(x.Lot)).ToDictionary(x => x.RequestId, x => x.Lot);
                case SubgroupMode.ByTimeWindow:
                    if(specification.SubgroupWindowMinutes is not > 0 || specification.SubgroupAnchorUtc is not DateTimeOffset anchor || anchor.Offset != TimeSpan.Zero)
                    {
                        return null;
                    }
                    long                     windowTicks = checked(specification.SubgroupWindowMinutes.Value * TimeSpan.TicksPerMinute);
                    Dictionary<Guid, string> groups      = new();

                    foreach(SpcSample observation in observations)
                    {
                        long delta  = observation.Timestamp.UtcDateTime.Ticks - anchor.UtcDateTime.Ticks;
                        long bucket = Math.DivRem(delta, windowTicks, out long remainder);

                        if(remainder < 0)
                        {
                            bucket--;
                        }
                        groups.Add(observation.RequestId, "UTC:" + bucket.ToString(CultureInfo.InvariantCulture));
                    }
                    return groups;
                default:
                    return null;
            }
        }

        /// <summary>依規格前提計算 Cp、Cpk、Pp、Ppk，並保留未對應子組的數量。</summary>
        private static Capability CalculateCapability(MeasurementSummary summary, IReadOnlyList<SpcSample> observations, CapabilitySpecification? spec)
        {
            Capability result = new(summary.Key, spec?.LowerLimit, spec?.UpperLimit, spec?.MeasurementConditions ?? "", observations.Count, 0, observations.Count, null, null, summary.Values.SampleStandardDeviation, null, null, null, null, null, null);
            Capability Reject(string reason) => result with { UnavailableReason = reason };

            // Both Analyze and ApplySpecifications must resolve the selected
            // grouping mode from precisely the same filtered samples.
            IReadOnlyDictionary<Guid, string>? subgroupMap = spec is null ? null : MapSubgroups(spec, observations);
            SpcSample[]                        assigned    = subgroupMap is null ? Array.Empty<SpcSample>() : observations.Where(o => subgroupMap.TryGetValue(o.RequestId, out string? id) && !string.IsNullOrWhiteSpace(id)).ToArray();
            IGrouping<string, SpcSample>[]     groups      = subgroupMap is null ? Array.Empty<IGrouping<string, SpcSample>>() : assigned.GroupBy(o => subgroupMap[o.RequestId]).ToArray();
            int                                unassigned  = observations.Count - assigned.Length;
            result = result with { SubgroupCount = groups.Length, UnassignedSubgroupCount = unassigned };

            if(spec is null || spec.LowerLimit is not double lower || spec.UpperLimit is not double upper || !double.IsFinite(lower) || !double.IsFinite(upper) || lower >= upper || !double.IsFinite(upper - lower))
            {
                return Reject("未提供合法、明確的雙側規格上下限。");
            }

            if(summary.Key.Tool.Recipe.RecipeId == Guid.Empty || summary.Key.Tool.Recipe.RecipeVersion < 1 || string.IsNullOrWhiteSpace(summary.Key.Tool.Recipe.RecipeHash) || summary.Key.Tool.ToolId == Guid.Empty || string.IsNullOrWhiteSpace(summary.Key.Measurement) || string.IsNullOrWhiteSpace(summary.Key.Unit))
            {
                return Reject("Recipe、工具、量測特徵或單位識別不完整。");
            }

            if(!spec.ConditionsConfirmed || string.IsNullOrWhiteSpace(spec.MeasurementConditions))
            {
                return Reject("量測條件、校正及樣本一致性尚未確認。");
            }

            if(summary.InvalidParts != 0 || summary.MissingParts != 0)
            {
                return Reject("篩選範圍包含缺失、重複或無效的量測值，不能忽略後計算製程能力。");
            }

            if(observations.Count < MinimumCapabilitySamples)
            {
                return Reject($"有效樣本不足，至少需 {MinimumCapabilitySamples} 筆。");
            }

            if(subgroupMap is null)
            {
                return Reject("未指定合理子組方式，不能從時間或序號推測。");
            }

            if(unassigned != 0)
            {
                return Reject($"有 {unassigned} 筆量測無法對應子組，不能忽略後計算製程能力。");
            }

            if(groups.Length < MinimumSubgroups)
            {
                return Reject($"合理子組不足，至少需 {MinimumSubgroups} 組。");
            }

            // 篩選若切掉子組的一部分，不能將剩下的工件誤當完整合理子組。
            Dictionary<string, int> assignedCounts = subgroupMap.Values.GroupBy(id => id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

            if(groups.Any(g => assignedCounts[g.Key] != g.Count()))
            {
                return Reject("目前篩選切割了合理子組，請包含所選子組的全部工件。");
            }
            int size = groups[0].Count();

            if(size is < 2 or > 10 || groups.Any(g => g.Count() != size))
            {
                return Reject("X-bar/R 需要每組等大小且每組 2 至 10 個獨立工件。");
            }
            result = result with { SubgroupSize = size };
            List<SubgroupPoint> points = new();

            foreach(IGrouping<string, SpcSample> group in groups)
            {
                Moments moments = new();

                foreach(SpcSample o in group)
                {
                    moments.Add(o.Value);
                }
                Distribution stats = moments.Result();
                double       range = stats.Maximum!.Value - stats.Minimum!.Value;

                if(stats.Mean is not double mean || !double.IsFinite(range))
                {
                    return Reject("子組統計超出有效數值範圍。");
                }
                points.Add(new SubgroupPoint(group.Key, group.Min(o => o.Timestamp), group.Max(o => o.Timestamp), size, mean, range));
            }
            points = points.OrderBy(x => x.Start).ThenBy(x => x.End).ThenBy(x => x.Id, StringComparer.Ordinal).ToList();

            for(int i = 1; i < points.Count; i++)
            {
                if(points[i].Start < points[i - 1].End)
                {
                    return Reject("合理子組在時間上交錯，無法建立有效的時間順序。");
                }
            }
            (double d2, double a2, double d3, double d4) = Constants[size - 2];
            double center = points.Average(x => x.Mean), rBar   = points.Average(x => x.Range);
            double xLower = center - a2 * rBar,          xUpper = center + a2 * rBar;
            double rLower = d3 * rBar,                   rUpper = d4 * rBar;

            if(new[] { center, rBar, xLower, xUpper, rLower, rUpper }.Any(x => !double.IsFinite(x)))
            {
                return Reject("管制界限超出有效數值範圍。");
            }
            double within = rBar / d2;
            result = result with { WithinSigma = within, Chart = new ControlChart(center, xLower, xUpper, rBar, rLower, rUpper, points.AsReadOnly()) };

            if(!spec.ProcessStable || points.Any(p => p.Mean < xLower || p.Mean > xUpper || p.Range < rLower || p.Range > rUpper))
            {
                return Reject("製程穩定性尚未確認，或 X-bar/R 點超出管制界限。");
            }

            if(!spec.DistributionSuitable)
            {
                return Reject("尚未確認連續量測資料適用常態製程能力方法。");
            }

            if(within <= 0 || !double.IsFinite(within) || result.OverallSigma is not double overall || overall <= 0 || summary.Values.Mean is not double average)
            {
                return Reject("組內或整體標準差為零或無效，不能產生無限大或誤導性能力指標。");
            }
            double cp  = (upper - lower)                                                    / within / 6;
            double cpk = Math.Min((upper - average) / within, (average - lower) / within)   / 3;
            double pp  = (upper - lower)                                                    / overall / 6;
            double ppk = Math.Min((upper - average) / overall, (average - lower) / overall) / 3;

            if(new[] { cp, cpk, pp, ppk }.Any(x => !double.IsFinite(x)))
            {
                return Reject("製程能力指標超出有效數值範圍。");
            }
            return result with { Cp = cp, Cpk = cpk, Pp = pp, Ppk = ppk };
        }

        internal sealed record RecipeKey(Guid         RecipeId, int    RecipeVersion, string RecipeHash);
        internal sealed record ToolKey(RecipeKey      Recipe,   Guid   ToolId,        string ToolName);
        internal sealed record MeasurementKey(ToolKey Tool,     string Measurement,   string Unit);

        internal sealed record Counts(long OK, long NG, long Error, long Timeout, long NotInspected)
        {
            internal long    Total { get => OK + NG + Error + Timeout + NotInspected; }
            internal double? Yield { get => OK + NG == 0 ? null : (double)OK / (OK + NG); }
        }

        internal sealed record Distribution(long Count, double? Mean, double? Minimum, double? Maximum, double? SampleStandardDeviation);

        internal sealed record Daily(DateOnly Date, Counts Counts, Distribution CycleTimeMs);

        internal sealed record ParetoItem(ToolKey Tool, long NgCount, long DefectCount, double Fraction, double CumulativeFraction);

        internal sealed record MeasurementSummary(MeasurementKey Key, Distribution Values, long ExpectedParts, long InvalidParts, long MissingParts);

        // 子組由工程師依實際生產條件指定；不能把日期、序號或排序位置當作合理子組。
        /// <summary>保存一項量測的規格、確認狀態及工程師指定的子組方式；Explicit 表示 Subgroups 為工程師明確指派的對照。</summary>
        internal sealed record CapabilitySpecification(MeasurementKey Key, double? LowerLimit, double? UpperLimit, string MeasurementConditions, bool ConditionsConfirmed, bool ProcessStable, bool DistributionSuitable, IReadOnlyDictionary<Guid, string>? Subgroups, SubgroupMode SubgroupMode = SubgroupMode.None, int? SubgroupWindowMinutes = null, DateTimeOffset? SubgroupAnchorUtc = null);

        internal sealed record SubgroupPoint(string Id, DateTimeOffset Start, DateTimeOffset End, int Count, double Mean, double Range);

        internal sealed record ControlChart(double XBarCenter, double XBarLower, double XBarUpper, double RangeCenter, double RangeLower, double RangeUpper, IReadOnlyList<SubgroupPoint> Points);

        /// <summary>回傳能力指標、限制原因、子組統計及未能對應子組的樣本數。</summary>
        internal sealed record Capability(MeasurementKey Key, double? LowerLimit, double? UpperLimit, string MeasurementConditions, int SampleCount, int SubgroupCount, int UnassignedSubgroupCount, int? SubgroupSize, double? WithinSigma, double? OverallSigma, double? Cp, double? Cpk, double? Pp, double? Ppk, string? UnavailableReason, ControlChart? Chart);

        internal sealed record Report(string TimeZoneId, Counts Totals, Distribution CycleTimeMs, long UnclassifiedNgParts, long UnidentifiedMeasurements, IReadOnlyList<Daily> DailyYield, IReadOnlyList<ParetoItem> NgPareto, IReadOnlyList<MeasurementSummary> Measurements, IReadOnlyList<Capability> Capabilities)
        {
            // 保存此次篩選的有效工件，設定視窗與重新計算使用同一快照。
            internal IReadOnlyDictionary<MeasurementKey, IReadOnlyList<SpcSample>> SpcSamples      { get; init; } = new ReadOnlyDictionary<MeasurementKey, IReadOnlyList<SpcSample>>(new Dictionary<MeasurementKey, IReadOnlyList<SpcSample>>());
            internal IReadOnlyList<ProductionPeriod>                               ProductionTrend { get; init; } = [];
            internal IReadOnlyList<Histogram>                                      Histograms      { get; init; } = [];
        }

        /// <summary>保留每筆量測的請求識別、時間、序號、Lot 與數值以建立明確子組。</summary>
        internal sealed record SpcSample(Guid RequestId, DateTimeOffset Timestamp, string Serial, string Lot, double Value);

        private sealed class Series
        {
            internal readonly List<SpcSample> Observations = [];
            internal          long            InvalidParts;
        }

        private sealed class Moments
        {
            private long   _count;
            private double _mean, _m2, _min = double.PositiveInfinity, _max = double.NegativeInfinity;

            internal void Add(double value)
            {
                _count++;
                _min = Math.Min(_min, value);
                _max = Math.Max(_max, value);
                double delta = value - _mean;
                _mean += delta / _count;
                _m2   += delta * (value - _mean);
            }

            internal Distribution Result() => new(_count, _count == 0 ? null : Finite(_mean), _count == 0 ? null : _min, _count == 0 ? null : _max, _count < 2 || _m2 < 0 ? null : Finite(Math.Sqrt(_m2 / (_count - 1))));
        }

        private sealed class DailyAccumulator
        {
            internal readonly Moments Cycle  = new();
            internal readonly long[]  Status = new long[Enum.GetValues<InspectionStatus>().Length];
        }
    }
}
