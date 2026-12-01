using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro;

/// <summary>定義配方 XML 的固定欄位順序、版本及 UTF-8 標準化格式。</summary>
internal static class RecipeXml
{
    internal const long MaxDocumentBytes = 240L * 1024 * 1024;
    private const int SchemaVersion = 1;
    /// <summary>包含多 ROI 工具清單時使用的 Recipe payload schema 版本。</summary>
    private const int MultiRoiSchemaVersion = 2;
    /// <summary>保存工具前處理序列、自動 ROI 或候選面積上限時使用的版本。</summary>
    private const int ToolPipelineSchemaVersion = 3;

    /// <summary>選擇能完整保存工具設定的最低版本並建立配方 payload。</summary>
    internal static XElement CreatePayload(Recipe recipe, byte[]? golden)
    {
        int schemaVersion = recipe.Tools.Any(HasToolPipeline) ? ToolPipelineSchemaVersion :
            recipe.Tools.Any(tool => tool.Regions is { Count: > 1 }) ? MultiRoiSchemaVersion : SchemaVersion;
        return new XElement("Payload", new XAttribute("schemaVersion", schemaVersion),
            new XElement("Recipe",
                new XElement("Id", recipe.Id),
                new XElement("Version", recipe.Version),
                new XElement("Product", recipe.Product),
                new XElement("PartNumber", recipe.PartNumber),
                recipe.CalibrationReference is not { } calibration ? null :
                    new XElement("Calibration", new XAttribute("id", calibration.Id), new XAttribute("version", calibration.Version),
                        recipe.Calibration is null ? null : CalibrationRepository.Payload(recipe.Calibration)),
                recipe.CreatedBy is null ? null : new XElement("CreatedBy", recipe.CreatedBy),
                recipe.CreatedAt is null ? null : new XElement("CreatedAt", XmlConvert.ToString(recipe.CreatedAt.Value)),
                recipe.ModifiedBy is null ? null : new XElement("ModifiedBy", recipe.ModifiedBy),
                recipe.ModifiedAt is null ? null : new XElement("ModifiedAt", XmlConvert.ToString(recipe.ModifiedAt.Value)),
                recipe.PublishedBy is null ? null : new XElement("PublishedBy", recipe.PublishedBy),
                recipe.PublishedAt is null ? null : new XElement("PublishedAt", XmlConvert.ToString(recipe.PublishedAt.Value)),
                recipe.CalibrationReference is not null || recipe.Calibration is null ? null :
                    new XElement("Calibration", CalibrationRepository.Payload(recipe.Calibration)),
                recipe.PlanarCalibration is null ? null : new XElement("PlanarCalibration",
                    PlanarCalibrationRepository.Payload(recipe.PlanarCalibration)),
                recipe.Acquisition is not { } acquisition ? null : new XElement("Acquisition",
                    acquisition.CameraId is null ? null : new XElement("CameraId", acquisition.CameraId),
                    new XElement("Width", acquisition.Width), new XElement("Height", acquisition.Height),
                    new XElement("PixelFormat", acquisition.PixelFormat)),
                recipe.Lighting is not { } lighting ? null : new XElement("Lighting",
                    new XElement("Name", lighting.Name), new XElement("SetupNotes", lighting.SetupNotes)),
                recipe.FlowParallelism is { } parallelism ? new XElement("FlowParallelism", parallelism) : null,
                new XElement("Tools", recipe.Tools.Select(WriteTool))),
            golden is null ? null : new XElement("GoldenSample", Convert.ToBase64String(golden)));
    }

    private static XElement WriteRoi(string name, Roi roi) =>
        new(name, new XElement("X", roi.X), new XElement("Y", roi.Y),
            new XElement("Width", roi.Width), new XElement("Height", roi.Height));

    /// <summary>依 ROI 數量及前處理模式寫出工具參數。</summary>
    private static XElement WriteTool(InspectionTool tool) =>
        new XElement("Tool",
            new XElement("Id", tool.Id),
            new XElement("Name", tool.Name),
            new XElement("Kind", tool.Kind),
            new XElement("Enabled", tool.Enabled),
            tool.Regions is { Count: > 1 } regions
                ? new XElement("Regions", regions.Select(region => WriteRoi("Region", region)))
                : tool.Region is null ? null : WriteRoi("Region", tool.Region),
            tool.Shapes is null ? null : new XElement("Shapes", tool.Shapes.Select(WriteShape)),
            new XElement("Threshold", tool.Threshold),
            new XElement("MinArea", tool.MinArea),
            new XElement("MinCount", tool.MinCount),
            new XElement("MaxCount", tool.MaxCount),
            new XElement("MaxItemArea", tool.MaxItemArea),
            new XElement("Alignment", tool.Alignment),
            new XElement("Morphology", tool.Morphology),
            new XElement("KernelSize", tool.KernelSize),
            tool.UseFixture ? new XElement("UseFixture", true) : null,
            tool.AutomaticRoi ? new XElement("AutomaticRoi", true) : null,
            tool.Quality is not { } q ? null : new XElement("Quality",
                new XElement("BitDepth", q.BitDepth), new XElement("MinMean", q.MinMean),
                new XElement("MaxMean", q.MaxMean), new XElement("MinStdDev", q.MinStdDev),
                new XElement("MinLaplacianVariance", q.MinLaplacianVariance)),
            tool.Qr is not { } qr ? null : new XElement("Qr",
                new XElement("MinDecoded", qr.MinDecoded), new XElement("MaxDecoded", qr.MaxDecoded),
                new XElement("ExpectedText", qr.ExpectedText)),
            tool.Template is not { } t ? null : new XElement("Template",
                WriteRoi("ReferenceRegion", t.ReferenceRegion), new XElement("MinimumScore", t.MinimumScore),
                new XElement("MinimumPeakGap", t.MinimumPeakGap),
                t.EstablishFixture ? new XElement("EstablishFixture", true) : null,
                t.Pattern is not { } pose ? null : new XElement("Pattern",
                    new XElement("MinimumAngle", pose.MinimumAngle), new XElement("MaximumAngle", pose.MaximumAngle),
                    new XElement("AngleStep", pose.AngleStep), new XElement("MinimumScale", pose.MinimumScale),
                    new XElement("MaximumScale", pose.MaximumScale), new XElement("ScaleStep", pose.ScaleStep),
                    new XElement("AcceptedMinimumAngle", pose.AcceptedMinimumAngle),
                    new XElement("AcceptedMaximumAngle", pose.AcceptedMaximumAngle),
                    new XElement("AcceptedMinimumScale", pose.AcceptedMinimumScale),
                    new XElement("AcceptedMaximumScale", pose.AcceptedMaximumScale))),
            tool.Caliper is not { } c ? null : new XElement("Caliper",
                new XElement("Axis", c.Axis), new XElement("FirstPolarity", c.FirstPolarity),
                new XElement("MinimumGradient", c.MinimumGradient), new XElement("MeasurePair", c.MeasurePair),
                new XElement("MinimumPx", c.MinimumPx), new XElement("MaximumPx", c.MaximumPx),
                c.World is not { } world ? null : new XElement("World",
                    new XElement("Nominal", world.Nominal), new XElement("Minimum", world.Minimum),
                    new XElement("Maximum", world.Maximum))),
            tool.Advanced is not { } a ? null : new XElement("Advanced",
                new XElement("Metric", a.Metric), new XElement("Dark", a.Dark),
                new XElement("Nominal", a.Nominal), new XElement("Minimum", a.Minimum), new XElement("Maximum", a.Maximum),
                a.CandidateMaximumArea is { } maxArea ? new XElement("CandidateMaximumArea", maxArea) : null),
            tool.Preprocessing is not { } p ? null : WritePreprocessing("Preprocessing", p),
            tool.PreprocessingSteps is not { } steps ? null :
                new XElement("PreprocessingSteps", steps.Select(step => WritePreprocessing("Step", step))),
            tool.Ai is not { } ai ? null : new XElement("Ai",
                new XElement("ModelId", ai.ModelId), new XElement("ModelVersion", ai.ModelVersion),
                new XElement("ManifestSha256", ai.ManifestSha256), new XElement("AcceptedClass", ai.AcceptedClass),
                new XElement("MinimumConfidence", ai.MinimumConfidence),
                ai.Count is not { } count ? null : new XElement("Count",
                    new XElement("Minimum", count.Minimum), new XElement("Maximum", count.Maximum),
                    new XElement("NmsThreshold", count.NmsThreshold)),
                ai.Coverage is not { } coverage ? null : new XElement("Coverage",
                    new XElement("Minimum", coverage.Minimum), new XElement("Maximum", coverage.Maximum)),
                ai.MaximumAnomalyScore is { } anomaly ? new XElement("MaximumAnomalyScore", anomaly) : null),
            tool.Barcode is not { } barcode ? null : new XElement("Barcode",
                new XElement("Kind", barcode.Kind), new XElement("Match", barcode.Match),
                new XElement("ExpectedText", barcode.ExpectedText)),
            tool.Ocr is not { } ocr ? null : new XElement("Ocr",
                new XElement("Language", ocr.Language), new XElement("DataSha256", ocr.DataSha256),
                new XElement("ManifestSha256", ocr.ManifestSha256), new XElement("Layout", ocr.Layout),
                new XElement("ExpectedText", ocr.ExpectedText), new XElement("MinimumConfidence", ocr.MinimumConfidence),
                new XElement("ExactText", ocr.ExactText)),
            tool.Feature is not { } feature ? null : new XElement("Feature",
                WriteRoi("ReferenceRegion", feature.ReferenceRegion),
                new XElement("Detector", feature.Detector), new XElement("Matcher", feature.Matcher),
                new XElement("MaximumFeatures", feature.MaximumFeatures), new XElement("RatioThreshold", feature.RatioThreshold),
                new XElement("MinimumInliers", feature.MinimumInliers), new XElement("MinimumInlierRatio", feature.MinimumInlierRatio),
                new XElement("MaximumReprojectionError", feature.MaximumReprojectionError)),
            tool.Composite is not { } composite ? null : new XElement("Composite",
                new XElement("World", composite.World), new XElement("MaximumRmsPx", composite.MaximumRmsPx),
                composite.Edges is not { } edges ? null : new XElement("Edges",
                    WriteRoi("SecondRegion", edges.SecondRegion),
                    new XElement("FirstAxis", edges.FirstAxis), new XElement("FirstPolarity", edges.FirstPolarity),
                    new XElement("SecondAxis", edges.SecondAxis), new XElement("SecondPolarity", edges.SecondPolarity),
                    new XElement("MinimumGradient", edges.MinimumGradient), new XElement("Samples", edges.Samples))),
            tool.Position is not { } position ? null : new XElement("Position",
                new XElement("NominalX", position.NominalX), new XElement("NominalY", position.NominalY),
                new XElement("ToleranceX", position.ToleranceX), new XElement("ToleranceY", position.ToleranceY)),
            tool.Registration is not { } registration ? null : new XElement("Registration",
                new XElement("Mode", registration.Mode), new XElement("MaximumShiftPx", registration.MaximumShiftPx),
                new XElement("MinimumCorrelation", registration.MinimumCorrelation),
                new XElement("MinimumPeakGap", registration.MinimumPeakGap),
                new XElement("MinimumPhaseResponse", registration.MinimumPhaseResponse),
                new XElement("AcceptedMaximumShift", registration.AcceptedMaximumShift)),
            tool.Flow is not { } flow ? null : new XElement("Flow",
                new XElement("Dependencies", flow.Dependencies.Select(id => new XElement("ToolId", id))),
                flow.ImageInput is { } imageInput ? new XElement("ImageInput", imageInput) : null,
                flow.FixtureInput is { } fixtureInput ? new XElement("FixtureInput", fixtureInput) : null,
                new XElement("Condition", flow.Condition),
                flow.ConditionInput is { } conditionInput ? new XElement("ConditionInput", conditionInput) : null,
                new XElement("Group", flow.Group)));

    private static XElement WriteShape(RoiShape shape) =>
        new("Shape", new XElement("Kind", shape.Kind), new XElement("Exclude", shape.Exclude),
            new XElement("Locked", shape.Locked), new XElement("X", shape.X), new XElement("Y", shape.Y),
            new XElement("Width", shape.Width), new XElement("Height", shape.Height),
            new XElement("AngleDegrees", shape.AngleDegrees),
            shape.Points is null ? null : new XElement("Points", shape.Points.Select(p =>
                new XElement("Point", new XElement("X", p.X), new XElement("Y", p.Y)))));

    internal static byte[] Serialize(XElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false, true),
            OmitXmlDeclaration = true,
            NewLineHandling = NewLineHandling.Entitize
        }))
            element.WriteTo(writer);
        return stream.ToArray();
    }

    internal static XElement ReadEnvelope(Stream stream)
    {
        try
        {
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxDocumentBytes
            });
            var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            if (root is null || root.Name != "RecipeEnvelope" || doc.Nodes().Count() != 1 ||
                root.Attributes().Count() != 1 || root.Attribute("sha256") is null ||
                root.Nodes().Count() != 1 || root.Element("Payload") is null)
                throw new InvalidDataException("配方 XML 封裝格式無效。");
            return root;
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("配方 XML 格式無效。", ex);
        }
    }

    /// <summary>判斷工具是否使用 v3 才能讀取的設定。</summary>
    private static bool HasToolPipeline(InspectionTool tool) => tool.PreprocessingSteps is not null ||
        tool.AutomaticRoi || tool.Advanced?.CandidateMaximumArea is not null;

    /// <summary>依相同格式寫入獨立前處理或工具序列中的一步。</summary>
    private static XElement WritePreprocessing(string name, PreprocessingSettings step) => new(name,
        new XElement("Kind", step.Kind), new XElement("Parameter1", step.Parameter1),
        new XElement("Parameter2", step.Parameter2), new XElement("Kernel", step.Kernel),
        step.ApplyToGolden ? new XElement("ApplyToGolden", true) : null);

    /// <summary>讀取單步前處理使用的運算、核與原始參數。</summary>
    private static PreprocessingSettings ReadPreprocessing(XElement element) => new(
        ReadEnum<PreprocessingKind>(element, "Kind"), (double)Required(element, "Parameter1"),
        (double)Required(element, "Parameter2"), (int)Required(element, "Kernel"))
        { ApplyToGolden = (bool?)element.Element("ApplyToGolden") ?? false };

    /// <summary>讀取配方 payload 並驗證各版本可保存的工具設定。</summary>
    internal static (Recipe Recipe, byte[]? GoldenSample) ParsePayload(XElement payload)
    {
        try
        {
            int schemaVersion = (int?)payload.Attribute("schemaVersion") ?? 0;
            if (payload.Name != "Payload" || schemaVersion is not (SchemaVersion or MultiRoiSchemaVersion or ToolPipelineSchemaVersion))
                throw new InvalidDataException("配方 XML Schema 版本不符。");
            var r = Required(payload, "Recipe");
            var tools = Required(r, "Tools").Elements("Tool").Take(257)
                .Select(tool => ReadTool(tool, schemaVersion)).ToArray();
            if (schemaVersion == MultiRoiSchemaVersion &&
                !tools.Any(tool => tool.Regions is { Count: > 1 }))
                throw new InvalidDataException("配方 XML v2 必須包含多 ROI 工具。");
            if (schemaVersion == ToolPipelineSchemaVersion && !tools.Any(HasToolPipeline))
                throw new InvalidDataException("配方 XML v3 必須包含量測流程設定。");
            var calibration = r.Element("Calibration");
            CalibrationReference? calibrationReference = null;
            CalibrationVersion? embeddedCalibration = null;
            if (calibration is not null)
            {
                if (r.Elements("Calibration").Count() != 1)
                    throw new InvalidDataException("配方不可包含多個校正節點。");
                var id = calibration.Attribute("id");
                var version = calibration.Attribute("version");
                var embedded = calibration.Element("Payload");
                if ((id is null) != (version is null) ||
                    calibration.Attributes().Count() != (id is null ? 0 : 2) ||
                    calibration.Elements().Count() != (embedded is null ? 0 : 1) ||
                    (id is null && embedded is null))
                    throw new InvalidDataException("配方校正必須包含完整 id/version 參照、內嵌 Payload 或一致的兩者。");
                if (id is not null && version is not null)
                    calibrationReference = new CalibrationReference((Guid)id, (int)version);
                if (embedded is not null)
                    embeddedCalibration = CalibrationRepository.Parse(embedded);
                if (calibrationReference is { } binding && embeddedCalibration is { } inner &&
                    (binding.Id != inner.Id || binding.Version != inner.Version))
                    throw new InvalidDataException("內嵌校正與參照識別碼或版本不一致。");
            }
            var recipe = new Recipe((Guid)Required(r, "Id"), (int)Required(r, "Version"),
                (string)Required(r, "Product"), (string)Required(r, "PartNumber"), tools)
            {
                CalibrationReference = calibrationReference,
                CreatedBy = (string?)r.Element("CreatedBy"),
                CreatedAt = (DateTimeOffset?)r.Element("CreatedAt"),
                ModifiedBy = (string?)r.Element("ModifiedBy"),
                ModifiedAt = (DateTimeOffset?)r.Element("ModifiedAt"),
                PublishedBy = (string?)r.Element("PublishedBy"),
                PublishedAt = (DateTimeOffset?)r.Element("PublishedAt"),
                Calibration = embeddedCalibration,
                PlanarCalibration = r.Element("PlanarCalibration") is { } planar
                    ? PlanarCalibrationRepository.Parse(Required(planar, "Payload")) : null,
                Acquisition = r.Element("Acquisition") is { } acquisition ? new AcquisitionRequirement(
                    (string?)acquisition.Element("CameraId"), (int)Required(acquisition, "Width"),
                    (int)Required(acquisition, "Height"), ReadEnum<FramePixelFormat>(acquisition, "PixelFormat")) : null,
                Lighting = r.Element("Lighting") is { } lighting ? new ManualLighting(
                    (string)Required(lighting, "Name"), (string)Required(lighting, "SetupNotes")) : null,
                FlowParallelism = (int?)r.Element("FlowParallelism")
            };
            string? golden = (string?)payload.Element("GoldenSample");
            if (golden is not null && golden.Length > ((RecipeRepository.MaxEncodedBytes + 2L) / 3) * 4)
                throw new InvalidDataException("基準圖檔案超過大小限制。");
            return (recipe, golden is null ? null : Convert.FromBase64String(golden));
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            throw new InvalidDataException("配方 XML 欄位格式無效。", ex);
        }
    }

    private static XElement Required(XElement parent, string name) =>
        parent.Element(name) ?? throw new InvalidDataException($"配方 XML 缺少 {name} 欄位。");

    private static T ReadEnum<T>(XElement parent, string name) where T : struct, Enum =>
        Enum.Parse<T>((string)Required(parent, name));

    private static Roi ReadRoi(XElement roi) =>
        new((int)Required(roi, "X"), (int)Required(roi, "Y"),
            (int)Required(roi, "Width"), (int)Required(roi, "Height"));

    private static RoiShape ReadShape(XElement shape) =>
        new(ReadEnum<RoiShapeKind>(shape, "Kind"), (bool)Required(shape, "Exclude"),
            (double)Required(shape, "X"), (double)Required(shape, "Y"), (double)Required(shape, "Width"),
            (double)Required(shape, "Height"), (double)Required(shape, "AngleDegrees"),
            shape.Element("Points")?.Elements("Point").Take(NativeRoiMask.MaximumVerticesPerShape + 1)
                .Select(p => new RoiVertex((double)Required(p, "X"), (double)Required(p, "Y"))).ToArray())
        { Locked = (bool)Required(shape, "Locked") };

    /// <summary>讀取單一工具並拒絕錯誤版本或同時存在的單 ROI／多 ROI 節點。</summary>
    private static InspectionTool ReadTool(XElement t, int schemaVersion)
    {
        var q = t.Element("Quality");
        var qr = t.Element("Qr");
        var template = t.Element("Template");
        var c = t.Element("Caliper");
        var regionElement = t.Element("Region");
        var regionsElement = t.Element("Regions");
        if (t.Element("Shapes") is not null && (regionElement is not null || regionsElement is not null))
            throw new InvalidDataException("工具不可同時包含幾何 Shapes 與矩形 ROI。");
        if (regionElement is not null && regionsElement is not null)
            throw new InvalidDataException("工具不可同時包含 Region 與 Regions。");
        if (schemaVersion == SchemaVersion && regionsElement is not null)
            throw new InvalidDataException("配方 XML v1 不支援 Regions。");
        Roi[]? regions = null;
        if (regionsElement is not null)
        {
            regions = regionsElement.Elements("Region").Take(65).Select(ReadRoi).ToArray();
            if (regions.Length is < 2 or > 64 || regionsElement.Elements().Count() != regions.Length)
                throw new InvalidDataException("Regions 必須包含 2 至 64 個 Region。");
        }
        Roi? region = regionElement is null
            ? regions is { Length: > 0 } ? regions[0] : null
            : ReadRoi(regionElement);
        var a = t.Element("Advanced");
        var p = t.Element("Preprocessing");
        var steps = t.Element("PreprocessingSteps");
        var automaticRoi = t.Element("AutomaticRoi");
        var maximumArea = a?.Element("CandidateMaximumArea");
        if (schemaVersion < ToolPipelineSchemaVersion && (steps is not null || automaticRoi is not null || maximumArea is not null))
            throw new InvalidDataException("工具前處理序列、自動 ROI、候選面積需要配方 XML v3。");
        if (steps is not null && (steps.HasAttributes || steps.Elements().Any(element => element.Name != "Step") ||
            t.Elements("PreprocessingSteps").Skip(1).Any()))
            throw new InvalidDataException("工具前處理序列格式無效。");
        var ai = t.Element("Ai");
        var barcode = t.Element("Barcode");
        var ocr = t.Element("Ocr");
        return new InspectionTool((Guid)Required(t, "Id"), (string)Required(t, "Name"), ReadEnum<ToolKind>(t, "Kind"),
            (bool)Required(t, "Enabled"), region,
            (int)Required(t, "Threshold"), (int)Required(t, "MinArea"), (int)Required(t, "MinCount"),
            (int)Required(t, "MaxCount"), (int)Required(t, "MaxItemArea"), ReadEnum<AlignmentMode>(t, "Alignment"),
            ReadEnum<Morphology>(t, "Morphology"), (int)Required(t, "KernelSize"))
        {
            UseFixture = (bool?)t.Element("UseFixture") ?? false,
            AutomaticRoi = (bool?)automaticRoi ?? false,
            Shapes = t.Element("Shapes")?.Elements("Shape").Take(NativeRoiMask.MaximumShapes + 1).Select(ReadShape).ToArray(),
            Regions = regions,
            Quality = q is null ? null : new QualityLimits((int)Required(q, "BitDepth"),
                (double)Required(q, "MinMean"), (double)Required(q, "MaxMean"), (double)Required(q, "MinStdDev"),
                (double)Required(q, "MinLaplacianVariance")),
            Qr = qr is null ? null : new QrLimits((int)Required(qr, "MinDecoded"),
                (int)Required(qr, "MaxDecoded"), (string)Required(qr, "ExpectedText")),
            Template = template is null ? null : new TemplateLimits(ReadRoi(Required(template, "ReferenceRegion")),
                (double)Required(template, "MinimumScore"), (double)Required(template, "MinimumPeakGap"))
                {
                    EstablishFixture = (bool?)template.Element("EstablishFixture") ?? false,
                    Pattern = template.Element("Pattern") is { } pose ? new PatternSearchLimits(
                        (double)Required(pose, "MinimumAngle"), (double)Required(pose, "MaximumAngle"),
                        (double)Required(pose, "AngleStep"), (double)Required(pose, "MinimumScale"),
                        (double)Required(pose, "MaximumScale"), (double)Required(pose, "ScaleStep"),
                        (double)Required(pose, "AcceptedMinimumAngle"), (double)Required(pose, "AcceptedMaximumAngle"),
                        (double)Required(pose, "AcceptedMinimumScale"), (double)Required(pose, "AcceptedMaximumScale")) : null
                },
            Caliper = c is null ? null : new CaliperLimits(ReadEnum<CaliperAxis>(c, "Axis"),
                ReadEnum<EdgePolarity>(c, "FirstPolarity"), (double)Required(c, "MinimumGradient"),
                (bool)Required(c, "MeasurePair"), (double)Required(c, "MinimumPx"), (double)Required(c, "MaximumPx"))
            {
                World = c.Element("World") is { } world ? new WorldLengthLimits((double)Required(world, "Nominal"),
                    (double)Required(world, "Minimum"), (double)Required(world, "Maximum")) : null
            },
            Advanced = a is null ? null : new AdvancedLimits(ReadEnum<AdvancedMetric>(a, "Metric"),
                (bool)Required(a, "Dark"), (double)Required(a, "Nominal"), (double)Required(a, "Minimum"), (double)Required(a, "Maximum"))
                { CandidateMaximumArea = (int?)maximumArea },
            Preprocessing = p is null ? null : ReadPreprocessing(p),
            PreprocessingSteps = steps?.Elements("Step").Take(PreprocessingRules.MaximumSteps + 1).Select(ReadPreprocessing).ToArray(),
            Ai = ai is null ? null : new AiInspectionLimits((Guid)Required(ai, "ModelId"),
                (int)Required(ai, "ModelVersion"), (string)Required(ai, "ManifestSha256"),
                (int)Required(ai, "AcceptedClass"), (double)Required(ai, "MinimumConfidence"))
            {
                Count = ai.Element("Count") is { } count ? new AiCountLimits((int)Required(count, "Minimum"),
                    (int)Required(count, "Maximum"), (double)Required(count, "NmsThreshold")) : null,
                Coverage = ai.Element("Coverage") is { } coverage ? new AiCoverageLimits(
                    (double)Required(coverage, "Minimum"), (double)Required(coverage, "Maximum")) : null,
                MaximumAnomalyScore = (double?)ai.Element("MaximumAnomalyScore")
            },
            Barcode = barcode is null ? null : new BarcodeLimits(ReadEnum<IndustrialCodeKind>(barcode, "Kind"),
                ReadEnum<CodeMatchMode>(barcode, "Match"), (string)Required(barcode, "ExpectedText")),
            Ocr = ocr is null ? null : new OcrInspectionLimits((string)Required(ocr, "Language"),
                (string)Required(ocr, "DataSha256"), (string)Required(ocr, "ManifestSha256"),
                ReadEnum<OcrLayout>(ocr, "Layout"), (string)Required(ocr, "ExpectedText"),
                (double)Required(ocr, "MinimumConfidence"), (bool)Required(ocr, "ExactText")),
            Feature = t.Element("Feature") is not { } feature ? null : new FeatureLocationLimits(
                ReadRoi(Required(feature, "ReferenceRegion")), ReadEnum<FeatureDetectorKind>(feature, "Detector"),
                ReadEnum<FeatureMatcherKind>(feature, "Matcher"), (int)Required(feature, "MaximumFeatures"),
                (double)Required(feature, "RatioThreshold"), (int)Required(feature, "MinimumInliers"),
                (double)Required(feature, "MinimumInlierRatio"), (double)Required(feature, "MaximumReprojectionError")),
            Composite = t.Element("Composite") is not { } composite ? null : new CompositeSettings(
                (bool)Required(composite, "World"), (double)Required(composite, "MaximumRmsPx"),
                composite.Element("Edges") is not { } edges ? null : new EdgePairSettings(
                    ReadRoi(Required(edges, "SecondRegion")),
                    ReadEnum<CaliperAxis>(edges, "FirstAxis"), ReadEnum<EdgePolarity>(edges, "FirstPolarity"),
                    ReadEnum<CaliperAxis>(edges, "SecondAxis"), ReadEnum<EdgePolarity>(edges, "SecondPolarity"),
                    (double)Required(edges, "MinimumGradient"), (int)Required(edges, "Samples"))),
            Position = t.Element("Position") is not { } position ? null : new PositionAcceptance(
                (double)Required(position, "NominalX"), (double)Required(position, "NominalY"),
                (double)Required(position, "ToleranceX"), (double)Required(position, "ToleranceY")),
            Registration = t.Element("Registration") is not { } registration ? null : new RegistrationLimits(
                ReadEnum<RegistrationMode>(registration, "Mode"), (int)Required(registration, "MaximumShiftPx"),
                (double)Required(registration, "MinimumCorrelation"), (double)Required(registration, "MinimumPeakGap"),
                (double)Required(registration, "MinimumPhaseResponse"), (double)Required(registration, "AcceptedMaximumShift")),
            Flow = t.Element("Flow") is not { } flow ? null : new FlowNode(
                Required(flow, "Dependencies").Elements("ToolId").Take(257).Select(id => (Guid)id).ToArray(),
                (Guid?)flow.Element("ImageInput"), (Guid?)flow.Element("FixtureInput"),
                ReadEnum<FlowCondition>(flow, "Condition"), (Guid?)flow.Element("ConditionInput"),
                (string)Required(flow, "Group"))
        };
    }
}
