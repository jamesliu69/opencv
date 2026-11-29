using System.Text.Json;
using System.Text.Json.Serialization;

namespace VisionPro;

internal enum ToolKind { Bright, Dark, GoldenDifference, ImageQuality, QrCode, TemplateLocation, Caliper }
internal enum AlignmentMode { Fixed, Translation }
internal enum Morphology { None, Open, Close }
internal enum InspectionStatus { OK, NG, ERROR, TIMEOUT, NOT_INSPECTED }
internal enum RuntimeState { Idle, Initializing, Ready, Running, Paused, Stopping, Faulted, Recovering }

internal sealed record Roi(int X, int Y, int Width, int Height)
{
    internal bool Fits(int width, int height) =>
        X >= 0 && Y >= 0 && Width > 0 && Height > 0 &&
        (long)X + Width <= width && (long)Y + Height <= height;
}

/// <summary>保存工具參數、相容的首個檢區及選擇性的完整有序 ROI 清單。</summary>
internal sealed record InspectionTool(Guid Id, string Name, ToolKind Kind, bool Enabled,
    Roi? Region, int Threshold, int MinArea, int MinCount, int MaxCount, int MaxItemArea,
    AlignmentMode Alignment, Morphology Morphology, int KernelSize)
{
    /// <summary>非 null 時為完整有序 ROI 清單，且首項必須與 Region 相同。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Roi>? Regions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public QualityLimits? Quality { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public QrLimits? Qr { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TemplateLimits? Template { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CaliperLimits? Caliper { get; init; }
}

internal sealed record QualityLimits(int BitDepth, double MinMean, double MaxMean,
    double MinStdDev, double MinLaplacianVariance);
internal sealed record QrLimits(int MinDecoded, int MaxDecoded, string ExpectedText);
internal sealed record TemplateLimits(Roi ReferenceRegion, double MinimumScore, double MinimumPeakGap);
internal sealed record CaliperLimits(CaliperAxis Axis, EdgePolarity FirstPolarity, double MinimumGradient,
    bool MeasurePair, double MinimumPx, double MaximumPx);
internal sealed record ImageMeasurement(string Name, double Value, string Unit);
internal sealed record CodeCorner(float X, float Y);
internal sealed record CodeObservation(string? Text, CodeCorner[] Corners);

/// <summary>保存配方識別、工具設定及可選的正式校正版本參照。</summary>
internal sealed record Recipe(Guid Id, int Version, string Product, string PartNumber, InspectionTool[] Tools)
{
    /// <summary>指定此配方執行時要求使用的不可變校正識別碼與版本。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CalibrationReference? CalibrationReference { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CreatedBy { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? CreatedAt { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModifiedBy { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ModifiedAt { get; init; }
}

/// <summary>識別正式配方所綁定的校正版本。</summary>
internal sealed record CalibrationReference(Guid Id, int Version);

/// <summary>攜帶已發布配方的校正版本快照，供檢測路徑重複驗證適用性。</summary>
internal sealed record PublishedRecipe(Recipe Recipe, string Hash, byte[]? GoldenSample)
{
    internal bool IsPublished { get; init; }
    /// <summary>解析後與配方參照一致的校正版本；未綁定時為 null。</summary>
    internal CalibrationVersion? Calibration { get; init; }
}
internal sealed record RecipeSummary(Guid Id, int Version, string Product, string PartNumber);

internal sealed record Finding(int X, int Y, int Width, int Height, int Area);
internal sealed record NativeToolResult(bool Passed, string Note, Finding[] Findings, Bitmap? Overlay)
{
    /// <summary>多 ROI 任一區域執行失敗時覆寫工具狀態為 ERROR。</summary>
    public InspectionStatus? StatusOverride { get; init; }
    public ImageMeasurement[]? Measurements { get; init; }
    public CodeObservation[]? Codes { get; init; }
}
internal sealed record ToolResult(Guid ToolId, string Name, InspectionStatus Status,
    double ElapsedMs, string Detail, Finding[] Findings)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImageMeasurement[]? Measurements { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CodeObservation[]? Codes { get; init; }
}

internal sealed record InspectionRecord(Guid RequestId, string Serial, string Lot, DateTimeOffset Timestamp,
    Guid RecipeId, int RecipeVersion, string RecipeHash, string Source, string SourceHash,
    InspectionStatus Status, double ElapsedMs, string Detail, ToolResult[] Tools)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Actor { get; init; }
    public string? CameraId { get; init; }
    public Guid? TriggerId { get; init; }
    public FrameMetadata? Frame { get; init; }
}

internal sealed record InspectionOutput(InspectionRecord Record, Bitmap? Overlay) : IDisposable
{
    public void Dispose() => Overlay?.Dispose();
}

internal static class VisionJson
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
}
