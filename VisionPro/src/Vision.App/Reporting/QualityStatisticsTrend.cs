using System.Globalization;

namespace VisionPro
{
    internal static partial class QualityStatistics
    {
        internal const int HistogramBinCount = 10;

        private static string OffsetText(int minutes) => $"{(minutes < 0 ? "-" : "+")}{Math.Abs(minutes) / 60:00}:{Math.Abs(minutes) % 60:00}";

        // Equal-width bins over observed [min,max], left closed/right open except
        // the final bin. Constants use one point bin. Coalesce edges that cannot be
        // distinguished at double precision; no fake width or overflow.
        internal static IReadOnlyList<HistogramBin> BinSamples(IReadOnlyList<SpcSample> samples, CancellationToken token = default(CancellationToken))
        {
            if(samples.Count == 0)
            {
                return [];
            }
            double min = double.PositiveInfinity, max = double.NegativeInfinity;

            foreach(SpcSample sample in samples)
            {
                token.ThrowIfCancellationRequested();

                if(!double.IsFinite(sample.Value))
                {
                    throw new InvalidDataException("Histogram 樣本含非有限值。");
                }
                min = Math.Min(min, sample.Value);
                max = Math.Max(max, sample.Value);
            }

            if(min == max)
            {
                return [new HistogramBin(min, max, true, samples.Count)];
            }
            List<double> edges = new() { min };

            for(int i = 1; i < HistogramBinCount; i++)
            {
                double fraction = (double)i / HistogramBinCount;
                double edge     = min < 0 && max > 0 ? min * (1 - fraction) + max * fraction : min + (max - min) * fraction;

                if(edge > edges[^1] && edge < max)
                {
                    edges.Add(edge);
                }
            }
            edges.Add(max);
            long[] counts = new long[edges.Count - 1];

            foreach(SpcSample sample in samples)
            {
                token.ThrowIfCancellationRequested();
                int index = edges.BinarySearch(sample.Value);
                index = index < 0 ? ~index - 1 : Math.Min(index, counts.Length - 1);
                counts[index]++;
            }
            return counts.Select((count, i) => new HistogramBin(edges[i], edges[i + 1], i == counts.Length - 1, count)).ToArray();
        }

        internal enum PeriodGranularity
        {
            Hour,
            Day,
            Week,
            Month,
        }

        // Calendar buckets are local dates; hourly buckets also retain UTC offset
        // so the repeated hour at a DST fall-back is never merged.
        internal sealed record ProductionPeriod(RecipeKey Recipe, PeriodGranularity Granularity, DateOnly Date, int? Hour, int? OffsetMinutes, Counts Counts)
        {
            internal long Completed { get => Counts.OK + Counts.NG; }

            internal string Label { get => Granularity == PeriodGranularity.Hour ? $"{Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} {Hour:00}:00 {OffsetText(OffsetMinutes!.Value)}" : Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
        }

        private sealed class ProductionAccumulator(TimeZoneInfo zone)
        {
            private readonly Dictionary<(RecipeKey Recipe, PeriodGranularity Grain, DateOnly Date, int? Hour, int? Offset), long[]> _buckets = new();

            internal void Add(RecipeKey recipe, DateTimeOffset timestamp, InspectionStatus status)
            {
                DateTimeOffset local           = TimeZoneInfo.ConvertTime(timestamp, zone);
                DateOnly       day             = DateOnly.FromDateTime(local.DateTime);
                int            daysSinceMonday = ((int)day.DayOfWeek + 6) % 7;
                AddBucket((recipe, PeriodGranularity.Hour, day, local.Hour, (int)local.Offset.TotalMinutes));
                AddBucket((recipe, PeriodGranularity.Day, day, null, null));
                AddBucket((recipe, PeriodGranularity.Week, day.AddDays(-daysSinceMonday), null, null));
                AddBucket((recipe, PeriodGranularity.Month, new DateOnly(day.Year, day.Month, 1), null, null));

                void AddBucket((RecipeKey Recipe, PeriodGranularity Grain, DateOnly Date, int? Hour, int? Offset) key)
                {
                    if(!_buckets.TryGetValue(key, out long[]? counts))
                    {
                        _buckets.Add(key, counts = new long[Enum.GetValues<InspectionStatus>().Length]);
                    }
                    counts[(int)status]++;
                }
            }

            internal IReadOnlyList<ProductionPeriod> Build(CancellationToken token)
            {
                List<ProductionPeriod> result = new(_buckets.Count);

                foreach(((RecipeKey Recipe, PeriodGranularity Grain, DateOnly Date, int? Hour, int? Offset) key, long[] counts) in _buckets.OrderBy(x => x.Key.Recipe.RecipeId).ThenBy(x => x.Key.Recipe.RecipeVersion).ThenBy(x => x.Key.Recipe.RecipeHash, StringComparer.Ordinal).ThenBy(x => x.Key.Grain).ThenBy(x => x.Key.Date).ThenBy(x => x.Key.Hour).ThenByDescending(x => x.Key.Offset))
                {
                    token.ThrowIfCancellationRequested();
                    result.Add(new ProductionPeriod(key.Recipe, key.Grain, key.Date, key.Hour, key.Offset, ToCounts(counts)));
                }
                return result.AsReadOnly();
            }
        }

        // Recipe hash includes recipe/calibration/ROI/preprocessing configuration.
        // In addition separate every persisted measurement condition available:
        // camera, lot, tool implementation, frame format/geometry and recorded limits.
        // Missing metadata is explicitly marked; descriptive bins are not SPC proof.
        internal sealed record HistogramKey(MeasurementKey Measurement, string Lot, string? CameraId, string? ToolVersion, string? PixelFormat, int? Width, int? Height, int? Stride, double? Nominal, double? LowerLimit, double? UpperLimit, bool InvalidLimits)
        {
            internal bool MetadataComplete { get => !string.IsNullOrWhiteSpace(CameraId) && !string.IsNullOrWhiteSpace(ToolVersion) && !string.IsNullOrWhiteSpace(Lot) && PixelFormat is not null && Width > 0 && Height > 0 && Stride > 0 && !InvalidLimits; }
        }

        internal sealed record HistogramBin(double Lower, double Upper, bool UpperInclusive, long Count);

        internal sealed record Histogram(HistogramKey Key, IReadOnlyList<SpcSample> Samples, long InvalidParts, IReadOnlyList<HistogramBin> Bins);

        private sealed class HistogramAccumulator
        {
            private readonly Dictionary<HistogramKey, Group> _groups = new();

            internal void Add(MeasurementKey key, InspectionRecord record, List<(ImageMeasurement Value, string? ToolVersion)> values, SpcSample? sample)
            {
                // One measurement per independent request. Duplicates are invalid
                // even when their condition metadata differs.
                foreach(HistogramKey groupKey in values.Select(value => KeyFor(key, record, value.Value, value.ToolVersion)).Distinct())
                {
                    if(!_groups.TryGetValue(groupKey, out Group? group))
                    {
                        _groups.Add(groupKey, group = new Group());
                    }

                    if(sample is null || groupKey.InvalidLimits)
                    {
                        group.InvalidParts++;
                    }
                    else
                    {
                        group.Samples.Add(sample);
                    }
                }
            }

            private static HistogramKey KeyFor(MeasurementKey key, InspectionRecord record, ImageMeasurement value, string? toolVersion)
            {
                bool invalid = (value.Nominal.HasValue && !double.IsFinite(value.Nominal.Value)) || (value.LowerLimit.HasValue && !double.IsFinite(value.LowerLimit.Value)) || (value.UpperLimit.HasValue && !double.IsFinite(value.UpperLimit.Value)) || (value.LowerLimit.HasValue && value.UpperLimit.HasValue && value.LowerLimit > value.UpperLimit);
                return new HistogramKey(key, record.Lot, record.CameraId, toolVersion, record.Frame?.PixelFormat.ToString(), record.Frame?.Width, record.Frame?.Height, record.Frame?.Stride, ValidNumber(value.Nominal), ValidNumber(value.LowerLimit), ValidNumber(value.UpperLimit), invalid);
            }

            private static double? ValidNumber(double? value) => value is double number && double.IsFinite(number) ? number : null;

            internal IReadOnlyList<Histogram> Build(CancellationToken token)
            {
                List<Histogram> result = new(_groups.Count);

                foreach((HistogramKey key, Group group) in _groups.OrderBy(x => x.Key.Measurement.Tool.Recipe.RecipeId).ThenBy(x => x.Key.Measurement.Tool.Recipe.RecipeVersion).ThenBy(x => x.Key.Measurement.Tool.Recipe.RecipeHash, StringComparer.Ordinal).ThenBy(x => x.Key.Measurement.Tool.ToolId).ThenBy(x => x.Key.Measurement.Tool.ToolName, StringComparer.Ordinal).ThenBy(x => x.Key.Measurement.Measurement, StringComparer.Ordinal).ThenBy(x => x.Key.Measurement.Unit, StringComparer.Ordinal).ThenBy(x => x.Key.Lot, StringComparer.Ordinal).ThenBy(x => x.Key.CameraId, StringComparer.Ordinal).ThenBy(x => x.Key.ToolVersion, StringComparer.Ordinal).ThenBy(x => x.Key.PixelFormat, StringComparer.Ordinal).ThenBy(x => x.Key.Width).ThenBy(x => x.Key.Height).ThenBy(x => x.Key.Stride).ThenBy(x => x.Key.Nominal).ThenBy(x => x.Key.LowerLimit).ThenBy(x => x.Key.UpperLimit).ThenBy(x => x.Key.InvalidLimits))
                {
                    token.ThrowIfCancellationRequested();
                    result.Add(new Histogram(key, group.Samples.AsReadOnly(), group.InvalidParts, BinSamples(group.Samples, token)));
                }
                return result.AsReadOnly();
            }

            private sealed class Group
            {
                internal readonly List<SpcSample> Samples = [];
                internal          long            InvalidParts;
            }
        }
    }
}
