using Microsoft.VisualBasic.FileIO;
using System.Globalization;
using System.Text;
using static VisionPro.QualityStatistics;

namespace VisionPro
{
    /// <summary>驗證品質統計、能力指標限制及 CSV 匯出真值。</summary>
    internal static class QualityStatisticsVerification
    {
        /// <summary>驗證正式紀錄的統計、工程師指定子組及品質報表 CSV。</summary>
        internal static void Run(string root)
        {
            var zone   = TimeZoneInfo.CreateCustomTimeZone("UTC+08:00", TimeSpan.FromHours(8), "UTC+08:00", "UTC+08:00");
            var recipe = new RecipeKey(Guid.NewGuid(), 1, "recipe-hash-v1");
            var tool   = new ToolKey(recipe, Guid.NewGuid(), "=工具, \"中文\"\r\n第二行");
            var other  = new ToolKey(recipe, Guid.NewGuid(), "外觀");
            var key    = new MeasurementKey(tool, "長度, \"A\"", "mm");
            var start  = new DateTimeOffset(2026, 11, 29, 15, 10, 0, TimeSpan.Zero);

            var records = Enumerable.Range(0, 100)
                                    .Select(i =>
                                    {
                                        var        first  = new ToolResult(tool.ToolId, tool.ToolName, i                                                                        % 4 == 0 ? InspectionStatus.NG : InspectionStatus.OK, 0.5, "", []) { Measurements = [new ImageMeasurement(key.Measurement, i % 4 < 2 ? 9 : 11, key.Unit)] };
                                        ToolResult second = new(other.ToolId, other.ToolName, i % 4 == 1 || i % 8 == 0 ? InspectionStatus.NG : InspectionStatus.OK, 0.25, "", i % 4 == 1 ? [new Finding(0, 0, 1, 1, 1), new Finding(1, 1, 1, 1, 1)] : []);
                                        return Record(recipe, start.AddMinutes(i), i % 4 < 2 ? InspectionStatus.NG : InspectionStatus.OK, 1.25, [first, second]) with { Lot = $"G{i / 4:D2}" };
                                    })
                                    .ToArray();
            CapabilitySpecification spec      = new(key, 5, 13, "同一校正工站、連續型量測、每四件合理子組", true, true, true, null, SubgroupMode.ByLot);
            RecipeKey               alternate = recipe with { RecipeVersion = 2, RecipeHash = "recipe-hash-v2" };
            InspectionRecord[]      extra     = new[] { Record(alternate, start, InspectionStatus.ERROR, 99, []), Record(alternate, start, InspectionStatus.TIMEOUT, 99, []), Record(alternate, start, InspectionStatus.NOT_INSPECTED, 99, []), Record(alternate, start, InspectionStatus.NG, 1.25, []) };
            Report                  report    = Analyze(records.Concat(extra).Reverse(), zone, [spec]);
            Require(report.Totals == new Counts(50, 51, 1, 1, 1) && report.Totals.Total == 104, "檢測狀態統計錯誤");
            Near(report.Totals.Yield, 50d / 101, "良率分母");
            Require(report.DailyYield.Count  == 2   && report.DailyYield[0].Date  == new DateOnly(2026, 11, 29) && report.DailyYield[0].Counts.Total == 54 && report.DailyYield[1].Date == new DateOnly(2026, 11, 30) && report.DailyYield[1].Counts.Total == 50, "指定時區跨日統計錯誤");
            Require(report.CycleTimeMs.Count == 101 && report.UnclassifiedNgParts == 1,                                                                                                                                                                           "Cycle Time 或未分類 NG 工件數錯誤");
            Near(report.CycleTimeMs.Mean, 1.25, "Cycle Time");
            Require(report.NgPareto.Count == 2 && report.NgPareto[0].Tool == other && report.NgPareto[0].NgCount == 38 && report.NgPareto[0].DefectCount == 50 && report.NgPareto[1].NgCount == 25, "Pareto 工具次數與缺陷數錯誤");
            Near(report.NgPareto[0].Fraction,           38d / 63, "Pareto 比例");
            Near(report.NgPareto[1].CumulativeFraction, 1,        "Pareto 累積比例");
            MeasurementSummary summary = report.Measurements.Single();
            Require(summary.Key == key && summary.Values.Count == 100 && summary.ExpectedParts == 100 && summary.MissingParts == 0 && summary.InvalidParts == 0, "量測識別或樣本數錯誤");
            Near(summary.Values.Mean,                    10,                   "平均");
            Near(summary.Values.Minimum,                 9,                    "最小");
            Near(summary.Values.Maximum,                 11,                   "最大");
            Near(summary.Values.SampleStandardDeviation, Math.Sqrt(100d / 99), "樣本標準差");
            Capability capability = report.Capabilities.Single();
            double     within     = 2d / 2.059, overall = Math.Sqrt(100d / 99);
            Require(capability.UnavailableReason is null && capability.SubgroupCount == 25 && capability.SubgroupSize == 4 && capability.Chart is not null && capability.Chart.Points.Count == 25, "合法能力或子組資料不可用");
            Near(capability.WithinSigma,       within,            "組內 sigma");
            Near(capability.OverallSigma,      overall,           "整體 sigma");
            Near(capability.Cp,                8 / (6 * within),  "Cp");
            Near(capability.Cpk,               3 / (3 * within),  "Cpk");
            Near(capability.Pp,                8 / (6 * overall), "Pp");
            Near(capability.Ppk,               3 / (3 * overall), "Ppk");
            Near(capability.Chart!.XBarCenter, 10,                "X-bar 中心線");
            Near(capability.Chart.XBarLower,   10 - 0.729 * 2,    "X-bar LCL");
            Near(capability.Chart.XBarUpper,   10 + 0.729 * 2,    "X-bar UCL");
            Near(capability.Chart.RangeCenter, 2,                 "R-bar");
            Near(capability.Chart.RangeLower,  0,                 "R LCL");
            Near(capability.Chart.RangeUpper,  2.282 * 2,         "R UCL");
            Capability Evaluate(IEnumerable<InspectionRecord> data, CapabilitySpecification? specification) => Analyze(data, zone, specification is null ? null : [specification]).Capabilities.Single(x => x.Key == key);
            Reject(Evaluate(records,          null),                                           "未提供");
            Reject(Evaluate(records,          spec with { LowerLimit = null }),                "雙側");
            Reject(Evaluate(records,          spec with { UpperLimit = double.NaN }),          "雙側");
            Reject(Evaluate(records,          spec with { UpperLimit = 4 }),                   "雙側");
            Reject(Evaluate(records.Take(99), spec),                                           "樣本不足");
            Reject(Evaluate(records,          spec with { SubgroupMode = SubgroupMode.None }), "子組");
            Reject(Evaluate(records,          spec with { ConditionsConfirmed = false }),      "量測條件");
            Reject(Evaluate(records,          spec with { ProcessStable = false }),            "穩定性");
            Reject(Evaluate(records,          spec with { DistributionSuitable = false }),     "常態");
            InspectionRecord[] tooFew = records.Select((r, i) => r with { Lot = $"G{i / 5:D2}" }).ToArray();
            Reject(Evaluate(tooFew, spec), "子組不足");
            InspectionRecord[] uneven = records.Select((r, i) => i == 0 ? r with { Lot = records[4].Lot } : r).ToArray();
            Reject(Evaluate(uneven, spec), "等大小");
            InspectionRecord[] interleaved = records.Select((r, i) => r with { Lot = $"G{i % 25:D2}" }).ToArray();
            Reject(Evaluate(interleaved, spec), "交錯");
            InspectionRecord Change(InspectionRecord record, params ImageMeasurement[] values) => record with { Tools = [record.Tools[0] with { Measurements = values }, record.Tools[1]] };
            InspectionRecord[] invalid = records.ToArray();
            invalid[0] = Change(invalid[0], new ImageMeasurement(key.Measurement, double.NaN, key.Unit));
            Reject(Evaluate(invalid, spec), "無效");
            invalid[0] = Change(invalid[0], new ImageMeasurement(key.Measurement, 9, key.Unit), new ImageMeasurement(key.Measurement, 9, key.Unit));
            Reject(Evaluate(invalid, spec), "重複");
            invalid[0] = Change(invalid[0], new ImageMeasurement(key.Measurement, 9, "px"));
            Report mixedUnits = Analyze(invalid, zone, [spec]);
            Require(mixedUnits.Measurements.Count == 2 && mixedUnits.Measurements.Single(x => x.Key == key).MissingParts == 1, "不同單位遭混合統計");
            Reject(mixedUnits.Capabilities.Single(x => x.Key == key), "缺失");
            invalid[0] = Change(invalid[0]);
            Reject(Evaluate(invalid, spec), "缺失");
            InspectionRecord[] shifted  = records.Select((r, i) => i < 4 ? Change(r, new ImageMeasurement(key.Measurement, 100 + (i % 4 < 2 ? 9 : 11), key.Unit)) : r).ToArray();
            Capability         unstable = Evaluate(shifted, spec);
            Reject(unstable, "管制界限");
            Require(unstable.Chart is not null, "異常管制點未保留");
            IEnumerable<InspectionRecord> constant = records.Select(r => Change(r, new ImageMeasurement(key.Measurement, 10, key.Unit)));
            Reject(Evaluate(constant, spec), "標準差");
            Require(Evaluate(records, spec with { LowerLimit = 1, UpperLimit = 2 }).Cpk is < 0, "超出規格的 Cpk 不應被截斷為零");
            InspectionRecord v2          = records[0] with { RequestId = Guid.NewGuid(), RecipeVersion = 2, RecipeHash = alternate.RecipeHash };
            InspectionRecord changedHash = records[0] with { RequestId = Guid.NewGuid(), RecipeHash = "different-hash" };
            Report           split       = Analyze(records.Append(v2).Append(changedHash), zone, [spec]);
            Require(split.Measurements.Count == 3          && split.Measurements.Single(x => x.Key == key).Values.Count == 100, "Recipe 版本或雜湊遭混合統計");
            Require(Analyze([], zone).Totals.Yield is null && Analyze([extra[0]], zone).DailyYield[0].Counts.Yield is null,     "沒有有效檢測時良率應無值");
            Reject(Evaluate([], spec), "樣本不足");

            try
            {
                Analyze(records.Append(records[0]), zone);
                throw new InvalidOperationException("重複 RequestId 未攔截");
            }
            catch(InvalidDataException)
            {
            }
            string      destination     = Path.Combine(root, "quality-" + Guid.NewGuid().ToString("N"));
            CultureInfo previousCulture = CultureInfo.CurrentCulture;

            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                Report export = Analyze(records.Concat(extra), zone, [spec]);
                ExportCsv(destination, export);
                Require(Directory.GetFiles(destination, "*.csv").Length == CsvFileCount, "CSV 報表不完整");
                List<string[]> daily = ReadCsv(Path.Combine(destination, "DailyYield.csv"));
                Require(daily.Count == 3 && daily[1][0] == "2026-11-29" && daily[1][9] == "1.25", "CSV 日期或 InvariantCulture 錯誤");
                List<string[]> csv = ReadCsv(Path.Combine(destination, "Measurements.csv"));
                Require(csv.Count == 2 && csv[1][4] == "'" + tool.ToolName && csv[1][5] == key.Measurement && csv[1][7] == "100", "CSV 特殊字元、公式防護或欄位資料錯誤");
                Near(double.Parse(csv[1][8], CultureInfo.InvariantCulture), 10, "量測平均值 CSV");
                List<string[]> capabilityCsv = ReadCsv(Path.Combine(destination, "Capability.csv"));
                Near(double.Parse(capabilityCsv[1][15], CultureInfo.InvariantCulture), capability.Cp!.Value, "Cp CSV");
                Require(ReadCsv(Path.Combine(destination, "Subgroups.csv")).Count == 26, "子組 CSV 缺少資料");
                string unavailable = destination + "-unavailable";
                ExportCsv(unavailable, Analyze(records, zone));
                string[] cells = ReadCsv(Path.Combine(unavailable, "Capability.csv"))[1];
                Require(cells[15] == "" && cells[16] == "" && cells[17] == "" && cells[18] == "" && cells[19].Contains("雙側", StringComparison.Ordinal), "不可用指標被匯出成數值或未附原因");

                try
                {
                    ExportCsv(destination, export);
                    throw new InvalidOperationException("既有報表遭覆寫");
                }
                catch(IOException)
                {
                }
            }
            finally
            {
                CultureInfo.CurrentCulture = previousCulture;
            }
            VerifyTrendAndHistograms(root);
        }

        private static void VerifyTrendAndHistograms(string root)
        {
            TimeZoneInfo   zone    = TimeZoneInfo.CreateCustomTimeZone("Taipei-fixture", TimeSpan.FromHours(8), "Taipei", "Taipei");
            RecipeKey      recipe  = new(Guid.NewGuid(), 1, "trend-hash");
            RecipeKey      v2      = recipe with { RecipeVersion = 2, RecipeHash = "trend-hash-v2" };
            RecipeKey      changed = recipe with { RecipeHash = "changed-hash" };
            ToolKey        tool    = new(recipe, Guid.NewGuid(), "width");
            DateTimeOffset start   = new(2026, 11, 29, 15, 59, 0, TimeSpan.Zero); // Sunday 23:59

            InspectionRecord[] records = new[]
            {
                Record(recipe, start,                          InspectionStatus.OK,            1, []), Record(recipe, start.AddMinutes(1), InspectionStatus.NG,    1, []),                                                                                   // Monday 00:00
                Record(recipe, start.AddMinutes(2),            InspectionStatus.OK,            1, []), Record(recipe, start.AddMinutes(3), InspectionStatus.ERROR, 1, []), Record(recipe,  start.AddDays(1).AddMinutes(1), InspectionStatus.TIMEOUT, 1, []), // Dec 1
                Record(recipe, start.AddDays(1).AddMinutes(2), InspectionStatus.NOT_INSPECTED, 1, []), Record(v2,     start,               InspectionStatus.OK,    1, []), Record(changed, start,                          InspectionStatus.NG,      1, []),
            };
            Report trend = Analyze(records.Reverse(), zone);

            foreach(PeriodGranularity grain in Enum.GetValues<PeriodGranularity>())
            {
                ProductionPeriod[] buckets = trend.ProductionTrend.Where(p => p.Granularity == grain).ToArray();
                Require(buckets.Sum(p => p.Counts.Total)                                == records.Length && buckets.Sum(p => p.Completed)                 == 5,                                                            "時間分桶總數或完成產量不符");
                Require(buckets.Where(p => p.Recipe == recipe).Sum(p => p.Counts.Total) == 6              && buckets.Single(p => p.Recipe == v2).Completed == 1 && buckets.Single(p => p.Recipe == changed).Counts.NG == 1, "配方版本/hash 混入趨勢");
            }
            ProductionPeriod[] hours = trend.ProductionTrend.Where(p => p.Recipe == recipe && p.Granularity == PeriodGranularity.Hour).ToArray();
            Require(hours.Length == 3 && hours[0].Date == new DateOnly(2026, 11, 29) && hours[0].Hour == 23 && hours[0].OffsetMinutes == 480 && hours[1].Date == new DateOnly(2026, 11, 30) && hours[1].Hour == 0 && hours[1].Counts == new Counts(1, 1, 1, 0, 0) && hours[1].Counts.Yield == .5 && hours[2].Completed == 0 && hours[2].Counts.Yield is null, "跨小時／未檢測良率真值不符");
            ProductionPeriod[] weeks = trend.ProductionTrend.Where(p => p.Recipe == recipe && p.Granularity == PeriodGranularity.Week).ToArray();
            Require(weeks.Length == 2 && weeks[0].Date == new DateOnly(2026, 11, 23) && weeks[0].Counts.Total == 1 && weeks[1].Date == new DateOnly(2026, 11, 30) && weeks[1].Counts == new Counts(1, 1, 1, 1, 1), "跨週或週一分桶真值不符");
            ProductionPeriod[] months = trend.ProductionTrend.Where(p => p.Recipe == recipe && p.Granularity == PeriodGranularity.Month).ToArray();
            Require(months.Length == 2 && months[0].Date == new DateOnly(2026, 11, 1) && months[0].Counts.Total == 4 && months[1].Date == new DateOnly(2026, 12, 1) && months[1].Counts.Total == 2 && months[1].Counts.Yield is null, "跨月真值不符");

            Report year = Analyze([
                Record(recipe, new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero), InspectionStatus.OK, 1, []),
                Record(recipe, new DateTimeOffset(2027, 1,  1,  12, 0, 0, TimeSpan.Zero), InspectionStatus.NG, 1, []),
            ], zone);
            Require(year.ProductionTrend.Single(p => p.Granularity == PeriodGranularity.Week).Date == new DateOnly(2026, 12, 28) && year.ProductionTrend.Count(p => p.Granularity == PeriodGranularity.Month) == 2, "跨年週／月分桶不符");

            // Deterministic custom DST zone: no dependence on installed time zone database.
            TimeZoneInfo.AdjustmentRule rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), TimeSpan.FromHours(1), TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 8), TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1));
            TimeZoneInfo                dst  = TimeZoneInfo.CreateCustomTimeZone("DST-fixture", TimeSpan.FromHours(-5), "DST", "Standard", "Daylight", [rule]);

            Report fall = Analyze([
                Record(recipe, new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero), InspectionStatus.OK, 1, []),
                Record(recipe, new DateTimeOffset(2026, 11, 1, 6, 30, 0, TimeSpan.Zero), InspectionStatus.NG, 1, []),
            ], dst);
            ProductionPeriod[] repeated = fall.ProductionTrend.Where(p => p.Granularity == PeriodGranularity.Hour).ToArray();
            Require(repeated.Length == 2 && repeated[0].Hour == 1 && repeated[1].Hour == 1 && repeated[0].OffsetMinutes == -240 && repeated[1].OffsetMinutes == -300 && repeated[0].Counts.OK == 1 && repeated[1].Counts.NG == 1 && repeated[0].Label != repeated[1].Label && fall.ProductionTrend.Single(p => p.Granularity == PeriodGranularity.Day).Counts.Total == 2, "DST 重複小時被合併");

            Report spring = Analyze([
                Record(recipe, new DateTimeOffset(2026, 3, 8, 6, 59, 0, TimeSpan.Zero), InspectionStatus.OK, 1, []),
                Record(recipe, new DateTimeOffset(2026, 3, 8, 7, 0,  0, TimeSpan.Zero), InspectionStatus.OK, 1, []),
            ], dst);
            Require(spring.ProductionTrend.Where(p => p.Granularity == PeriodGranularity.Hour).Select(p => p.Hour).SequenceEqual(new int?[] { 1, 3 }), "DST 不存在小時被捏造");
            Require(Analyze([], zone).ProductionTrend.Count == 0 && Analyze([], zone).Histograms.Count == 0,                                           "空報表產生假資料");

            InspectionRecord Sample(double value, string unit = "mm", string camera = "CAM-A", string lot = "LOT-A", string version = "ABI2/Caliper/1", double lower = -10, RecipeKey? r = null, string name = "offset")
            {
                InspectionRecord item = Record(r ?? recipe, start, InspectionStatus.OK, 1, [
                    new ToolResult(tool.ToolId, tool.ToolName, InspectionStatus.OK, 1, "", []) { ToolVersion = version, Measurements = [new ImageMeasurement(name, value, unit) { LowerLimit = lower, UpperLimit = 10, Nominal = 0 }] },
                ]);
                Guid trigger = Guid.NewGuid();
                return item with { CameraId = camera, Lot = lot, TriggerId = trigger, Frame = new FrameMetadata(camera, Guid.NewGuid(), trigger, item.RequestId, start, FramePixelFormat.Mono8, 4, 2, 4) };
            }

            List<InspectionRecord> samples = new(Enumerable.Range(-5, 11).Select(i => Sample(i)));

            samples.AddRange([
                Sample(7,  unit: "px"), Sample(7,        camera: "CAM-B"), Sample(7,           lot: "LOT-B"),
                Sample(7,  version: "other"), Sample(7,  lower: -9), Sample(7,                 r: v2), Sample(7, r: changed),
                Sample(-2, name: "constant"), Sample(-2, name: "constant"), Sample(double.NaN, name: "invalid"),
                Sample(2,  lower: double.NaN,            name: "invalid-limit"),
            ]);
            InspectionRecord duplicate = Sample(2, name: "duplicate");
            samples.Add(duplicate with { Tools = [duplicate.Tools[0] with { Measurements = [duplicate.Tools[0].Measurements![0], duplicate.Tools[0].Measurements![0]] }] });
            samples.Add(Sample(3, name: "uninspected") with { Status = InspectionStatus.NOT_INSPECTED });
            Report    histogramReport = Analyze(samples, zone);
            Histogram main            = histogramReport.Histograms.Single(h => h.Samples.Count == 11);
            Require(main.Key.MetadataComplete && main.Bins.Count                                     == 10 && main.Bins.Select(b => b.Count).SequenceEqual(new long[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 2 }) && main.Bins[0].Lower == -5 && main.Bins[^1].Upper == 5 && main.Bins[^1].UpperInclusive && main.Bins.Take(9).All(b => !b.UpperInclusive), "Histogram 負值、邊界、最後一格真值不符");
            Require(histogramReport.Histograms.Count(h => h.Key.Measurement.Measurement == "offset") == 8  && histogramReport.Histograms.Where(h => h.Key.Measurement.Measurement == "offset").Sum(h => h.Samples.Count)      == 18,                                                                                                              "Histogram 混入不同版本、條件、單位");
            Histogram constant = histogramReport.Histograms.Single(h => h.Key.Measurement.Measurement == "constant");
            Require(constant.Bins.Single() == new HistogramBin(-2, -2, true, 2),                                                                                                                                                                                                                            "負常數資料應有單點區間");
            Require(histogramReport.Histograms.Where(h => h.Key.Measurement.Measurement is "invalid" or "invalid-limit" or "duplicate").All(h => h.Samples.Count == 0 && h.InvalidParts == 1 && h.Bins.Count == 0) && !histogramReport.Histograms.Any(h => h.Key.Measurement.Measurement == "uninspected"), "Histogram 無效、重複、未檢測樣本處理錯誤");
            SpcSample H(double value) => new(Guid.NewGuid(), start, "", "", value);
            IReadOnlyList<HistogramBin> extremes = BinSamples([H(-double.MaxValue), H(0), H(double.MaxValue)]);
            Require(extremes.Sum(x => x.Count) == 3 && extremes.All(x => double.IsFinite(x.Lower) && double.IsFinite(x.Upper)), "極端數值 Histogram 溢位");
            IReadOnlyList<HistogramBin> adjacent = BinSamples([H(1), H(Math.BitIncrement(1))]);
            Require(adjacent.Count == 1 && adjacent[0].Count == 2, "不可區分浮點邊界應合併");
            string      destination = Path.Combine(root, "quality-trend-" + Guid.NewGuid().ToString("N"));
            CultureInfo culture     = CultureInfo.CurrentCulture;

            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                ExportCsv(destination, histogramReport);
                List<string[]> bins   = ReadCsv(Path.Combine(destination, "Histogram.csv"));
                List<string[]> raw    = ReadCsv(Path.Combine(destination, "HistogramSamples.csv"));
                List<string[]> trends = ReadCsv(Path.Combine(destination, "ProductionTrend.csv"));
                int Column(string[] header, string name) => Array.IndexOf(header, name);
                int        validIndex = Column(bins[0], "ValidSamples"), idIndex = Column(bins[0], "HistogramId");
                string[][] mainRows   = bins.Skip(1).Where(r => r[validIndex] == "11").ToArray();
                double[]   points     = raw.Skip(1).Where(r => r[0]           == mainRows[0][idIndex]).Select(r => double.Parse(r[^1], CultureInfo.InvariantCulture)).ToArray();
                Require(points.Length == 11 && mainRows.Length == 10, "Histogram CSV 原始樣本／區間缺失");

                foreach(string[] row in mainRows)
                {
                    double low       = double.Parse(row[Column(bins[0], "Lower")], CultureInfo.InvariantCulture);
                    double high      = double.Parse(row[Column(bins[0], "Upper")], CultureInfo.InvariantCulture);
                    bool   inclusive = row[Column(bins[0], "UpperInclusive")]                   == "1";
                    Require(points.Count(p => p >= low && (p < high || inclusive && p == high)) == long.Parse(row[Column(bins[0], "Count")], CultureInfo.InvariantCulture), "Histogram CSV 無法以原始樣本重算");
                }

                foreach(string[] row in trends.Skip(1))
                {
                    long ok = long.Parse(row[Column(trends[0], "OK")], CultureInfo.InvariantCulture);
                    long ng = long.Parse(row[Column(trends[0], "NG")], CultureInfo.InvariantCulture);
                    Require(long.Parse(row[Column(trends[0], "Completed")], CultureInfo.InvariantCulture) == ok + ng, "CSV 完成產量不可重算");
                    string yield = row[Column(trends[0], "YieldFraction")];

                    if(ok + ng == 0)
                    {
                        Require(yield == "", "空良率 CSV 不應為 0 或 100%");
                    }
                    else
                    {
                        Near(double.Parse(yield, CultureInfo.InvariantCulture), (double)ok / (ok + ng), "CSV 良率不可重算");
                    }
                }
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }

            // Exercise the actual persisted-result streaming entry point too.
            ResultRepository repository = new(Path.Combine(root, "trend-stream-" + Guid.NewGuid().ToString("N")));
            byte[]           image      = [.. "P5\n4 2\n255\n"u8, 0, 1, 2, 3, 4, 5, 6, 7];

            foreach(InspectionRecord item in new[] { Sample(-1), Sample(2) })
            {
                repository.Insert(item with { SourceHash = ResultFileCodec.Hash(image) }, image, null);
            }
            Report persisted = repository.AnalyzeQuality(new ResultRepository.Filter(), zone);
            Require(persisted.Totals.OK == 2 && persisted.Histograms.Single().Samples.Count == 2 && persisted.ProductionTrend.Where(p => p.Granularity == PeriodGranularity.Hour).Single().Completed == 2, "正式 ResultRepository 資料串流未包含新統計");
            Console.WriteLine("PASS Quality trend/histogram: cross hour/week/month/year, DST, recipe/conditions isolation, raw CSV recompute, persisted stream");
        }

        internal static void VerifyTrendUi()
        {
            RecipeKey      recipe = new(Guid.NewGuid(), 1, "UI-trend");
            Guid           toolId = Guid.NewGuid();
            DateTimeOffset time   = new(2026, 11, 30, 23, 0, 0, TimeSpan.Zero);

            InspectionRecord Sample(double value, string unit, DateTimeOffset timestamp) => Record(recipe, timestamp, InspectionStatus.OK, 1, [
                new ToolResult(toolId, "UI measurement", InspectionStatus.OK, 1, "", []) { Measurements = [new ImageMeasurement("offset", value, unit)] },
            ]);

            Report report = Analyze([
                Sample(-1, "mm", time), Sample(1, "mm", time.AddHours(1)),
                Sample(9,  "px", time.AddHours(1)),
            ], TimeZoneInfo.Utc);
            using QualityReportDialog dialog = new(report, () => true);
            dialog.CreateControl();
            dialog.PerformLayout();
            T Find<T>(string name) where T : Control => (T)dialog.Controls.Find(name, true).Single();
            TabControl tabs = Find<TabControl>("_tabs");
            tabs.SelectedTab = Find<TabPage>("_trendTab");
            ComboBox     period = Find<ComboBox>("_period");
            DataGridView trend  = Find<DataGridView>("_trendGrid");
            period.SelectedIndex = (int)PeriodGranularity.Hour;
            Require(trend.RowCount == 2 && Equals(trend.Rows[1].Cells[1].Value, 2L) && Equals(trend.Rows[1].Cells[8].Value, 1d.ToString("P2", CultureInfo.InvariantCulture)), "趨勢 UI 小時產量與良率不符");
            period.SelectedIndex = (int)PeriodGranularity.Week;
            Require(trend.RowCount == 1 && Equals(trend.Rows[0].Cells[1].Value, 3L), "趨勢 UI 切換每週失敗");
            period.SelectedIndex = (int)PeriodGranularity.Month;
            Require(trend.RowCount == 2, "趨勢 UI 切換跨月失敗");

            using(Bitmap bitmap = new(dialog.Width, dialog.Height))
            {
                dialog.DrawToBitmap(bitmap, dialog.ClientRectangle);
            }
            tabs.SelectedTab = Find<TabPage>("_histogramTab");
            ComboBox     histSelector = Find<ComboBox>("_histogramSelector");
            DataGridView hist         = Find<DataGridView>("_histogramGrid");
            Require(histSelector.Items.Count == 2 && hist.RowCount == 10 && Equals(hist.Rows[0].Cells[1].Value, "-1"), "Histogram UI 預設區間不符");
            histSelector.SelectedIndex = 1;
            Require(hist.RowCount == 1 && Equals(hist.Rows[0].Cells[1].Value, "9") && Equals(hist.Rows[0].Cells[4].Value, 1L), "Histogram UI 常數／不同單位切換不符");

            using(Bitmap bitmap = new(dialog.Width, dialog.Height))
            {
                dialog.DrawToBitmap(bitmap, dialog.ClientRectangle);
            }
            using QualityReportDialog empty = new(Analyze([], TimeZoneInfo.Utc), () => true);
            Require(((DataGridView)empty.Controls.Find("_histogramGrid", true).Single()).RowCount == 0 && ((DataGridView)empty.Controls.Find("_trendGrid", true).Single()).RowCount == 0, "空報表 UI 產生假資料");
            Console.WriteLine("PASS Quality trend/histogram UI: fixed tabs, selectors, virtual cells, draw, empty");
        }

        private static InspectionRecord Record(RecipeKey recipe, DateTimeOffset time, InspectionStatus status, double elapsed, ToolResult[] tools) => new(Guid.NewGuid(), "", "LOT", time, recipe.RecipeId, recipe.RecipeVersion, recipe.RecipeHash, "offline.png", "", status, elapsed, "", tools);

        private static List<string[]> ReadCsv(string path)
        {
            using TextFieldParser parser = new(path, new UTF8Encoding(false, true));
            parser.SetDelimiters(",");
            parser.HasFieldsEnclosedInQuotes = true;
            parser.TrimWhiteSpace            = false;
            List<string[]> rows = new();

            while(!parser.EndOfData)
            {
                rows.Add(parser.ReadFields()!);
            }
            Require(rows.All(r => r.Length == rows[0].Length), "CSV 欄位數錯誤");
            return rows;
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void Near(double? value, double expected, string message) => Require(value is double actual && double.IsFinite(actual) && Math.Abs(actual - expected) < 1e-10, message);

        private static void Reject(Capability result, string reason) => Require(result.Cp is null && result.Cpk is null && result.Pp is null && result.Ppk is null && result.UnavailableReason?.Contains(reason, StringComparison.Ordinal) == true, $"無效 SPC 未被拒絕：預期 {reason}，實際 {result.UnavailableReason}");
    }
}
