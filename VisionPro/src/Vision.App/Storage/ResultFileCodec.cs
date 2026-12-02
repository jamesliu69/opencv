using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>不可變檢測紀錄的 XML 與 CSV 編碼。所有數值、時間採固定格式。</summary>
    internal static class ResultFileCodec
    {
        internal const           string       InspectionHeader  = "RecordId,Timestamp,SerialNumber,LotNumber,CameraId,FrameId,RequestId,RecipeId,RecipeVersion,RecipeHash,Result,CycleTimeMs,DefectCount,ErrorCode,ImagePath,Detail,Actor,Machine,Algorithm,Source,SourceHash,TriggerId,FrameTimestamp,PixelFormat,Width,Height,Stride";
        internal const           string       MeasurementHeader = "RecordId,ToolId,ToolName,ToolVersion,Measurement,Value,Unit,LowerLimit,UpperLimit,Result";
        internal static readonly UTF8Encoding Utf8              = new(false, true);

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

            using(var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = Utf8, Indent = true, CloseOutput = false, NewLineHandling = NewLineHandling.Entitize }))
                root.Save(writer);
            stream.Flush(flushToDisk);
        }

        internal static XElement ReadXml(string path)
        {
            using var stream = File.OpenRead(path);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32 * 1024 * 1024 });
            return XElement.Load(reader, LoadOptions.PreserveWhitespace);
        }

        // QR Code 可能含 XML 1.0 不允許的控制字元；以 Base64 無損儲存。
        private static XElement Text(string name, string value)
        {
            try
            {
                XmlConvert.VerifyXmlChars(value);
                return new XElement(name, value);
            }
            catch(XmlException)
            {
                return new XElement(name, new XAttribute("encoding", "base64"), Convert.ToBase64String(Utf8.GetBytes(value)));
            }
        }

        private static XElement Required(XElement root, string name) => root.Element(name) ?? throw new InvalidDataException($"檢測 XML 缺少 {name}。");

        private static string Value(XElement element) => (string?)element.Attribute("encoding") switch
                                                         {
                                                             null     => element.Value,
                                                             "base64" => Utf8.GetString(Convert.FromBase64String(element.Value)),
                                                             var _    => throw new InvalidDataException("不支援的 XML 文字編碼。"),
                                                         };

        private static string  Get(XElement      root, string name) => Value(Required(root, name));
        private static string? Optional(XElement root, string name) => root.Element(name) is { } x ? Value(x) : null;

        private static string Attr(XElement root, string name) => (string?)root.Attribute(name) ?? throw new InvalidDataException($"檢測 XML 缺少屬性 {name}。");

        private static InspectionStatus Status(string value) => Enum.TryParse<InspectionStatus>(value, false, out InspectionStatus status) && Enum.IsDefined(status) && status.ToString() == value ? status : throw new InvalidDataException("檢測狀態無效。");

        /// <summary>編碼 Results/2 XML；疊圖來源與有值的錯誤代碼以選擇性節點保存。</summary>
        internal static XElement Encode(Stored stored)
        {
            InspectionRecord r = stored.Record;
            ValidateFrame(r);
            return AddErrorCodeAfterDetail(new XElement("Inspection", new XAttribute("format", 2), new XElement("RequestId", r.RequestId.ToString("N")), Text("Serial", r.Serial), Text("Lot", r.Lot), new XElement("Timestamp", r.Timestamp.ToString("O", CultureInfo.InvariantCulture)), new XElement("RecipeId", r.RecipeId.ToString("N")), new XElement("RecipeVersion", r.RecipeVersion), Text("RecipeHash", r.RecipeHash), Text("Source", r.Source), Text("SourceHash", r.SourceHash), new XElement("Status", r.Status), new XElement("ElapsedMs", r.ElapsedMs), Text("Detail", r.Detail), r.Actor is null ? null : Text("Actor", r.Actor), Text("Machine", stored.Machine), Text("Camera", stored.Camera), Text("Algorithm", stored.Algorithm), r.TriggerId is Guid trigger ? new XElement("TriggerId", trigger.ToString("N")) : null, r.Frame is { } frame ? new XElement("Frame", new XAttribute("id", frame.FrameId.ToString("N")), new XAttribute("timestamp", frame.Timestamp.ToString("O", CultureInfo.InvariantCulture)), new XAttribute("pixelFormat", frame.PixelFormat), new XAttribute("width", frame.Width), new XAttribute("height", frame.Height), new XAttribute("stride", frame.Stride)) : null, stored.SourceFile is null ? null : new XElement("SourceFile", stored.SourceFile), stored.OverlayFile is null ? null : new XElement("OverlayFile", stored.OverlayFile), stored.OverlayHash is null ? null : new XElement("OverlayHash", stored.OverlayHash), r.OverlayToolId is Guid overlayTool ? new XElement("OverlayToolId", overlayTool.ToString("N")) : null, new XElement("Tools", r.Tools.Select(t => AddErrorCodeAfterDetail(new XElement("Tool", new XAttribute("id", t.ToolId.ToString("N")), Text("Name", t.Name), t.ToolVersion is null ? null : Text("ToolVersion", t.ToolVersion), new XElement("Status", t.Status), new XElement("ElapsedMs", t.ElapsedMs), Text("Detail", t.Detail), new XElement("Findings", t.Findings.Select(f => new XElement("Finding", new XAttribute("x", f.X), new XAttribute("y", f.Y), new XAttribute("width", f.Width), new XAttribute("height", f.Height), new XAttribute("area", f.Area)))), t.Measurements is null ? null : new XElement("Measurements", t.Measurements.Select(m => new XElement("Measurement", Text("Name", m.Name), new XElement("Value", m.Value), Text("Unit", m.Unit), m.Nominal.HasValue ? new XElement("Nominal", m.Nominal.Value) : null, m.LowerLimit.HasValue ? new XElement("LowerLimit", m.LowerLimit.Value) : null, m.UpperLimit.HasValue ? new XElement("UpperLimit", m.UpperLimit.Value) : null, m.Result.HasValue ? new XElement("Result", m.Result.Value) : null))), t.AiObjects is null ? null : new XElement("AiObjects", t.AiObjects.Select(o => new XElement("Object", new XAttribute("class", o.ClassIndex), Text("Label", o.Label), new XElement("Confidence", o.Confidence), new XElement("X", o.X), new XElement("Y", o.Y), new XElement("Width", o.Width), new XElement("Height", o.Height)))), t.Barcodes is null ? null : new XElement("Barcodes", t.Barcodes.Select(b => new XElement("Barcode", new XAttribute("kind", b.Kind), Text("Text", b.Text), new XElement("Points", b.Points.Select(p => new XElement("Point", new XAttribute("x", p.X), new XAttribute("y", p.Y))))))), t.Ocr is null ? null : new XElement("Ocr", Text("Text", t.Ocr.Text), new XElement("MeanConfidence", t.Ocr.MeanConfidence), new XElement("Words", t.Ocr.Words.Select(w => new XElement("Word", Text("Text", w.Text), new XElement("Confidence", w.Confidence), new XElement("Bounds", new XAttribute("x", w.Bounds.X), new XAttribute("y", w.Bounds.Y), new XAttribute("width", w.Bounds.Width), new XAttribute("height", w.Bounds.Height)))))), t.Codes is null ? null : new XElement("Codes", t.Codes.Select(c => new XElement("Code", c.Text is null ? null : Text("Text", c.Text), new XElement("Corners", c.Corners.Select(p => new XElement("Corner", new XAttribute("x", p.X), new XAttribute("y", p.Y)))))))), t.ErrorCode)))), r.ErrorCode);
        }

        /// <summary>讀取檢測紀錄，接受舊資料缺少疊圖工具識別或 ErrorCode 節點。</summary>
        internal static Stored Decode(XElement root)
        {
            if(root.Name != "Inspection" || Attr(root, "format") != "2")
            {
                throw new InvalidDataException("檢測 XML 格式無效。");
            }
            ToolResult[]     tools  = Required(root, "Tools").Elements("Tool").Select(t => new ToolResult(Guid.ParseExact(Attr(t, "id"), "N"), Get(t, "Name"), Status(Get(t, "Status")), XmlConvert.ToDouble(Get(t, "ElapsedMs")), Get(t, "Detail"), Required(t, "Findings").Elements("Finding").Select(f => new Finding(XmlConvert.ToInt32(Attr(f, "x")), XmlConvert.ToInt32(Attr(f, "y")), XmlConvert.ToInt32(Attr(f, "width")), XmlConvert.ToInt32(Attr(f, "height")), XmlConvert.ToInt32(Attr(f, "area")))).ToArray()) { ToolVersion = Optional(t, "ToolVersion"), Measurements = t.Element("Measurements")?.Elements("Measurement").Select(m => new ImageMeasurement(Get(m, "Name"), XmlConvert.ToDouble(Get(m, "Value")), Get(m, "Unit")) { Nominal = (double?)m.Element("Nominal"), LowerLimit = (double?)m.Element("LowerLimit"), UpperLimit = (double?)m.Element("UpperLimit"), Result = m.Element("Result") is { } result ? Status(result.Value) : null }).ToArray(), Barcodes = DecodeBarcodes(UniqueOptional(t, "Barcodes")), Ocr = DecodeOcr(UniqueOptional(t, "Ocr")), AiObjects = t.Element("AiObjects")?.Elements("Object").Select(o => new AiObjectObservation(XmlConvert.ToInt32(Attr(o, "class")), Get(o, "Label"), XmlConvert.ToDouble(Get(o, "Confidence")), XmlConvert.ToSingle(Get(o, "X")), XmlConvert.ToSingle(Get(o, "Y")), XmlConvert.ToSingle(Get(o, "Width")), XmlConvert.ToSingle(Get(o, "Height")))).ToArray(), Codes = t.Element("Codes")?.Elements("Code").Select(c => new CodeObservation(Optional(c, "Text"), Required(c, "Corners").Elements("Corner").Select(p => new CodeCorner(XmlConvert.ToSingle(Attr(p, "x")), XmlConvert.ToSingle(Attr(p, "y")))).ToArray())).ToArray() }).ToArray();
            XElement[] toolElements = Required(root, "Tools").Elements("Tool").ToArray();

            for(int i = 0; i < toolElements.Length; i++)
            {
                if(UniqueOptional(toolElements[i], "ErrorCode") is { } toolError)
                {
                    tools[i] = tools[i] with { ErrorCode = Value(toolError) };
                }
            }
            InspectionRecord record = new(Guid.ParseExact(Get(root, "RequestId"), "N"), Get(root, "Serial"), Get(root, "Lot"), DateTimeOffset.ParseExact(Get(root, "Timestamp"), "O", CultureInfo.InvariantCulture), Guid.ParseExact(Get(root, "RecipeId"), "N"), XmlConvert.ToInt32(Get(root, "RecipeVersion")), Get(root, "RecipeHash"), Get(root, "Source"), Get(root, "SourceHash"), Status(Get(root, "Status")), XmlConvert.ToDouble(Get(root, "ElapsedMs")), Get(root, "Detail"), tools) { Actor = Optional(root, "Actor"), CameraId = Get(root, "Camera"), TriggerId = Guid.ParseExact(Get(root, "TriggerId"), "N"), OverlayToolId = UniqueOptional(root, "OverlayToolId") is { } overlayTool ? Guid.ParseExact(overlayTool.Value, "N") : null };

            if(UniqueOptional(root, "ErrorCode") is { } recordError)
            {
                record = record with { ErrorCode = Value(recordError) };
            }
            if(root.Element("Frame") is { } frame)
            {
                if(record.TriggerId is not Guid triggerId || string.IsNullOrWhiteSpace(record.CameraId) || !Enum.TryParse<FramePixelFormat>(Attr(frame, "pixelFormat"), false, out FramePixelFormat format) || !Enum.IsDefined(format) || format.ToString() != Attr(frame, "pixelFormat"))
                {
                    throw new InvalidDataException("影像識別或像素格式無效。");
                }
                record = record with { Frame = new FrameMetadata(record.CameraId, Guid.ParseExact(Attr(frame, "id"), "N"), triggerId, record.RequestId, DateTimeOffset.ParseExact(Attr(frame, "timestamp"), "O", CultureInfo.InvariantCulture), format, XmlConvert.ToInt32(Attr(frame, "width")), XmlConvert.ToInt32(Attr(frame, "height")), XmlConvert.ToInt32(Attr(frame, "stride"))) };
            }
            ValidateFrame(record);
            return new Stored(record, Get(root, "Machine"), Get(root, "Camera"), Get(root, "Algorithm"), Optional(root, "SourceFile"), Optional(root, "OverlayFile"), Optional(root, "OverlayHash"));
        }

        /// <summary>驗證錯誤代碼狀態、工件與 Frame 關聯及疊圖來源工具識別。</summary>
        internal static void ValidateFrame(InspectionRecord record)
        {
            if(record.ErrorCode is { } recordCode && (!InspectionErrorCodes.IsDefined(recordCode) || !InspectionErrorCodes.MatchesStatus(recordCode, record.Status)))
            {
                throw new InvalidDataException("檢測紀錄 ErrorCode 無效或與狀態不符。");
            }

            foreach(ToolResult tool in record.Tools)
            {
                if(tool.ErrorCode is { } toolCode && (!InspectionErrorCodes.IsDefined(toolCode) || !InspectionErrorCodes.MatchesStatus(toolCode, tool.Status)))
                {
                    throw new InvalidDataException("工具 ErrorCode 無效或與狀態不符。");
                }
            }
            string? firstToolError = record.Tools.FirstOrDefault(tool => tool.ErrorCode is not null)?.ErrorCode;

            if(firstToolError is not null && record.ErrorCode != firstToolError)
            {
                throw new InvalidDataException("檢測紀錄 ErrorCode 必須與首個帶代碼工具一致。");
            }

            if(record.RequestId == Guid.Empty || record.TriggerId is not Guid trigger || trigger == Guid.Empty || string.IsNullOrWhiteSpace(record.CameraId))
            {
                throw new InvalidDataException("工件、觸發或影像來源識別不可為空。");
            }

            if(record.OverlayToolId is Guid overlayTool && (overlayTool == Guid.Empty || record.Tools.Count(tool => tool.ToolId == overlayTool) != 1))
            {
                throw new InvalidDataException("疊圖來源工具識別無效或無法唯一配對。");
            }

            if(record.Frame is not { } frame)
            {
                if(record.Status is InspectionStatus.OK or InspectionStatus.NG)
                {
                    throw new InvalidDataException("完成的檢測必須具有有效 Frame metadata。");
                }
                ValidateIndustrialText(record);
                return;
            }

            int bytesPerPixel = frame.PixelFormat switch
                                {
                                    FramePixelFormat.Mono8  => 1,
                                    FramePixelFormat.Mono16 => 2,
                                    FramePixelFormat.Bgr24  => 3,
                                    FramePixelFormat.Bgr48  => 6,
                                    var _                   => throw new InvalidDataException("影像像素格式無效。"),
                                };

            if(frame.FrameId == Guid.Empty || frame.TriggerId == Guid.Empty || frame.RequestId != record.RequestId || frame.TriggerId != record.TriggerId || string.IsNullOrWhiteSpace(frame.CameraId) || frame.CameraId != record.CameraId || frame.Timestamp == default(DateTimeOffset) || string.IsNullOrEmpty(record.SourceHash) || frame.Width <= 0 || frame.Height <= 0 || frame.Stride < (long)frame.Width * bytesPerPixel)
            {
                throw new InvalidDataException("影像 metadata 與工件不一致。");
            }
            ValidateIndustrialText(record);
        }

        // 新增的工業文字節點採明確結構，不忽略重複或未知的子節點、屬性。
        private static XElement? UniqueOptional(XElement parent, string name)
        {
            XElement[] items = parent.Elements(name).ToArray();

            if(items.Length > 1)
            {
                throw new InvalidDataException($"檢測 XML 重複 {name}。");
            }
            return items.SingleOrDefault();
        }

        private static void Structure(XElement element, string[] attributes, params string[] children)
        {
            if(element.Attributes().Count() != attributes.Length || !element.Attributes().Select(a => a.Name).ToHashSet().SetEquals(attributes.Select(XName.Get)) || !element.Elements().Select(e => e.Name).SequenceEqual(children.Select(XName.Get)) || element.Nodes().Any(n => n is not XElement && (n is not XText text || !string.IsNullOrWhiteSpace(text.Value))))
            {
                throw new InvalidDataException($"工業文字 XML 結構無效：{element.Name}。");
            }
        }

        private static void CollectionStructure(XElement element, string child)
        {
            if(element.HasAttributes || element.Elements().Any(e => e.Name != child) || element.Nodes().Any(n => n is not XElement && (n is not XText text || !string.IsNullOrWhiteSpace(text.Value))))
            {
                throw new InvalidDataException($"工業文字 XML 集合無效：{element.Name}。");
            }
        }

        private static string StrictText(XElement element)
        {
            if(element.Nodes().Any(n => n is not XText) || element.Attributes().Any(a => a.Name != "encoding") || element.Attributes().Count() > 1)
            {
                throw new InvalidDataException("工業文字 XML 內容或屬性無效。");
            }

            if(!element.HasAttributes)
            {
                return element.Value;
            }

            if((string?)element.Attribute("encoding") != "base64")
            {
                throw new InvalidDataException("不支援的工業文字編碼。");
            }

            try
            {
                byte[] bytes = Convert.FromBase64String(element.Value);

                if(Convert.ToBase64String(bytes) != element.Value)
                {
                    throw new InvalidDataException("工業文字 Base64 格式無效。");
                }
                return Utf8.GetString(bytes);
            }
            catch(Exception ex) when(ex is FormatException or DecoderFallbackException)
            {
                throw new InvalidDataException("工業文字 Base64 或 UTF-8 無效。", ex);
            }
        }

        private static double Confidence(XElement element)
        {
            if(element.HasAttributes || element.Nodes().Any(n => n is not XText))
            {
                throw new InvalidDataException("OCR 信心 XML 結構無效。");
            }
            return XmlConvert.ToDouble(element.Value);
        }

        private static DecodedBarcode[]? DecodeBarcodes(XElement? element)
        {
            if(element is null)
            {
                return null;
            }
            CollectionStructure(element, "Barcode");

            return element.Elements()
                          .Select(b =>
                          {
                              Structure(b, ["kind"], "Text", "Points");
                              string rawKind = Attr(b, "kind");

                              if(!Enum.TryParse<IndustrialCodeKind>(rawKind, false, out IndustrialCodeKind kind) || !Enum.IsDefined(kind) || kind.ToString() != rawKind)
                              {
                                  throw new InvalidDataException("條碼種類無效。");
                              }
                              XElement points = Required(b, "Points");
                              CollectionStructure(points, "Point");

                              return new DecodedBarcode(kind, StrictText(Required(b, "Text")), points.Elements()
                                                                                                     .Select(p =>
                                                                                                     {
                                                                                                         Structure(p, ["x", "y"]);
                                                                                                         return new CodeCorner(XmlConvert.ToSingle(Attr(p, "x")), XmlConvert.ToSingle(Attr(p, "y")));
                                                                                                     })
                                                                                                     .ToArray());
                          })
                          .ToArray();
        }

        private static OcrObservation? DecodeOcr(XElement? element)
        {
            if(element is null)
            {
                return null;
            }
            Structure(element, [], "Text", "MeanConfidence", "Words");
            XElement words = Required(element, "Words");
            CollectionStructure(words, "Word");

            return new OcrObservation(StrictText(Required(element, "Text")), Confidence(Required(element, "MeanConfidence")), words.Elements()
                                                                                                                                   .Select(w =>
                                                                                                                                   {
                                                                                                                                       Structure(w, [], "Text", "Confidence", "Bounds");
                                                                                                                                       XElement bounds = Required(w, "Bounds");
                                                                                                                                       Structure(bounds, ["x", "y", "width", "height"]);
                                                                                                                                       return new OcrWord(StrictText(Required(w, "Text")), Confidence(Required(w, "Confidence")), new Rectangle(XmlConvert.ToInt32(Attr(bounds, "x")), XmlConvert.ToInt32(Attr(bounds, "y")), XmlConvert.ToInt32(Attr(bounds, "width")), XmlConvert.ToInt32(Attr(bounds, "height"))));
                                                                                                                                   })
                                                                                                                                   .ToArray());
        }

        private static void ValidateIndustrialText(InspectionRecord record)
        {
            foreach(ToolResult tool in record.Tools)
            {
                bool barcodeTool = tool.ToolVersion?.StartsWith("ZXing.Net/", StringComparison.Ordinal) == true;
                bool ocrTool     = tool.ToolVersion?.StartsWith("Tesseract/", StringComparison.Ordinal) == true;
                bool completed   = tool.Status is InspectionStatus.OK or InspectionStatus.NG;

                if(barcodeTool && completed && tool.Barcodes is null || ocrTool && completed && tool.Ocr is null || tool.Barcodes is not null && (!barcodeTool || !completed || tool.Ocr is not null || tool.Codes is not null) || tool.Ocr is not null && (!ocrTool || !completed || tool.Codes is not null))
                {
                    throw new InvalidDataException("工業文字結果與工具版本或執行狀態不符。");
                }

                if(tool.Barcodes is null && tool.Ocr is null)
                {
                    continue;
                }
                FrameMetadata frame = record.Frame ?? throw new InvalidDataException("工業文字結果缺少影像 metadata。");

                if(tool.Barcodes is { } barcodes)
                {
                    if(tool.Status == InspectionStatus.OK && barcodes.Length != 1)
                    {
                        throw new InvalidDataException("通過的條碼工具必須有一個解碼結果。");
                    }

                    foreach(var barcode in barcodes)
                    {
                        if(barcode is null || !Enum.IsDefined(barcode.Kind) || string.IsNullOrEmpty(barcode.Text) || barcode.Points is null || barcode.Points.Any(p => p is null || !float.IsFinite(p.X) || !float.IsFinite(p.Y) || p.X < 0 || p.Y < 0 || p.X >= frame.Width || p.Y >= frame.Height))
                        {
                            throw new InvalidDataException("條碼文字、種類或定位點無效。");
                        }
                    }

                    if(barcodes.Select(b => b.Kind).Distinct().Skip(1).Any())
                    {
                        throw new InvalidDataException("同一條碼工具回傳不同碼制。");
                    }
                }

                if(tool.Ocr is { } ocr)
                {
                    if(ocr.Text is null || !ValidConfidence(ocr.MeanConfidence) || ocr.Words is null || (ocr.Text.Length == 0 && (ocr.Words.Length != 0 || tool.Status == InspectionStatus.OK)))
                    {
                        throw new InvalidDataException("OCR 文字或平均信心無效。");
                    }

                    foreach(var word in ocr.Words)
                    {
                        if(word is null || string.IsNullOrEmpty(word.Text) || !ValidConfidence(word.Confidence) || word.Bounds.X < 0 || word.Bounds.Y < 0 || word.Bounds.Width <= 0 || word.Bounds.Height <= 0 || (long)word.Bounds.X + word.Bounds.Width > frame.Width || (long)word.Bounds.Y + word.Bounds.Height > frame.Height)
                        {
                            throw new InvalidDataException("OCR 字框、文字或信心無效。");
                        }
                    }
                }
            }
        }

        private static bool ValidConfidence(double value) => double.IsFinite(value) && value is >= 0 and <= 1;

        /// <summary>在 Detail 後加入有值時才存在的 ErrorCode 節點。</summary>
        private static XElement AddErrorCodeAfterDetail(XElement element, string? code)
        {
            if(code is not null)
            {
                (element.Element("Detail") ?? throw new InvalidDataException("檢測 XML 缺少 Detail。")).AddAfterSelf(Text("ErrorCode", code));
            }
            return element;
        }

        // Excel 公式注入防護；所有欄位以 RFC 4180 規則引用。
        internal static string Csv(params string[] values) => string.Join(',', values.Select(value => Cell(value, true)));

        private static string Cell(string value, bool protect)
        {
            string trimmed = value.TrimStart();

            if(protect && value.Length > 0 && ("\t\r\n".Contains(value[0]) || (trimmed.Length > 0 && "=+-@".Contains(trimmed[0]))))
            {
                value = "'" + value;
            }
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        /// <summary>將結果 XML 的工件欄位投影為含選擇性 ErrorCode 的正式 CSV 列。</summary>
        internal static string InspectionRow(Stored s, string relativeDirectory)
        {
            InspectionRecord r = s.Record;
            return Csv(r.RequestId.ToString("N"), r.Timestamp.ToString("O", CultureInfo.InvariantCulture), r.Serial, r.Lot, s.Camera, r.Frame?.FrameId.ToString("N") ?? "", r.RequestId.ToString("N"), r.RecipeId.ToString("N"), r.RecipeVersion.ToString(CultureInfo.InvariantCulture), r.RecipeHash, r.Status.ToString(), Number(r.ElapsedMs), r.Tools.Sum(t => (long)t.Findings.Length).ToString(CultureInfo.InvariantCulture), r.ErrorCode ?? "", s.SourceFile is null ? "" : relativeDirectory + "/" + s.SourceFile, r.Detail, r.Actor ?? "", s.Machine, s.Algorithm, r.Source, r.SourceHash, r.TriggerId?.ToString("N") ?? "", r.Frame?.Timestamp.ToString("O", CultureInfo.InvariantCulture) ?? "", r.Frame?.PixelFormat.ToString() ?? "", r.Frame?.Width.ToString(CultureInfo.InvariantCulture) ?? "", r.Frame?.Height.ToString(CultureInfo.InvariantCulture) ?? "", r.Frame?.Stride.ToString(CultureInfo.InvariantCulture) ?? "");
        }

        internal static IEnumerable<string> MeasurementRows(Stored s)
        {
            foreach(ToolResult tool in s.Record.Tools)
            {
                foreach(ImageMeasurement m in tool.Measurements ?? [])
                {
                    yield return Csv(s.Record.RequestId.ToString("N"), tool.ToolId.ToString("N"), tool.Name, tool.ToolVersion ?? "", m.Name) + "," + Cell(Number(m.Value), false) + "," + Cell(m.Unit, true) + "," + Cell(m.LowerLimit.HasValue ? Number(m.LowerLimit.Value) : "", false) + "," + Cell(m.UpperLimit.HasValue ? Number(m.UpperLimit.Value) : "", false) + "," + Csv((m.Result ?? tool.Status).ToString());
                }
            }
        }

        internal static string SourceName(byte[] bytes)
        {
            ReadOnlySpan<byte> b = bytes;

            if(b.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            {
                return "Source.png";
            }

            if(b.StartsWith(new byte[] { 0x49, 0x49, 0x2a, 0 }) || b.StartsWith(new byte[] { 0x4d, 0x4d, 0, 0x2a }))
            {
                return "Source.tiff";
            }

            if(b.StartsWith(new byte[] { 0xff, 0xd8, 0xff }))
            {
                return "Source.jpg";
            }

            if(b.StartsWith("BM"u8))
            {
                return "Source.bmp";
            }

            // 失敗檢測亦保存原始位元組，不偽裝成有效 PNG。
            return "Source.bin";
        }

        internal static bool SafeSourceName(string? name) => name is null or "Source.png" or "Source.tiff" or "Source.jpg" or "Source.bmp" or "Source.bin";

        internal sealed record Stored(InspectionRecord Record, string Machine, string Camera, string Algorithm, string? SourceFile, string? OverlayFile, string? OverlayHash);
    }
}
