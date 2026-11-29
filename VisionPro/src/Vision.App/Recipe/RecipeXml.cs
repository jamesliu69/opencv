using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro;

/// <summary>定義配方 XML v1 的固定欄位順序及 UTF-8 標準化格式。</summary>
internal static class RecipeXml
{
    internal const long MaxDocumentBytes = 240L * 1024 * 1024;
    private const int SchemaVersion = 1;

    /// <summary>依固定欄位順序建立含可選校正參照的配方 payload。</summary>
    internal static XElement CreatePayload(Recipe recipe, byte[]? golden) =>
        new("Payload", new XAttribute("schemaVersion", SchemaVersion),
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

    private static XElement WriteRoi(string name, Roi roi) =>
        new(name, new XElement("X", roi.X), new XElement("Y", roi.Y),
            new XElement("Width", roi.Width), new XElement("Height", roi.Height));

    private static XElement WriteTool(InspectionTool tool) =>
        new("Tool",
            new XElement("Id", tool.Id),
            new XElement("Name", tool.Name),
            new XElement("Kind", tool.Kind),
            new XElement("Enabled", tool.Enabled),
            tool.Region is null ? null : WriteRoi("Region", tool.Region),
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

    /// <summary>讀取配方 payload，並保留選擇性校正參照與基準圖。</summary>
    internal static (Recipe Recipe, byte[]? GoldenSample) ParsePayload(XElement payload)
    {
        try
        {
            if (payload.Name != "Payload" || (int?)payload.Attribute("schemaVersion") != SchemaVersion)
                throw new InvalidDataException("配方 XML Schema 版本不符。");
            var r = Required(payload, "Recipe");
            var tools = Required(r, "Tools").Elements("Tool").Take(257).Select(ReadTool).ToArray();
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

    private static InspectionTool ReadTool(XElement t)
    {
        var q = t.Element("Quality");
        var qr = t.Element("Qr");
        var template = t.Element("Template");
        var c = t.Element("Caliper");
        return new InspectionTool((Guid)Required(t, "Id"), (string)Required(t, "Name"), ReadEnum<ToolKind>(t, "Kind"),
            (bool)Required(t, "Enabled"), t.Element("Region") is { } region ? ReadRoi(region) : null,
            (int)Required(t, "Threshold"), (int)Required(t, "MinArea"), (int)Required(t, "MinCount"),
            (int)Required(t, "MaxCount"), (int)Required(t, "MaxItemArea"), ReadEnum<AlignmentMode>(t, "Alignment"),
            ReadEnum<Morphology>(t, "Morphology"), (int)Required(t, "KernelSize"))
        {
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
