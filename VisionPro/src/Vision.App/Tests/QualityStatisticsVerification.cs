using System.Globalization;
using Microsoft.VisualBasic.FileIO;
using static VisionPro.QualityStatistics;

namespace VisionPro;

internal static class QualityStatisticsVerification
{
    internal static void Run(string root)
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+08:00", TimeSpan.FromHours(8), "UTC+08:00", "UTC+08:00");
        var recipe = new RecipeKey(Guid.NewGuid(), 1, "recipe-hash-v1");
        var tool = new ToolKey(recipe, Guid.NewGuid(), "=工具, \"中文\"\r\n第二行");
        var other = new ToolKey(recipe, Guid.NewGuid(), "外觀");
        var key = new MeasurementKey(tool, "長度, \"A\"", "mm");
        var start = new DateTimeOffset(2026, 11, 29, 15, 10, 0, TimeSpan.Zero);
        var records = Enumerable.Range(0, 100).Select(i =>
        {
            var first = new ToolResult(tool.ToolId, tool.ToolName, i % 4 == 0 ? InspectionStatus.NG : InspectionStatus.OK,
                0.5, "", []) { Measurements = [new(key.Measurement, i % 4 < 2 ? 9 : 11, key.Unit)] };
            var second = new ToolResult(other.ToolId, other.ToolName, i % 4 == 1 || i % 8 == 0 ? InspectionStatus.NG : InspectionStatus.OK,
                0.25, "", i % 4 == 1 ? [new Finding(0, 0, 1, 1, 1), new Finding(1, 1, 1, 1, 1)] : []);
            return Record(recipe, start.AddMinutes(i), i % 4 < 2 ? InspectionStatus.NG : InspectionStatus.OK, 1.25, [first, second]);
        }).ToArray();
        var groupMap = records.Select((r, i) => (r.RequestId, Group: $"G{i / 4:D2}")).ToDictionary(x => x.RequestId, x => x.Group);
        var spec = new CapabilitySpecification(key, 5, 13, "同一校正工站、連續型量測、每四件合理子組", true, true, true, groupMap);
        var alternate = recipe with { RecipeVersion = 2, RecipeHash = "recipe-hash-v2" };
        var extra = new[]
        {
            Record(alternate, start, InspectionStatus.ERROR, 99, []),
            Record(alternate, start, InspectionStatus.TIMEOUT, 99, []),
            Record(alternate, start, InspectionStatus.NOT_INSPECTED, 99, []),
            Record(alternate, start, InspectionStatus.NG, 1.25, [])
        };
        var report = Analyze(records.Concat(extra).Reverse(), zone, [spec]);
        Require(report.Totals == new Counts(50, 51, 1, 1, 1) && report.Totals.Total == 104, "檢測狀態統計錯誤");
        Near(report.Totals.Yield, 50d / 101, "良率分母");
        Require(report.DailyYield.Count == 2 && report.DailyYield[0].Date == new DateOnly(2026, 11, 29) &&
            report.DailyYield[0].Counts.Total == 54 && report.DailyYield[1].Date == new DateOnly(2026, 11, 30) &&
            report.DailyYield[1].Counts.Total == 50, "指定時區跨日統計錯誤");
        Require(report.CycleTimeMs.Count == 101 && report.UnclassifiedNgParts == 1, "Cycle Time 或未分類 NG 工件數錯誤");
        Near(report.CycleTimeMs.Mean, 1.25, "Cycle Time");
        Require(report.NgPareto.Count == 2 && report.NgPareto[0].Tool == other &&
            report.NgPareto[0].NgCount == 38 && report.NgPareto[0].DefectCount == 50 &&
            report.NgPareto[1].NgCount == 25, "Pareto 工具次數與缺陷數錯誤");
        Near(report.NgPareto[0].Fraction, 38d / 63, "Pareto 比例");
        Near(report.NgPareto[1].CumulativeFraction, 1, "Pareto 累積比例");

        var summary = report.Measurements.Single();
        Require(summary.Key == key && summary.Values.Count == 100 && summary.ExpectedParts == 100 &&
            summary.MissingParts == 0 && summary.InvalidParts == 0, "量測識別或樣本數錯誤");
        Near(summary.Values.Mean, 10, "平均");
        Near(summary.Values.Minimum, 9, "最小");
        Near(summary.Values.Maximum, 11, "最大");
        Near(summary.Values.SampleStandardDeviation, Math.Sqrt(100d / 99), "樣本標準差");
        var capability = report.Capabilities.Single();
        double within = 2d / 2.059, overall = Math.Sqrt(100d / 99);
        Require(capability.UnavailableReason is null && capability.SubgroupCount == 25 && capability.SubgroupSize == 4 &&
            capability.Chart is not null && capability.Chart.Points.Count == 25, "合法能力或子組資料不可用");
        Near(capability.WithinSigma, within, "組內 sigma");
        Near(capability.OverallSigma, overall, "整體 sigma");
        Near(capability.Cp, 8 / (6 * within), "Cp");
        Near(capability.Cpk, 3 / (3 * within), "Cpk");
        Near(capability.Pp, 8 / (6 * overall), "Pp");
        Near(capability.Ppk, 3 / (3 * overall), "Ppk");
        Near(capability.Chart!.XBarCenter, 10, "X-bar 中心線");
        Near(capability.Chart.XBarLower, 10 - 0.729 * 2, "X-bar LCL");
        Near(capability.Chart.XBarUpper, 10 + 0.729 * 2, "X-bar UCL");
        Near(capability.Chart.RangeCenter, 2, "R-bar");
        Near(capability.Chart.RangeLower, 0, "R LCL");
        Near(capability.Chart.RangeUpper, 2.282 * 2, "R UCL");

        Capability Evaluate(IEnumerable<InspectionRecord> data, CapabilitySpecification? specification) =>
            Analyze(data, zone, specification is null ? null : [specification]).Capabilities.Single(x => x.Key == key);
        Reject(Evaluate(records, null), "未提供");
        Reject(Evaluate(records, spec with { LowerLimit = null }), "雙側");
        Reject(Evaluate(records, spec with { UpperLimit = double.NaN }), "雙側");
        Reject(Evaluate(records, spec with { UpperLimit = 4 }), "雙側");
        Reject(Evaluate(records.Take(99), spec), "樣本不足");
        Reject(Evaluate(records, spec with { Subgroups = null }), "子組");
        Reject(Evaluate(records, spec with { Subgroups = groupMap.Where(x => x.Key != records[0].RequestId).ToDictionary() }), "子組");
        Reject(Evaluate(records, spec with { ConditionsConfirmed = false }), "量測條件");
        Reject(Evaluate(records, spec with { ProcessStable = false }), "穩定性");
        Reject(Evaluate(records, spec with { DistributionSuitable = false }), "常態");
        var tooFew = records.Select((r, i) => (r.RequestId, Group: $"G{i / 5}")).ToDictionary(x => x.RequestId, x => x.Group);
        Reject(Evaluate(records, spec with { Subgroups = tooFew }), "子組不足");
        var uneven = new Dictionary<Guid, string>(groupMap) { [records[0].RequestId] = groupMap[records[4].RequestId] };
        Reject(Evaluate(records, spec with { Subgroups = uneven }), "等大小");
        var interleaved = records.Select((r, i) => (r.RequestId, Group: $"G{i % 25}")).ToDictionary(x => x.RequestId, x => x.Group);
        Reject(Evaluate(records, spec with { Subgroups = interleaved }), "交錯");

        InspectionRecord Change(InspectionRecord record, params ImageMeasurement[] values) =>
            record with { Tools = [record.Tools[0] with { Measurements = values }, record.Tools[1]] };
        var invalid = records.ToArray();
        invalid[0] = Change(invalid[0], new ImageMeasurement(key.Measurement, double.NaN, key.Unit));
        Reject(Evaluate(invalid, spec), "無效");
        invalid[0] = Change(invalid[0], new ImageMeasurement(key.Measurement, 9, key.Unit), new ImageMeasurement(key.Measurement, 9, key.Unit));
        Reject(Evaluate(invalid, spec), "重複");
        invalid[0] = Change(invalid[0], new ImageMeasurement(key.Measurement, 9, "px"));
        var mixedUnits = Analyze(invalid, zone, [spec]);
        Require(mixedUnits.Measurements.Count == 2 && mixedUnits.Measurements.Single(x => x.Key == key).MissingParts == 1,
            "不同單位遭混合統計");
        Reject(mixedUnits.Capabilities.Single(x => x.Key == key), "缺失");
        invalid[0] = Change(invalid[0]);
        Reject(Evaluate(invalid, spec), "缺失");
        var shifted = records.Select((r, i) => i < 4
            ? Change(r, new ImageMeasurement(key.Measurement, 100 + (i % 4 < 2 ? 9 : 11), key.Unit)) : r).ToArray();
        var unstable = Evaluate(shifted, spec);
        Reject(unstable, "管制界限");
        Require(unstable.Chart is not null, "異常管制點未保留");
        var constant = records.Select(r => Change(r, new ImageMeasurement(key.Measurement, 10, key.Unit)));
        Reject(Evaluate(constant, spec), "標準差");
        Require(Evaluate(records, spec with { LowerLimit = 1, UpperLimit = 2 }).Cpk is < 0, "超出規格的 Cpk 不應被截斷為零");

        var v2 = records[0] with { RequestId = Guid.NewGuid(), RecipeVersion = 2, RecipeHash = alternate.RecipeHash };
        var changedHash = records[0] with { RequestId = Guid.NewGuid(), RecipeHash = "different-hash" };
        var split = Analyze(records.Append(v2).Append(changedHash), zone, [spec]);
        Require(split.Measurements.Count == 3 && split.Measurements.Single(x => x.Key == key).Values.Count == 100,
            "Recipe 版本或雜湊遭混合統計");
        Require(Analyze([], zone).Totals.Yield is null && Analyze([extra[0]], zone).DailyYield[0].Counts.Yield is null,
            "沒有有效檢測時良率應無值");
        Reject(Evaluate([], spec), "樣本不足");
        try { Analyze(records.Append(records[0]), zone); throw new InvalidOperationException("重複 RequestId 未攔截"); }
        catch (InvalidDataException) { }

        string destination = Path.Combine(root, "quality-" + Guid.NewGuid().ToString("N"));
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var export = Analyze(records.Concat(extra), zone, [spec]);
            ExportCsv(destination, export);
            Require(Directory.GetFiles(destination, "*.csv").Length == 6, "CSV 報表不完整");
            var daily = ReadCsv(Path.Combine(destination, "DailyYield.csv"));
            Require(daily.Count == 3 && daily[1][0] == "2026-11-29" && daily[1][9] == "1.25", "CSV 日期或 InvariantCulture 錯誤");
            var csv = ReadCsv(Path.Combine(destination, "Measurements.csv"));
            Require(csv.Count == 2 && csv[1][4] == "'" + tool.ToolName && csv[1][5] == key.Measurement &&
                csv[1][7] == "100", "CSV 特殊字元、公式防護或欄位資料錯誤");
            Near(double.Parse(csv[1][8], CultureInfo.InvariantCulture), 10, "量測平均值 CSV");
            var capabilityCsv = ReadCsv(Path.Combine(destination, "Capability.csv"));
            Near(double.Parse(capabilityCsv[1][15], CultureInfo.InvariantCulture), capability.Cp!.Value, "Cp CSV");
            Require(ReadCsv(Path.Combine(destination, "Subgroups.csv")).Count == 26, "子組 CSV 缺少資料");
            string unavailable = destination + "-unavailable";
            ExportCsv(unavailable, Analyze(records, zone));
            string[] cells = ReadCsv(Path.Combine(unavailable, "Capability.csv"))[1];
            Require(cells[15] == "" && cells[16] == "" && cells[17] == "" && cells[18] == "" &&
                cells[19].Contains("雙側", StringComparison.Ordinal), "不可用指標被匯出成數值或未附原因");
            try { ExportCsv(destination, export); throw new InvalidOperationException("既有報表遭覆寫"); }
            catch (IOException) { }
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    private static InspectionRecord Record(RecipeKey recipe, DateTimeOffset time, InspectionStatus status,
        double elapsed, ToolResult[] tools) => new(Guid.NewGuid(), "", "LOT", time, recipe.RecipeId,
        recipe.RecipeVersion, recipe.RecipeHash, "offline.png", "", status, elapsed, "", tools);

    private static List<string[]> ReadCsv(string path)
    {
        using var parser = new TextFieldParser(path, new System.Text.UTF8Encoding(false, true));
        parser.SetDelimiters(",");
        parser.HasFieldsEnclosedInQuotes = true;
        parser.TrimWhiteSpace = false;
        var rows = new List<string[]>();
        while (!parser.EndOfData) rows.Add(parser.ReadFields()!);
        Require(rows.All(r => r.Length == rows[0].Length), "CSV 欄位數錯誤");
        return rows;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Near(double? value, double expected, string message) =>
        Require(value is double actual && double.IsFinite(actual) && Math.Abs(actual - expected) < 1e-10, message);

    private static void Reject(Capability result, string reason) =>
        Require(result.Cp is null && result.Cpk is null && result.Pp is null && result.Ppk is null &&
            result.UnavailableReason?.Contains(reason, StringComparison.Ordinal) == true,
            $"無效 SPC 未被拒絕：預期 {reason}，實際 {result.UnavailableReason}");
}
