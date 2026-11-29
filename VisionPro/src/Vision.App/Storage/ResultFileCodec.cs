using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro;

/// <summary>不可變檢測紀錄的 XML 與 CSV 編碼。所有數值、時間採固定格式。</summary>
internal static class ResultFileCodec
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    internal const string InspectionHeader = "RecordId,Timestamp,SerialNumber,LotNumber,CameraId,FrameId,RequestId,RecipeId,RecipeVersion,RecipeHash,Result,CycleTimeMs,DefectCount,ErrorCode,ImagePath,Detail,Actor,Machine,Algorithm,Source,SourceHash,TriggerId,FrameTimestamp,PixelFormat,Width,Height,Stride";
    internal const string MeasurementHeader = "RecordId,ToolId,ToolName,ToolVersion,Measurement,Value,Unit,LowerLimit,UpperLimit,Result";

    internal sealed record Stored(InspectionRecord Record, string Machine, string Camera, string Algorithm,
        string? SourceFile, string? OverlayFile, string? OverlayHash);

    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>以新檔案寫入位元組，並依呼叫端指定是否要求落盤。</summary>
    internal static void WriteFile(string path, byte[] bytes, bool flushToDisk = true)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk);
    }

    /// <summary>使用正式 XML 編碼器建立新檔，並依呼叫端指定是否要求落盤。</summary>
    internal static void WriteXml(string path, XElement root, bool flushToDisk = true)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = Utf8, Indent = true, CloseOutput = false, NewLineHandling = NewLineHandling.Entitize }))
            root.Save(writer);
        stream.Flush(flushToDisk);
    }

    internal static XElement ReadXml(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32 * 1024 * 1024
        });
        return XElement.Load(reader, LoadOptions.PreserveWhitespace);
    }

    // QR Code 可能含 XML 1.0 不允許的控制字元；以 Base64 無損儲存。
    private static XElement Text(string name, string value)
    {
        try { XmlConvert.VerifyXmlChars(value); return new(name, value); }
        catch (XmlException) { return new(name, new XAttribute("encoding", "base64"), Convert.ToBase64String(Utf8.GetBytes(value))); }
    }

    private static XElement Required(XElement root, string name) =>
        root.Element(name) ?? throw new InvalidDataException($"檢測 XML 缺少 {name}。");

    private static string Value(XElement element) => (string?)element.Attribute("encoding") switch
    {
        null => element.Value,
        "base64" => Utf8.GetString(Convert.FromBase64String(element.Value)),
        _ => throw new InvalidDataException("不支援的 XML 文字編碼。")
    };

    private static string Get(XElement root, string name) => Value(Required(root, name));
    private static string? Optional(XElement root, string name) => root.Element(name) is { } x ? Value(x) : null;
    private static string Attr(XElement root, string name) =>
        (string?)root.Attribute(name) ?? throw new InvalidDataException($"檢測 XML 缺少屬性 {name}。");
    private static InspectionStatus Status(string value) =>
        Enum.TryParse<InspectionStatus>(value, false, out var status) && Enum.IsDefined(status) && status.ToString() == value
            ? status : throw new InvalidDataException("檢測狀態無效。");

    internal static XElement Encode(Stored stored)
    {
        var r = stored.Record;
        return new XElement("Inspection", new XAttribute("format", 2),
            new XElement("RequestId", r.RequestId.ToString("N")),
            Text("Serial", r.Serial), Text("Lot", r.Lot),
            new XElement("Timestamp", r.Timestamp.ToString("O", CultureInfo.InvariantCulture)),
            new XElement("RecipeId", r.RecipeId.ToString("N")), new XElement("RecipeVersion", r.RecipeVersion),
            Text("RecipeHash", r.RecipeHash), Text("Source", r.Source), Text("SourceHash", r.SourceHash),
            new XElement("Status", r.Status), new XElement("ElapsedMs", r.ElapsedMs), Text("Detail", r.Detail),
            r.Actor is null ? null : Text("Actor", r.Actor),
            Text("Machine", stored.Machine), Text("Camera", stored.Camera), Text("Algorithm", stored.Algorithm),
            r.TriggerId is Guid trigger ? new XElement("TriggerId", trigger.ToString("N")) : null,
            r.Frame is { } frame ? new XElement("Frame", new XAttribute("id", frame.FrameId.ToString("N")),
                new XAttribute("timestamp", frame.Timestamp.ToString("O", CultureInfo.InvariantCulture)),
                new XAttribute("pixelFormat", frame.PixelFormat), new XAttribute("width", frame.Width),
                new XAttribute("height", frame.Height), new XAttribute("stride", frame.Stride)) : null,
            stored.SourceFile is null ? null : new XElement("SourceFile", stored.SourceFile),
            stored.OverlayFile is null ? null : new XElement("OverlayFile", stored.OverlayFile),
            stored.OverlayHash is null ? null : new XElement("OverlayHash", stored.OverlayHash),
            new XElement("Tools", r.Tools.Select(t => new XElement("Tool",
                new XAttribute("id", t.ToolId.ToString("N")), Text("Name", t.Name),
                new XElement("Status", t.Status), new XElement("ElapsedMs", t.ElapsedMs), Text("Detail", t.Detail),
                new XElement("Findings", t.Findings.Select(f => new XElement("Finding",
                    new XAttribute("x", f.X), new XAttribute("y", f.Y), new XAttribute("width", f.Width),
                    new XAttribute("height", f.Height), new XAttribute("area", f.Area)))),
                t.Measurements is null ? null : new XElement("Measurements", t.Measurements.Select(m =>
                    new XElement("Measurement", Text("Name", m.Name), new XElement("Value", m.Value), Text("Unit", m.Unit)))),
                t.Codes is null ? null : new XElement("Codes", t.Codes.Select(c =>
                    new XElement("Code", c.Text is null ? null : Text("Text", c.Text),
                        new XElement("Corners", c.Corners.Select(p => new XElement("Corner",
                            new XAttribute("x", p.X), new XAttribute("y", p.Y)))))))))));
    }

    internal static Stored Decode(XElement root)
    {
        if (root.Name != "Inspection" || Attr(root, "format") != "2")
            throw new InvalidDataException("檢測 XML 格式無效。");
        var tools = Required(root, "Tools").Elements("Tool").Select(t => new ToolResult(
            Guid.ParseExact(Attr(t, "id"), "N"), Get(t, "Name"), Status(Get(t, "Status")),
            XmlConvert.ToDouble(Get(t, "ElapsedMs")), Get(t, "Detail"),
            Required(t, "Findings").Elements("Finding").Select(f => new Finding(
                XmlConvert.ToInt32(Attr(f, "x")), XmlConvert.ToInt32(Attr(f, "y")),
                XmlConvert.ToInt32(Attr(f, "width")), XmlConvert.ToInt32(Attr(f, "height")),
                XmlConvert.ToInt32(Attr(f, "area")))).ToArray())
        {
            Measurements = t.Element("Measurements")?.Elements("Measurement").Select(m =>
                new ImageMeasurement(Get(m, "Name"), XmlConvert.ToDouble(Get(m, "Value")), Get(m, "Unit"))).ToArray(),
            Codes = t.Element("Codes")?.Elements("Code").Select(c => new CodeObservation(Optional(c, "Text"),
                Required(c, "Corners").Elements("Corner").Select(p => new CodeCorner(
                    XmlConvert.ToSingle(Attr(p, "x")), XmlConvert.ToSingle(Attr(p, "y")))).ToArray())).ToArray()
        }).ToArray();

        var record = new InspectionRecord(Guid.ParseExact(Get(root, "RequestId"), "N"),
            Get(root, "Serial"), Get(root, "Lot"),
            DateTimeOffset.ParseExact(Get(root, "Timestamp"), "O", CultureInfo.InvariantCulture),
            Guid.ParseExact(Get(root, "RecipeId"), "N"), XmlConvert.ToInt32(Get(root, "RecipeVersion")),
            Get(root, "RecipeHash"), Get(root, "Source"), Get(root, "SourceHash"),
            Status(Get(root, "Status")), XmlConvert.ToDouble(Get(root, "ElapsedMs")), Get(root, "Detail"), tools)
            { Actor = Optional(root, "Actor"), CameraId = Get(root, "Camera"),
                TriggerId = Guid.ParseExact(Get(root, "TriggerId"), "N") };
        if (root.Element("Frame") is { } frame)
        {
            if (record.TriggerId is not Guid triggerId || string.IsNullOrWhiteSpace(record.CameraId) ||
                !Enum.TryParse<FramePixelFormat>(Attr(frame, "pixelFormat"), false, out var format) ||
                !Enum.IsDefined(format) || format.ToString() != Attr(frame, "pixelFormat"))
                throw new InvalidDataException("影像識別或像素格式無效。");
            record = record with { Frame = new(record.CameraId, Guid.ParseExact(Attr(frame, "id"), "N"),
                triggerId, record.RequestId, DateTimeOffset.ParseExact(Attr(frame, "timestamp"), "O", CultureInfo.InvariantCulture),
                format, XmlConvert.ToInt32(Attr(frame, "width")), XmlConvert.ToInt32(Attr(frame, "height")),
                XmlConvert.ToInt32(Attr(frame, "stride"))) };
        }
        ValidateFrame(record);
        return new(record, Get(root, "Machine"), Get(root, "Camera"), Get(root, "Algorithm"),
            Optional(root, "SourceFile"), Optional(root, "OverlayFile"), Optional(root, "OverlayHash"));
    }

    internal static void ValidateFrame(InspectionRecord record)
    {
        if (record.RequestId == Guid.Empty || record.TriggerId is not Guid trigger || trigger == Guid.Empty ||
            string.IsNullOrWhiteSpace(record.CameraId))
            throw new InvalidDataException("工件、觸發或影像來源識別不可為空。");
        if (record.Frame is not { } frame)
        {
            if (record.Status is InspectionStatus.OK or InspectionStatus.NG)
                throw new InvalidDataException("完成的檢測必須具有有效 Frame metadata。");
            return;
        }
        int bytesPerPixel = frame.PixelFormat switch
        {
            FramePixelFormat.Mono8 => 1, FramePixelFormat.Mono16 => 2,
            FramePixelFormat.Bgr24 => 3, FramePixelFormat.Bgr48 => 6,
            _ => throw new InvalidDataException("影像像素格式無效。")
        };
        if (frame.FrameId == Guid.Empty || frame.TriggerId == Guid.Empty || frame.RequestId != record.RequestId ||
            frame.TriggerId != record.TriggerId || string.IsNullOrWhiteSpace(frame.CameraId) || frame.CameraId != record.CameraId ||
            frame.Timestamp == default || string.IsNullOrEmpty(record.SourceHash) ||
            frame.Width <= 0 || frame.Height <= 0 || frame.Stride < (long)frame.Width * bytesPerPixel)
            throw new InvalidDataException("影像 metadata 與工件不一致。");
    }

    // Excel 公式注入防護；所有欄位以 RFC 4180 規則引用。
    internal static string Csv(params string[] values) => string.Join(',', values.Select(value => Cell(value, true)));

    private static string Cell(string value, bool protect)
    {
        string trimmed = value.TrimStart();
        if (protect && value.Length > 0 && ("\t\r\n".Contains(value[0]) ||
            (trimmed.Length > 0 && "=+-@".Contains(trimmed[0])))) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    internal static string InspectionRow(Stored s, string relativeDirectory)
    {
        var r = s.Record;
        return Csv(r.RequestId.ToString("N"), r.Timestamp.ToString("O", CultureInfo.InvariantCulture), r.Serial, r.Lot,
            s.Camera, r.Frame?.FrameId.ToString("N") ?? "", r.RequestId.ToString("N"), r.RecipeId.ToString("N"), r.RecipeVersion.ToString(CultureInfo.InvariantCulture),
            r.RecipeHash, r.Status.ToString(), Number(r.ElapsedMs),
            r.Tools.Sum(t => (long)t.Findings.Length).ToString(CultureInfo.InvariantCulture),
            "",
            s.SourceFile is null ? "" : relativeDirectory + "/" + s.SourceFile,
            r.Detail, r.Actor ?? "", s.Machine, s.Algorithm, r.Source, r.SourceHash,
            r.TriggerId?.ToString("N") ?? "", r.Frame?.Timestamp.ToString("O", CultureInfo.InvariantCulture) ?? "",
            r.Frame?.PixelFormat.ToString() ?? "",
            r.Frame?.Width.ToString(CultureInfo.InvariantCulture) ?? "",
            r.Frame?.Height.ToString(CultureInfo.InvariantCulture) ?? "",
            r.Frame?.Stride.ToString(CultureInfo.InvariantCulture) ?? "");
    }

    internal static IEnumerable<string> MeasurementRows(Stored s)
    {
        foreach (var tool in s.Record.Tools)
        foreach (var m in tool.Measurements ?? [])
            yield return Csv(s.Record.RequestId.ToString("N"), tool.ToolId.ToString("N"), tool.Name, "",
                m.Name) + "," + Cell(Number(m.Value), false) + "," + Csv(m.Unit, "", "", tool.Status.ToString());
    }

    internal static string SourceName(byte[] bytes)
    {
        ReadOnlySpan<byte> b = bytes;
        if (b.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "Source.png";
        if (b.StartsWith(new byte[] { 0x49, 0x49, 0x2a, 0 }) || b.StartsWith(new byte[] { 0x4d, 0x4d, 0, 0x2a })) return "Source.tiff";
        if (b.StartsWith(new byte[] { 0xff, 0xd8, 0xff })) return "Source.jpg";
        if (b.StartsWith("BM"u8)) return "Source.bmp";
        // 失敗檢測亦保存原始位元組，不偽裝成有效 PNG。
        return "Source.bin";
    }

    internal static bool SafeSourceName(string? name) => name is null or "Source.png" or "Source.tiff" or "Source.jpg" or "Source.bmp" or "Source.bin";
}
