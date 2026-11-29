using System.Globalization;
using System.Text;

namespace VisionPro;

internal static partial class QualityStatistics
{
    /// <summary>將同一次計算的完整報表原子發布至新目錄，避免覆蓋或留下部分報表。</summary>
    internal static void ExportCsv(string directory, Report report)
    {
        ArgumentNullException.ThrowIfNull(report);
        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string parent = Path.GetDirectoryName(destination) ?? throw new ArgumentException("報表目錄不可為磁碟根目錄。");
        Directory.CreateDirectory(parent);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("報表匯出目錄已存在，請指定新目錄。");
        string temporary = Path.Combine(parent, ".quality-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            WriteTable(temporary, "Summary.csv",
                "TimeZone,Total,OK,NG,Error,Timeout,NotInspected,YieldFraction,CycleSampleCount,CycleMeanMs,CycleMinMs,CycleMaxMs,CycleSampleStdDevMs,UnclassifiedNgParts,UnidentifiedMeasurements",
                [[report.TimeZoneId, .. CountCells(report.Totals), .. DistributionCells(report.CycleTimeMs),
                    report.UnclassifiedNgParts, report.UnidentifiedMeasurements]]);
            WriteTable(temporary, "DailyYield.csv",
                "Date,Total,OK,NG,Error,Timeout,NotInspected,YieldFraction,CycleSampleCount,CycleMeanMs,CycleMinMs,CycleMaxMs,CycleSampleStdDevMs",
                report.DailyYield.Select(x => (object?[])[x.Date, .. CountCells(x.Counts), .. DistributionCells(x.CycleTimeMs)]));
            WriteTable(temporary, "NgPareto.csv",
                "RecipeId,RecipeVersion,RecipeHash,ToolId,ToolName,NgCount,DefectCount,Fraction,CumulativeFraction",
                report.NgPareto.Select(x => (object?[])[.. ToolCells(x.Tool), x.NgCount, x.DefectCount, x.Fraction, x.CumulativeFraction]));
            WriteTable(temporary, "Measurements.csv",
                MeasurementHeader + ",SampleCount,Mean,Min,Max,SampleStdDev,ExpectedParts,InvalidParts,MissingParts",
                report.Measurements.Select(x => (object?[])[.. MeasurementCells(x.Key), .. DistributionCells(x.Values),
                    x.ExpectedParts, x.InvalidParts, x.MissingParts]));
             WriteTable(temporary, "Capability.csv",
                MeasurementHeader + ",LowerSpecLimit,UpperSpecLimit,MeasurementConditions,SampleCount,SubgroupCount,SubgroupSize,WithinSigma_RbarOverD2,OverallSampleSigma,Cp,Cpk,Pp,Ppk,UnavailableReason,UnassignedSubgroupCount",
                report.Capabilities.Select(x => (object?[])[.. MeasurementCells(x.Key), x.LowerLimit, x.UpperLimit,
                    x.MeasurementConditions, x.SampleCount, x.SubgroupCount, x.SubgroupSize, x.WithinSigma, x.OverallSigma,
                    x.Cp, x.Cpk, x.Pp, x.Ppk, x.UnavailableReason, x.UnassignedSubgroupCount]));
            WriteTable(temporary, "Subgroups.csv",
                MeasurementHeader + ",SubgroupId,Start,End,Count,Mean,Range,XbarCenter,XbarLCL,XbarUCL,RCenter,RLCL,RUCL",
                report.Capabilities.Where(x => x.Chart is not null).SelectMany(x => x.Chart!.Points.Select(p => (object?[])
                [
                    .. MeasurementCells(x.Key), p.Id, p.Start, p.End, p.Count, p.Mean, p.Range,
                    x.Chart.XBarCenter, x.Chart.XBarLower, x.Chart.XBarUpper, x.Chart.RangeCenter, x.Chart.RangeLower, x.Chart.RangeUpper
                ])));
            Directory.Move(temporary, destination);
        }
        finally
        {
            if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true);
        }
    }

    private const string MeasurementHeader = "RecipeId,RecipeVersion,RecipeHash,ToolId,ToolName,Measurement,Unit";
    private static object?[] CountCells(Counts x) => [x.Total, x.OK, x.NG, x.Error, x.Timeout, x.NotInspected, x.Yield];
    private static object?[] DistributionCells(Distribution x) =>
        [x.Count, x.Mean, x.Minimum, x.Maximum, x.SampleStandardDeviation];
    private static object?[] ToolCells(ToolKey x) =>
        [x.Recipe.RecipeId, x.Recipe.RecipeVersion, x.Recipe.RecipeHash, x.ToolId, x.ToolName];
    private static object?[] MeasurementCells(MeasurementKey x) => [.. ToolCells(x.Tool), x.Measurement, x.Unit];

    private static void WriteTable(string directory, string name, string header, IEnumerable<object?[]> rows)
    {
        using var stream = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false, true), leaveOpen: true) { NewLine = "\r\n" })
        {
            writer.WriteLine(header);
            foreach (var row in rows)
                writer.WriteLine(string.Join(',', row.Select(CsvCell)));
        }
        stream.Flush(true);
    }

    // 複用既有 CSV 文字逸出與試算表公式防護。型別化數字保留數值語意，不加文字前綴。
    private static string CsvCell(object? value) => value switch
    {
        null => "",
        double number => double.IsFinite(number) ? number.ToString("R", CultureInfo.InvariantCulture) : "",
        int number => number.ToString(CultureInfo.InvariantCulture),
        long number => number.ToString(CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTimeOffset timestamp => timestamp.ToString("O", CultureInfo.InvariantCulture),
        Guid id => id.ToString("D"),
        string text => ResultFileCodec.Csv(text),
        _ => throw new InvalidOperationException("不支援的報表 CSV 欄位型別。")
    };
}
