using System.Text.Json;
using System.Text.Json.Serialization;

namespace VisionPro;

internal enum ToolKind { Bright, Dark, GoldenDifference }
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

internal sealed record InspectionTool(Guid Id, string Name, ToolKind Kind, bool Enabled,
    Roi? Region, int Threshold, int MinArea, int MinCount, int MaxCount, int MaxItemArea,
    AlignmentMode Alignment, Morphology Morphology, int KernelSize);

internal sealed record Recipe(Guid Id, int Version, string Product, string PartNumber, InspectionTool[] Tools);

internal sealed record PublishedRecipe(Recipe Recipe, string Hash, byte[]? GoldenSample)
{
    internal bool IsPublished { get; init; }
}

internal sealed record Finding(int X, int Y, int Width, int Height, int Area);
internal sealed record NativeToolResult(bool Passed, string Note, Finding[] Findings, Bitmap? Overlay);
internal sealed record ToolResult(Guid ToolId, string Name, InspectionStatus Status,
    double ElapsedMs, string Detail, Finding[] Findings);

internal sealed record InspectionRecord(Guid RequestId, string Serial, string Lot, DateTimeOffset Timestamp,
    Guid RecipeId, int RecipeVersion, string RecipeHash, string Source, string SourceHash,
    InspectionStatus Status, double ElapsedMs, string Detail, ToolResult[] Tools);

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
