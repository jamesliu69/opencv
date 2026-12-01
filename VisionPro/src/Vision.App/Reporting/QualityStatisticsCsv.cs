using System.Globalization;
using System.Text;

namespace VisionPro
{
    internal static partial class QualityStatistics
    {
        internal const int CsvFileCount = 9;

        private const string MeasurementHeader = "RecipeId,RecipeVersion,RecipeHash,ToolId,ToolName,Measurement,Unit";
        private const string HistogramHeader   = MeasurementHeader + ",Lot,CameraId,ToolVersion,PixelFormat,Width,Height,Stride,Nominal,LowerLimit,UpperLimit,InvalidLimits,MetadataComplete";

        /// <summary>將同一次計算的完整報表原子發布至新目錄，避免覆蓋或留下部分報表。</summary>
        internal static void ExportCsv(string directory, Report report)
        {
            ArgumentNullException.ThrowIfNull(report);
            string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            string parent      = Path.GetDirectoryName(destination) ?? throw new ArgumentException("報表目錄不可為磁碟根目錄。");
            Directory.CreateDirectory(parent);

            if(Directory.Exists(destination) || File.Exists(destination))
            {
                throw new IOException("報表匯出目錄已存在，請指定新目錄。");
            }
            string temporary = Path.Combine(parent, ".quality-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporary);

            try
            {
                WriteTable(temporary, "Summary.csv", "TimeZone,Total,OK,NG,Error,Timeout,NotInspected,YieldFraction,CycleSampleCount,CycleMeanMs,CycleMinMs,CycleMaxMs,CycleSampleStdDevMs,UnclassifiedNgParts,UnidentifiedMeasurements", [
                    [
                        report.TimeZoneId, .. CountCells(report.Totals), .. DistributionCells(report.CycleTimeMs),
                        report.UnclassifiedNgParts, report.UnidentifiedMeasurements,
                    ],
                ]);
                WriteTable(temporary, "DailyYield.csv", "Date,Total,OK,NG,Error,Timeout,NotInspected,YieldFraction,CycleSampleCount,CycleMeanMs,CycleMinMs,CycleMaxMs,CycleSampleStdDevMs", report.DailyYield.Select(x => (object?[])[x.Date, .. CountCells(x.Counts), .. DistributionCells(x.CycleTimeMs)]));
                WriteTable(temporary, "NgPareto.csv",   "RecipeId,RecipeVersion,RecipeHash,ToolId,ToolName,NgCount,DefectCount,Fraction,CumulativeFraction",                                report.NgPareto.Select(x => (object?[])[.. ToolCells(x.Tool), x.NgCount, x.DefectCount, x.Fraction, x.CumulativeFraction]));

                WriteTable(temporary, "Measurements.csv", MeasurementHeader + ",SampleCount,Mean,Min,Max,SampleStdDev,ExpectedParts,InvalidParts,MissingParts", report.Measurements.Select(x => (object?[])
                [
                    .. MeasurementCells(x.Key), .. DistributionCells(x.Values),
                    x.ExpectedParts, x.InvalidParts, x.MissingParts,
                ]));

                WriteTable(temporary, "Capability.csv", MeasurementHeader + ",LowerSpecLimit,UpperSpecLimit,MeasurementConditions,SampleCount,SubgroupCount,SubgroupSize,WithinSigma_RbarOverD2,OverallSampleSigma,Cp,Cpk,Pp,Ppk,UnavailableReason,UnassignedSubgroupCount", report.Capabilities.Select(x => (object?[])
                [
                    .. MeasurementCells(x.Key), x.LowerLimit, x.UpperLimit,
                    x.MeasurementConditions, x.SampleCount, x.SubgroupCount, x.SubgroupSize, x.WithinSigma, x.OverallSigma,
                    x.Cp, x.Cpk, x.Pp, x.Ppk, x.UnavailableReason, x.UnassignedSubgroupCount,
                ]));

                WriteTable(temporary, "Subgroups.csv", MeasurementHeader + ",SubgroupId,Start,End,Count,Mean,Range,XbarCenter,XbarLCL,XbarUCL,RCenter,RLCL,RUCL", report.Capabilities.Where(x => x.Chart is not null)
                                                                                                                                                                        .SelectMany(x => x.Chart!.Points.Select(p => (object?[])
                                                                                                                                                                        [
                                                                                                                                                                            .. MeasurementCells(x.Key), p.Id, p.Start, p.End, p.Count, p.Mean, p.Range,
                                                                                                                                                                            x.Chart.XBarCenter, x.Chart.XBarLower, x.Chart.XBarUpper, x.Chart.RangeCenter, x.Chart.RangeLower, x.Chart.RangeUpper,
                                                                                                                                                                        ])));

                WriteTable(temporary, "ProductionTrend.csv", "TimeZone,RecipeId,RecipeVersion,RecipeHash,Granularity,LocalBucketDate,LocalHour,UtcOffsetMinutes,Completed,Total,OK,NG,Error,Timeout,NotInspected,YieldFraction", report.ProductionTrend.Select(x => (object?[])
                [
                    report.TimeZoneId, x.Recipe.RecipeId, x.Recipe.RecipeVersion,
                    x.Recipe.RecipeHash, x.Granularity.ToString(), x.Date, x.Hour, x.OffsetMinutes, x.Completed, .. CountCells(x.Counts),
                ]));

                WriteTable(temporary, "Histogram.csv", "HistogramId," + HistogramHeader + ",ValidSamples,InvalidParts,RequestedBins,BinIndex,Lower,Upper,UpperInclusive,Count", report.Histograms.SelectMany((h, index) => h.Bins.Count == 0
                                                                                                                                                                                                                 ? new object?[][]
                                                                                                                                                                                                                 {
                                                                                                                                                                                                                     [
                                                                                                                                                                                                                         index + 1, .. HistogramCells(h.Key), h.Samples.Count, h.InvalidParts,
                                                                                                                                                                                                                         HistogramBinCount, null, null, null, null, 0,
                                                                                                                                                                                                                     ],
                                                                                                                                                                                                                 }
                                                                                                                                                                                                                 : h.Bins.Select((bin, i) => (object?[])
                                                                                                                                                                                                                 [
                                                                                                                                                                                                                     index                                + 1, .. HistogramCells(h.Key), h.Samples.Count,
                                                                                                                                                                                                                     h.InvalidParts, HistogramBinCount, i + 1, bin.Lower, bin.Upper, bin.UpperInclusive ? 1 : 0, bin.Count,
                                                                                                                                                                                                                 ])));
                WriteTable(temporary, "HistogramSamples.csv", "HistogramId,RequestId,Timestamp,Serial,Value", report.Histograms.SelectMany((h, i) => h.Samples.Select(s => (object?[])[i + 1, s.RequestId, s.Timestamp, s.Serial, s.Value])));
                Directory.Move(temporary, destination);
            }
            finally
            {
                if(Directory.Exists(temporary))
                {
                    Directory.Delete(temporary, recursive: true);
                }
            }
        }

        private static object?[] CountCells(Counts x) => [x.Total, x.OK, x.NG, x.Error, x.Timeout, x.NotInspected, x.Yield];

        private static object?[] DistributionCells(Distribution x) => [x.Count, x.Mean, x.Minimum, x.Maximum, x.SampleStandardDeviation];

        private static object?[] ToolCells(ToolKey x) => [x.Recipe.RecipeId, x.Recipe.RecipeVersion, x.Recipe.RecipeHash, x.ToolId, x.ToolName];

        private static object?[] MeasurementCells(MeasurementKey x) => [.. ToolCells(x.Tool), x.Measurement, x.Unit];

        private static object?[] HistogramCells(HistogramKey x) =>
        [
            .. MeasurementCells(x.Measurement), x.Lot, x.CameraId,
            x.ToolVersion, x.PixelFormat, x.Width, x.Height, x.Stride, x.Nominal, x.LowerLimit, x.UpperLimit,
            x.InvalidLimits ? 1 : 0, x.MetadataComplete ? 1 : 0,
        ];

        private static void WriteTable(string directory, string name, string header, IEnumerable<object?[]> rows)
        {
            using var stream = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);

            using(var writer = new StreamWriter(stream, new UTF8Encoding(false, true), leaveOpen: true) { NewLine = "\r\n" })
            {
                writer.WriteLine(header);

                foreach(var row in rows)
                    writer.WriteLine(string.Join(',', row.Select(CsvCell)));
            }
            stream.Flush(true);
        }

        // 複用既有 CSV 文字逸出與試算表公式防護。型別化數字保留數值語意，不加文字前綴。
        private static string CsvCell(object? value) => value switch
                                                        {
                                                            null                     => "",
                                                            double number            => double.IsFinite(number) ? number.ToString("R", CultureInfo.InvariantCulture) : "",
                                                            int number               => number.ToString(CultureInfo.InvariantCulture),
                                                            long number              => number.ToString(CultureInfo.InvariantCulture),
                                                            DateOnly date            => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                                                            DateTimeOffset timestamp => timestamp.ToString("O", CultureInfo.InvariantCulture),
                                                            Guid id                  => id.ToString("D"),
                                                            string text              => ResultFileCodec.Csv(text),
                                                            var _                    => throw new InvalidOperationException("不支援的報表 CSV 欄位型別。"),
                                                        };
    }
}
