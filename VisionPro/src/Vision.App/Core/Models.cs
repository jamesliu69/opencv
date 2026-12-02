using System.Text.Json;
using System.Text.Json.Serialization;

namespace VisionPro
{
    internal enum ToolKind
    {
        Bright,
        Dark,
        GoldenDifference,
        ImageQuality,
        QrCode,
        TemplateLocation,
        Caliper,
        BlobAnalysis,
        LineFit,
        CircleFit,
        EllipseFit,
        ColorDifference,
        Preprocess,
        AiClassification,
        AiObjectDetection,
        AiSegmentation,
        Barcode,
        OcrText,
        AiAnomalyDetection,
        FeatureLocation,
        RingMeasurement,
        EdgePairMeasurement,
        ContourArea,
        Registration,
    }

    internal enum AlignmentMode
    {
        Fixed,
        Translation,
    }

    internal enum Morphology
    {
        None,
        Open,
        Close,
    }

    internal enum InspectionStatus
    {
        OK,
        NG,
        ERROR,
        TIMEOUT,
        NOT_INSPECTED,
    }

    internal enum RuntimeState
    {
        Idle,
        Initializing,
        Ready,
        Running,
        Paused,
        Stopping,
        Faulted,
        Recovering,
    }

    internal sealed record Roi(int X, int Y, int Width, int Height)
    {
        internal bool Fits(int width, int height) => X >= 0 && Y >= 0 && Width > 0 && Height > 0 && (long)X + Width <= width && (long)Y + Height <= height;
    }

    /// <summary>保存工具參數、相容的首個檢區及選擇性的完整有序 ROI 清單。</summary>
    internal sealed record InspectionTool(Guid Id, string Name, ToolKind Kind, bool Enabled, Roi? Region, int Threshold, int MinArea, int MinCount, int MaxCount, int MaxItemArea, AlignmentMode Alignment, Morphology Morphology, int KernelSize)
    {
        /// <summary>獨立逐區判定的 2–64 個矩形 ROI；首項與 Region 相同，不得與 Shapes 聯集遮罩並用。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<Roi>? Regions { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public QualityLimits? Quality { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public QrLimits? Qr { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TemplateLimits? Template { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CaliperLimits? Caliper { get;               init; }
        public bool                   UseFixture    { get; init; }
        public AdvancedLimits?        Advanced      { get; init; }
        public PreprocessingSettings? Preprocessing { get; init; }
        /// <summary>量測前依序套用的局部工具影像設定，輸出只供此工具使用。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PreprocessingSettings[]? PreprocessingSteps { get; init; }
        /// <summary>在搜尋區內以符合候選條件的物件外框建立量測 ROI。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool AutomaticRoi { get;                   init; }
        public AiInspectionLimits?    Ai           { get; init; }
        public BarcodeLimits?         Barcode      { get; init; }
        public OcrInspectionLimits?   Ocr          { get; init; }
        public RoiShape[]?            Shapes       { get; init; }
        public FeatureLocationLimits? Feature      { get; init; }
        public CompositeSettings?     Composite    { get; init; }
        public PositionAcceptance?    Position     { get; init; }
        public RegistrationLimits?    Registration { get; init; }
        public FlowNode?              Flow         { get; init; }
    }

    internal enum FlowCondition
    {
        Always,
        OnOk,
        OnNg,
    }

    internal sealed record FlowNode(Guid[] Dependencies, Guid? ImageInput, Guid? FixtureInput, FlowCondition Condition, Guid? ConditionInput, string Group);

    internal sealed record FeatureLocationLimits(Roi ReferenceRegion, FeatureDetectorKind Detector, FeatureMatcherKind Matcher, int MaximumFeatures, double RatioThreshold, int MinimumInliers, double MinimumInlierRatio, double MaximumReprojectionError);

    internal sealed record PositionAcceptance(double           NominalX, double NominalY,       double ToleranceX,         double ToleranceY);
    internal sealed record RegistrationLimits(RegistrationMode Mode,     int    MaximumShiftPx, double MinimumCorrelation, double MinimumPeakGap, double MinimumPhaseResponse, double AcceptedMaximumShift);

    internal sealed record PreprocessingSettings(PreprocessingKind Kind, double Parameter1, double Parameter2, int Kernel)
    {
        public bool ApplyToGolden { get; init; }
    }

    internal sealed record AiInspectionLimits(Guid ModelId, int ModelVersion, string ManifestSha256, int AcceptedClass, double MinimumConfidence)
    {
        public AiCountLimits?    Count               { get; init; }
        public AiCoverageLimits? Coverage            { get; init; }
        public double?           MaximumAnomalyScore { get; init; }
    }

    internal sealed record AiCountLimits(int       Minimum,    int    Maximum, double NmsThreshold);
    internal sealed record AiCoverageLimits(double Minimum,    double Maximum);
    internal sealed record AiObjectObservation(int ClassIndex, string Label, double Confidence, float X, float Y, float Width, float Height);

    internal enum CodeMatchMode
    {
        Any,
        Literal,
        Serial,
        Lot,
    }

    internal sealed record BarcodeLimits(IndustrialCodeKind  Kind,     CodeMatchMode Match,      string       ExpectedText);
    internal sealed record OcrInspectionLimits(string        Language, string        DataSha256, string       ManifestSha256, OcrLayout Layout, string ExpectedText, double MinimumConfidence, bool ExactText);
    internal sealed record DecodedBarcode(IndustrialCodeKind Kind,     string        Text,       CodeCorner[] Points);

    internal sealed record QualityLimits(int BitDepth,   double MinMean,    double MaxMean, double MinStdDev, double MinLaplacianVariance);
    internal sealed record QrLimits(int      MinDecoded, int    MaxDecoded, string ExpectedText);

    internal sealed record TemplateLimits(Roi ReferenceRegion, double MinimumScore, double MinimumPeakGap)
    {
        public bool EstablishFixture { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PatternSearchLimits? Pattern { get; init; }
    }

    internal sealed record PatternSearchLimits(double MinimumAngle, double MaximumAngle, double AngleStep, double MinimumScale, double MaximumScale, double ScaleStep, double AcceptedMinimumAngle, double AcceptedMaximumAngle, double AcceptedMinimumScale, double AcceptedMaximumScale)
    {
        internal bool IsTranslationOnly { get => MinimumAngle == 0 && MaximumAngle == 0 && MinimumScale == 1 && MaximumScale == 1; }
    }

    internal sealed record CaliperLimits(CaliperAxis Axis, EdgePolarity FirstPolarity, double MinimumGradient, bool MeasurePair, double MinimumPx, double MaximumPx)
    {
        public WorldLengthLimits? World { get; init; }
    }

    internal sealed record WorldLengthLimits(double Nominal, double Minimum, double Maximum);

    internal sealed record ImageMeasurement(string Name, double Value, string Unit)
    {
        public double?           LowerLimit { get; init; }
        public double?           UpperLimit { get; init; }
        public double?           Nominal    { get; init; }
        public InspectionStatus? Result     { get; init; }
    }

    internal sealed record CodeCorner(float        X,    float        Y);
    internal sealed record CodeObservation(string? Text, CodeCorner[] Corners);

    internal sealed record AcquisitionRequirement(string? CameraId, int Width, int Height, FramePixelFormat PixelFormat);

    // Manual setup declaration, not a command to hardware or a measurement of illumination.
    internal sealed record ManualLighting(string Name, string SetupNotes);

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
        public DateTimeOffset? ModifiedAt { get;                  init; }
        public string?                   PublishedBy       { get; init; }
        public DateTimeOffset?           PublishedAt       { get; init; }
        public CalibrationVersion?       Calibration       { get; init; }
        public PlanarCalibrationVersion? PlanarCalibration { get; init; }
        public AcquisitionRequirement?   Acquisition       { get; init; }
        public ManualLighting?           Lighting          { get; init; }
        public int?                      FlowParallelism   { get; init; }
    }

    /// <summary>識別正式配方所綁定的校正版本。</summary>
    internal sealed record CalibrationReference(Guid Id, int Version);

    /// <summary>攜帶已發布配方的校正版本快照，供檢測路徑重複驗證適用性。</summary>
    internal sealed record PublishedRecipe(Recipe Recipe, string Hash, byte[]? GoldenSample)
    {
        internal bool                IsPublished { get; init; }
        /// <summary>解析後與配方參照一致的校正版本；未綁定時為 null。</summary>
        internal CalibrationVersion? Calibration { get; init; }
    }

    internal sealed record RecipeSummary(Guid Id, int Version, string Product, string PartNumber);

    internal sealed record Finding(int X, int Y, int Width, int Height, int Area);

    /// <summary>定義正式檢測紀錄可使用的封閉錯誤代碼與狀態對應。</summary>
    internal static class InspectionErrorCodes
    {
        /// <summary>表示檢測超過設定時限。</summary>
        internal const string Timeout = "TIMEOUT";
        /// <summary>表示呼叫端取消檢測。</summary>
        internal const string Cancelled = "CANCELLED";
        /// <summary>表示工具步驟擲回例外或回報失敗結果。</summary>
        internal const string ToolError = "TOOL_ERROR";
        /// <summary>表示影像來源或取像流程失敗。</summary>
        internal const string AcquisitionError = "ACQUISITION_ERROR";
        /// <summary>表示工具執行前的配方、校正或準備流程失敗。</summary>
        internal const string RecipeError = "RECIPE_ERROR";
        /// <summary>表示磁碟空間不足使檢測失敗或降級。</summary>
        internal const string DiskSpace = "DISK_SPACE";
        /// <summary>表示未能歸入其他分類的非預期例外。</summary>
        internal const string InternalError = "INTERNAL_ERROR";

        /// <summary>確認代碼屬於正式結果格式允許的固定集合。</summary>
        internal static bool IsDefined(string code) => code is Timeout or Cancelled or ToolError or AcquisitionError or RecipeError or DiskSpace or InternalError;

        /// <summary>確認錯誤代碼對應的檢測狀態符合結果格式定義。</summary>
        internal static bool MatchesStatus(string code, InspectionStatus status) => code switch
        {
            Timeout   => status == InspectionStatus.TIMEOUT,
            Cancelled => status == InspectionStatus.NOT_INSPECTED,
            ToolError or AcquisitionError or RecipeError or DiskSpace or InternalError => status == InspectionStatus.ERROR,
            _         => false,
        };
    }

    /// <summary>保存原生工具執行結果及工具層錯誤分類。</summary>
    internal sealed record NativeToolResult(bool Passed, string Note, Finding[] Findings, Bitmap? Overlay)
    {
        /// <summary>多 ROI 任一區域執行失敗時覆寫工具狀態為 ERROR。</summary>
        public InspectionStatus?      StatusOverride { get; init; }
        /// <summary>工具層將執行錯誤分類後提供的固定代碼；正常結果為 null。</summary>
        public string?                ErrorCode      { get; init; }
        public ImageMeasurement[]?    Measurements   { get; init; }
        public CodeObservation[]?     Codes          { get; init; }
        public Point?                 FixtureOffset  { get; init; }
        public AiObjectObservation[]? AiObjects      { get; init; }
        public DecodedBarcode[]?      Barcodes       { get; init; }
        public OcrObservation?        Ocr            { get; init; }
    }

    /// <summary>保存單一工具的判定、量測、診斷文字與選擇性錯誤代碼。</summary>
    internal sealed record ToolResult(Guid ToolId, string Name, InspectionStatus Status, double ElapsedMs, string Detail, Finding[] Findings)
    {
        /// <summary>工具錯誤分類；正常判定及未執行工具為 null。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string?                ErrorCode     { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ImageMeasurement[]? Measurements { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CodeObservation[]? Codes { get;           init; }
        public string?                ToolVersion { get; init; }
        public AiObjectObservation[]? AiObjects   { get; init; }
        public DecodedBarcode[]?      Barcodes    { get; init; }
        public OcrObservation?        Ocr         { get; init; }
    }

    /// <summary>保存工件檢測判定、來源追溯資料、工具結果與選擇性錯誤代碼。</summary>
    internal sealed record InspectionRecord(Guid RequestId, string Serial, string Lot, DateTimeOffset Timestamp, Guid RecipeId, int RecipeVersion, string RecipeHash, string Source, string SourceHash, InspectionStatus Status, double ElapsedMs, string Detail, ToolResult[] Tools)
    {
        /// <summary>首個帶代碼工具的錯誤代碼，或外層失敗分類；正常結果為 null。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ErrorCode { get; init; }
        /// <summary>識別實際保存疊圖的來源工具；舊紀錄缺值時由檢視端保留原有定位方式。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Guid? OverlayToolId { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Actor { get;            init; }
        public string?        CameraId  { get; init; }
        public Guid?          TriggerId { get; init; }
        public FrameMetadata? Frame     { get; init; }
    }

    internal sealed record InspectionOutput(InspectionRecord Record, Bitmap? Overlay) : IDisposable
    {
        internal VisionImage?     DisplayImage     { get; init; }
        internal bool             DisplayProcessed { get; init; }
        internal PlanarImagePlane DisplayPlane     { get; init; }

        public void Dispose()
        {
            try
            {
                Overlay?.Dispose();
            }
            finally
            {
                DisplayImage?.Dispose();
            }
        }
    }

    internal static class VisionJson
    {
        internal static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false, Converters = { new JsonStringEnumConverter(allowIntegerValues: false) } };
    }
}
