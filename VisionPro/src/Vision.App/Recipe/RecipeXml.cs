using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro;

/// <summary>定義配方 XML v1/v2 的固定欄位順序及 UTF-8 標準化格式。</summary>
internal static class RecipeXml
{
    internal const long MaxDocumentBytes = 240L * 1024 * 1024;
    private const int SchemaVersion = 1;
    /// <summary>包含多 ROI 工具清單時使用的 Recipe payload schema 版本。</summary>
    private const int MultiRoiSchemaVersion = 2;

    /// <summary>依固定欄位順序建立 v1 單 ROI 或 v2 多 ROI 的配方 payload。</summary>
    internal static XElement CreatePayload(Recipe recipe, byte[]? golden)
    {
        int schemaVersion = recipe.Tools.Any(tool => tool.Regions is { Count: > 1 })
            ? MultiRoiSchemaVersion : SchemaVersion;
        return new XElement("Payload", new XAttribute("schemaVersion", schemaVersion),
            new XElement("Recipe",
                new XElement("Id", recipe.Id),
                new XElement("Version", recipe.Version),
                new XElement("Product", recipe.Product),
                new XElement("PartNumber", recipe.PartNumber),
                recipe.CalibrationReference is not { } calibration ? null :
                    new XElement("Calibration", new XAttribute("id", calibration.Id), new XAttribute("version", calibration.Version)),
                recipe.CreatedBy is null ? null : new XElement("CreatedBy", recipe.CreatedBy),
                recipe.CreatedAt is null ? null : new XElement("CreatedAt", XmlConvert.ToString(recipe.CreatedAt.Value)),
                recipe.ModifiedBy is null ? null : new XElement("ModifiedBy", recipe.ModifiedBy),
                recipe.ModifiedAt is null ? null : new XElement("ModifiedAt", XmlConvert.ToString(recipe.ModifiedAt.Value)),
                new XElement("Tools", recipe.Tools.Select(WriteTool))),
            golden is null ? null : new XElement("GoldenSample", Convert.ToBase64String(golden)));
    }

    private static XElement WriteRoi(string name, Roi roi) =>
        new(name, new XElement("X", roi.X), new XElement("Y", roi.Y),
            new XElement("Width", roi.Width), new XElement("Height", roi.Height));

    /// <summary>依 ROI 數量寫出原有 Region 或 v2 Regions 清單及工具參數。</summary>
    private static XElement WriteTool(InspectionTool tool) =>
        new XElement("Tool",
            new XElement("Id", tool.Id),
            new XElement("Name", tool.Name),
            new XElement("Kind", tool.Kind),
            new XElement("Enabled", tool.Enabled),
            tool.Regions is { Count: > 1 } regions
                ? new XElement("Regions", regions.Select(region => WriteRoi("Region", region)))
                : tool.Region is null ? null : WriteRoi("Region", tool.Region),
            new XElement("Threshold", tool.Threshold),
            new XElement("MinArea", tool.MinArea),
            new XElement("MinCount", tool.MinCount),
            new XElement("MaxCount", tool.MaxCount),
            new XElement("MaxItemArea", tool.MaxItemArea),
            new XElement("Alignment", tool.Alignment),
            new XElement("Morphology", tool.Morphology),
            new XElement("KernelSize", tool.KernelSize),
            tool.Quality is not { } q ? null : new XElement("Quality",
                new XElement("BitDepth", q.BitDepth), new XElement("MinMean", q.MinMean),
                new XElement("MaxMean", q.MaxMean), new XElement("MinStdDev", q.MinStdDev),
                new XElement("MinLaplacianVariance", q.MinLaplacianVariance)),
            tool.Qr is not { } qr ? null : new XElement("Qr",
                new XElement("MinDecoded", qr.MinDecoded), new XElement("MaxDecoded", qr.MaxDecoded),
                new XElement("ExpectedText", qr.ExpectedText)),
            tool.Template is not { } t ? null : new XElement("Template",
                WriteRoi("ReferenceRegion", t.ReferenceRegion), new XElement("MinimumScore", t.MinimumScore),
                new XElement("MinimumPeakGap", t.MinimumPeakGap)),
            tool.Caliper is not { } c ? null : new XElement("Caliper",
                new XElement("Axis", c.Axis), new XElement("FirstPolarity", c.FirstPolarity),
                new XElement("MinimumGradient", c.MinimumGradient), new XElement("MeasurePair", c.MeasurePair),
                new XElement("MinimumPx", c.MinimumPx), new XElement("MaximumPx", c.MaximumPx)));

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

    /// <summary>讀取 v1/v2 payload，並保留有序 ROI、校正參照與基準圖。</summary>
    internal static (Recipe Recipe, byte[]? GoldenSample) ParsePayload(XElement payload)
    {
        try
        {
            int schemaVersion = (int?)payload.Attribute("schemaVersion") ?? 0;
            if (payload.Name != "Payload" || schemaVersion is not (SchemaVersion or MultiRoiSchemaVersion))
                throw new InvalidDataException("配方 XML Schema 版本不符。");
            var r = Required(payload, "Recipe");
            var tools = Required(r, "Tools").Elements("Tool").Take(257)
                .Select(tool => ReadTool(tool, schemaVersion)).ToArray();
            if (schemaVersion == MultiRoiSchemaVersion &&
                !tools.Any(tool => tool.Regions is { Count: > 1 }))
                throw new InvalidDataException("配方 XML v2 必須包含多 ROI 工具。");
            var calibration = r.Element("Calibration");
            var recipe = new Recipe((Guid)Required(r, "Id"), (int)Required(r, "Version"),
                (string)Required(r, "Product"), (string)Required(r, "PartNumber"), tools)
            {
                CalibrationReference = calibration is null ? null :
                    new CalibrationReference((Guid?)calibration.Attribute("id") ?? throw new InvalidDataException("配方校正參照缺少 id。"),
                        (int?)calibration.Attribute("version") ?? throw new InvalidDataException("配方校正參照缺少 version。")),
                CreatedBy = (string?)r.Element("CreatedBy"),
                CreatedAt = (DateTimeOffset?)r.Element("CreatedAt"),
                ModifiedBy = (string?)r.Element("ModifiedBy"),
                ModifiedAt = (DateTimeOffset?)r.Element("ModifiedAt")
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

    /// <summary>讀取單一工具並拒絕錯誤版本或同時存在的單 ROI／多 ROI 節點。</summary>
    private static InspectionTool ReadTool(XElement t, int schemaVersion)
    {
        var q = t.Element("Quality");
        var qr = t.Element("Qr");
        var template = t.Element("Template");
        var c = t.Element("Caliper");
        var regionElement = t.Element("Region");
        var regionsElement = t.Element("Regions");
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
        return new InspectionTool((Guid)Required(t, "Id"), (string)Required(t, "Name"), ReadEnum<ToolKind>(t, "Kind"),
            (bool)Required(t, "Enabled"), region,
            (int)Required(t, "Threshold"), (int)Required(t, "MinArea"), (int)Required(t, "MinCount"),
            (int)Required(t, "MaxCount"), (int)Required(t, "MaxItemArea"), ReadEnum<AlignmentMode>(t, "Alignment"),
            ReadEnum<Morphology>(t, "Morphology"), (int)Required(t, "KernelSize"))
        {
            Regions = regions,
            Quality = q is null ? null : new QualityLimits((int)Required(q, "BitDepth"),
                (double)Required(q, "MinMean"), (double)Required(q, "MaxMean"), (double)Required(q, "MinStdDev"),
                (double)Required(q, "MinLaplacianVariance")),
            Qr = qr is null ? null : new QrLimits((int)Required(qr, "MinDecoded"),
                (int)Required(qr, "MaxDecoded"), (string)Required(qr, "ExpectedText")),
            Template = template is null ? null : new TemplateLimits(ReadRoi(Required(template, "ReferenceRegion")),
                (double)Required(template, "MinimumScore"), (double)Required(template, "MinimumPeakGap")),
            Caliper = c is null ? null : new CaliperLimits(ReadEnum<CaliperAxis>(c, "Axis"),
                ReadEnum<EdgePolarity>(c, "FirstPolarity"), (double)Required(c, "MinimumGradient"),
                (bool)Required(c, "MeasurePair"), (double)Required(c, "MinimumPx"), (double)Required(c, "MaximumPx"))
        };
    }
}
