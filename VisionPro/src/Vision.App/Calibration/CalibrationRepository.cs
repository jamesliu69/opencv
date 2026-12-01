using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    internal sealed record CalibrationSample(string FileName, string Sha256, double ErrorPx);

    /// <summary>以已知長度除以實測像素長度保存的公制比例及來源說明。</summary>
    internal sealed record MetricScale(double MillimetersPerPixel, double KnownLengthMillimeters, double MeasuredLengthPixels, string? Note);

    /// <summary>保存影像像素座標中的治具世界座標原點與說明。</summary>
    internal sealed record FixtureFrame(double OriginXPixels, double OriginYPixels, string? Note);

    /// <summary>保存不可變校正模型、有效期、樣本清單及選擇性公制座標參數。</summary>
    internal sealed record CalibrationVersion(Guid Id, int Version, string Name, string Actor, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc, CalibrationModel Model, CalibrationSample[] Samples, MetricScale? MetricScale = null, FixtureFrame? FixtureFrame = null)
    {
        /// <summary>拒絕尚未生效、已過期或影像位元深度與尺寸不符的校正套用。</summary>
        internal void RequireApplicable(VisionImage image, DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(image);
            RequireEffective(now);

            if(image.BitDepth != 8 || image.Width != Model.Width || image.Height != Model.Height)
            {
                throw new InvalidDataException("影像位元深度或尺寸與校正版本不符。");
            }
            NativeCalibration.Validate(Model);
        }

        /// <summary>確認校正版本於指定時間生效且尚未到期。</summary>
        internal void RequireEffective(DateTimeOffset now)
        {
            if(now < CreatedUtc || now >= ExpiresUtc)
            {
                throw new InvalidOperationException("校正尚未生效或已過期，請重新校正。");
            }
        }

        /// <summary>先驗證校正有效期與影像格式，再產生去畸變影像。</summary>
        internal VisionImage Undistort(VisionImage image, DateTimeOffset now)
        {
            RequireApplicable(image, now);
            return NativeCalibration.Undistort(image, Model);
        }
    }

    /// <summary>以 SHA-256 封裝保存不可覆寫的校正 XML 版本。</summary>
    internal sealed class CalibrationRepository
    {
        internal const          int          MaxDocumentBytes              = 1024 * 1024;
        /// <summary>主代理預設且待產品確認的 mm/px 最小尺度。</summary>
        internal const          double       MinimumMillimetersPerPixel    = 1e-9;
        /// <summary>主代理預設且待產品確認的 mm/px 最大尺度。</summary>
        internal const          double       MaximumMillimetersPerPixel    = 1e3;
        /// <summary>主代理預設且待產品確認的標件長度上限（mm）。</summary>
        internal const          double       MaximumKnownLengthMillimeters = 1e9;
        /// <summary>主代理預設且待產品確認的實測像素長度上限（px）。</summary>
        internal const          double       MaximumMeasuredLengthPixels   = 1e9;
        /// <summary>主代理預設且待產品確認的治具原點座標絕對值上限（px）。</summary>
        internal const          double       MaximumFixtureOriginPixels    = 1e6;
        private static readonly UTF8Encoding Utf8                          = new(false, true);
        private readonly        string       _root;

        internal CalibrationRepository(string directory)
        {
            _root = Path.GetFullPath(directory);
        }

        internal IReadOnlyList<CalibrationVersion> List()
        {
            if(!Directory.Exists(_root))
            {
                return [];
            }
            var items = new List<CalibrationVersion>();

            foreach(string directory in Directory.EnumerateDirectories(_root))
            {
                if(!Guid.TryParseExact(Path.GetFileName(directory), "N", out Guid id) || id == Guid.Empty)
                {
                    throw new InvalidDataException("校正目錄名稱無效。");
                }

                foreach(string path in Directory.EnumerateFiles(directory, "*.xml"))
                {
                    if(!int.TryParse(Path.GetFileNameWithoutExtension(path), NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version <= 0)
                    {
                        throw new InvalidDataException("校正版本檔名無效。");
                    }
                    items.Add(Load(id, version));
                }
            }
            return items.OrderBy(x => x.Name, StringComparer.CurrentCulture).ThenBy(x => x.Id).ThenByDescending(x => x.Version).ToArray();
        }

        /// <summary>驗證模型與選擇性量測參數後，原子發布新的校正版本。</summary>
        internal CalibrationVersion Publish(Guid id, string name, string actor, DateTimeOffset createdUtc, DateTimeOffset expiresUtc, CalibrationModel model, CalibrationSample[] samples, MetricScale? metricScale = null, FixtureFrame? fixtureFrame = null)
        {
            if(id == Guid.Empty)
            {
                throw new ArgumentException("校正識別碼不可為空。", nameof(id));
            }
            var directory = Path.Combine(_root, id.ToString("N"));
            var draft     = new CalibrationVersion(id, 1, name, actor, createdUtc.ToUniversalTime(), expiresUtc.ToUniversalTime(), model, samples, metricScale, fixtureFrame);
            Validate(draft);
            Directory.CreateDirectory(directory);
            using var lease  = new FileStream(Path.Combine(directory, ".publish.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            int       latest = 0;

            foreach(string path in Directory.EnumerateFiles(directory, "*.xml"))
            {
                if(!int.TryParse(Path.GetFileNameWithoutExtension(path), NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version <= 0)
                {
                    throw new InvalidDataException("校正版本檔名無效。");
                }
                _      = Load(id, version);
                latest = Math.Max(latest, version);
            }
            var snapshot = draft with { Version = checked(latest + 1) };

            // The existing atomic writer flushes, rereads and verifies the temporary file before moving it.
            RecipeRepository.WriteAtomic(PathFor(id, snapshot.Version), ExportSnapshot(snapshot), replace: false);
            return Load(id, snapshot.Version);
        }

        internal CalibrationVersion Load(Guid id, int version)
        {
            if(id == Guid.Empty || version <= 0)
            {
                throw new ArgumentException("校正識別碼或版本無效。");
            }
            using var stream = new FileStream(PathFor(id, version), FileMode.Open, FileAccess.Read, FileShare.Read);

            if(stream.Length is <= 0 or > MaxDocumentBytes)
            {
                throw new InvalidDataException("校正檔案大小無效。");
            }
            return ReadSnapshot(stream, id, version);
        }

        internal static byte[] ExportSnapshot(CalibrationVersion value)
        {
            Validate(value);
            XElement payload = Payload(value);
            byte[]   bytes   = Encode(new XElement("CalibrationEnvelope", new XAttribute("sha256", Hash(payload)), payload));

            if(bytes.Length > MaxDocumentBytes)
            {
                throw new InvalidDataException("校正檔案大小無效。");
            }
            return bytes;
        }

        internal static CalibrationVersion ValidateSnapshot(Guid id, int version, byte[] bytes)
        {
            ArgumentNullException.ThrowIfNull(bytes);

            if(bytes.Length is <= 0 or > MaxDocumentBytes)
            {
                throw new InvalidDataException("校正檔案大小無效。");
            }
            using var stream = new MemoryStream(bytes, writable: false);
            var       result = ReadSnapshot(stream, id, version);

            if(!bytes.AsSpan().SequenceEqual(ExportSnapshot(result)))
            {
                throw new InvalidDataException("套件校正資源不是 canonical 快照。");
            }
            return result;
        }

        /// <summary>Read-only conflict preflight. An imported embedded snapshot never writes this repository.</summary>
        internal void CheckSnapshotConflict(CalibrationVersion value)
        {
            Validate(value);
            CalibrationVersion existing;

            try
            {
                existing = Load(value.Id, value.Version);
            }
            catch(FileNotFoundException)
            {
                return;
            }
            catch(DirectoryNotFoundException)
            {
                return;
            }

            if(!ExportSnapshot(existing).AsSpan().SequenceEqual(ExportSnapshot(value)))
            {
                throw new InvalidDataException("目標校正儲存庫已有相同 ID/version 但不同內容，禁止匯入。");
            }
        }

        private static CalibrationVersion ReadSnapshot(Stream stream, Guid id, int version)
        {
            if(id == Guid.Empty || version <= 0)
            {
                throw new ArgumentException("校正識別碼或版本無效。");
            }
            using var reader   = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxDocumentBytes });
            XElement  envelope = XElement.Load(reader, LoadOptions.PreserveWhitespace);

            if(envelope.Name != "CalibrationEnvelope" || envelope.Attributes().Count() != 1 || envelope.Elements().Count() != 1 || envelope.Element("Payload") is not { } payload || (string?)envelope.Attribute("sha256") is not { } sha || sha != Hash(payload))
            {
                throw new InvalidDataException("校正 SHA-256 或 XML 格式驗證失敗。");
            }
            var result = Parse(payload);
            Validate(result);

            if(result.Id != id || result.Version != version || Hash(Payload(result)) != sha)
            {
                throw new InvalidDataException("校正識別碼、版本或標準化內容不符。");
            }
            return result;
        }

        /// <summary>回報公制比例、標件長度、實測像素長度或備註違反產品預設界線的原因。</summary>
        internal static string? MetricScaleValidationError(MetricScale metric)
        {
            if(!double.IsFinite(metric.KnownLengthMillimeters) || !double.IsFinite(metric.MeasuredLengthPixels))
            {
                return "公制尺度、標件長度與實測像素長度必須是有限值。";
            }

            if(metric.KnownLengthMillimeters <= 0 || metric.KnownLengthMillimeters > MaximumKnownLengthMillimeters || metric.MeasuredLengthPixels <= 0 || metric.MeasuredLengthPixels > MaximumMeasuredLengthPixels)
            {
                return "標件長度與實測像素長度須大於 0 且不超過 1,000,000,000。";
            }

            if(!double.IsFinite(metric.MillimetersPerPixel))
            {
                return "公制尺度、標件長度與實測像素長度必須是有限值。";
            }
            double expected = metric.KnownLengthMillimeters / metric.MeasuredLengthPixels;

            if(!double.IsFinite(expected) || expected < MinimumMillimetersPerPixel || expected > MaximumMillimetersPerPixel || metric.MillimetersPerPixel < MinimumMillimetersPerPixel || metric.MillimetersPerPixel > MaximumMillimetersPerPixel)
            {
                return "換算公制尺度須介於 1e-9 至 1e3 mm/px。";
            }

            if(Math.Abs(metric.MillimetersPerPixel - expected) > Math.Max(1e-12, expected * 1e-12))
            {
                return "公制尺度必須等於標件長度除以實測像素長度。";
            }

            if(metric.Note is { Length: > 512 })
            {
                return "尺度備註不可超過 512 字元。";
            }
            return null;
        }

        /// <summary>回報治具原點非有限、超過像素座標範圍或備註過長的原因。</summary>
        internal static string? FixtureFrameValidationError(FixtureFrame fixture)
        {
            if(!double.IsFinite(fixture.OriginXPixels) || !double.IsFinite(fixture.OriginYPixels))
            {
                return "治具原點 X、Y 必須是有限值。";
            }

            if(Math.Abs(fixture.OriginXPixels) > MaximumFixtureOriginPixels || Math.Abs(fixture.OriginYPixels) > MaximumFixtureOriginPixels)
            {
                return "治具原點 X、Y 絕對值不可超過 1,000,000 px。";
            }

            if(fixture.Note is { Length: > 512 })
            {
                return "治具備註不可超過 512 字元。";
            }
            return null;
        }

        private string PathFor(Guid id, int version) => Path.Combine(_root, id.ToString("N"), version.ToString("D8", CultureInfo.InvariantCulture) + ".xml");

        /// <summary>驗證校正模型、有效期、樣本清單及尺度／治具座標的有限值。</summary>
        internal static void Validate(CalibrationVersion value)
        {
            NativeCalibration.Validate(value.Model);

            if(value.Id == Guid.Empty || value.Version <= 0 || string.IsNullOrWhiteSpace(value.Name) || value.Name.Length > 200 || string.IsNullOrWhiteSpace(value.Actor) || value.Actor.Length > 128 || value.CreatedUtc.Offset != TimeSpan.Zero || value.ExpiresUtc.Offset != TimeSpan.Zero || value.ExpiresUtc <= value.CreatedUtc || value.Samples is null || value.Samples.Length != value.Model.ViewErrors.Length)
            {
                throw new InvalidDataException("校正版本、日期或來源資料無效。");
            }

            if(value.MetricScale is { } metric && MetricScaleValidationError(metric) is { } metricError)
            {
                throw new InvalidDataException(metricError);
            }

            if(value.FixtureFrame is { } fixture && FixtureFrameValidationError(fixture) is { } fixtureError)
            {
                throw new InvalidDataException(fixtureError);
            }
            var hashes = new HashSet<string>(StringComparer.Ordinal);

            for(int i = 0; i < value.Samples.Length; i++)
            {
                var sample = value.Samples[i];

                if(sample is null || string.IsNullOrWhiteSpace(sample.FileName) || sample.FileName.Length > 255 || sample.FileName != Path.GetFileName(sample.FileName) || sample.FileName is "." or ".." || sample.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || sample.Sha256 is null || sample.Sha256.Length != 64 || sample.Sha256.Any(c => !char.IsAsciiHexDigitUpper(c)) || !hashes.Add(sample.Sha256) || sample.ErrorPx != value.Model.ViewErrors[i])
                {
                    throw new InvalidDataException("校正樣本識別、雜湊或重投影誤差無效。");
                }
            }
        }

        private static byte[]   Encode(XElement element)               => Utf8.GetBytes(element.ToString(SaveOptions.DisableFormatting));
        private static string   Hash(XElement   element)               => Convert.ToHexString(SHA256.HashData(Encode(element)));
        private static XElement Number(string   name, double   value)  => new(name, value.ToString("R", CultureInfo.InvariantCulture));
        private static XElement Values(string   name, double[] values) => new(name, values.Select(x => Number("Value", x)));

        /// <summary>以固定順序編碼校正內容，讓 SHA-256 涵蓋所有選擇性量測參數。</summary>
        internal static XElement Payload(CalibrationVersion value) => new("Payload", new XAttribute("format", 1), new XElement("Id", value.Id.ToString("N")), new XElement("Version", value.Version), new XElement("Name", value.Name), new XElement("Actor", value.Actor), new XElement("CreatedUtc", value.CreatedUtc.ToString("O", CultureInfo.InvariantCulture)), new XElement("ExpiresUtc", value.ExpiresUtc.ToString("O", CultureInfo.InvariantCulture)), new XElement("Width", value.Model.Width), new XElement("Height", value.Model.Height), new XElement("Columns", value.Model.Columns), new XElement("Rows", value.Model.Rows), Number("SquareMillimeters", value.Model.SquareMillimeters), value.Model.BoardKind == CalibrationBoardKind.Chessboard ? null : new XElement("Board", new XElement("Kind", value.Model.BoardKind), Number("MarkerMillimeters", value.Model.MarkerMillimeters), new XElement("Dictionary", value.Model.Dictionary)), Values("CameraMatrix", value.Model.Matrix), Values("Distortion", value.Model.Distortion), Number("RmsPx", value.Model.Rms), new XElement("Samples", value.Samples.Select(x => new XElement("Sample", new XElement("FileName", x.FileName), new XElement("Sha256", x.Sha256), Number("ErrorPx", x.ErrorPx)))), value.MetricScale is not { } metric ? null : new XElement("MetricScale", Number("MillimetersPerPixel", metric.MillimetersPerPixel), Number("KnownLengthMillimeters", metric.KnownLengthMillimeters), Number("MeasuredLengthPixels", metric.MeasuredLengthPixels), metric.Note is null ? null : new XElement("Note", metric.Note)), value.FixtureFrame is not { } fixture ? null : new XElement("FixtureFrame", Number("OriginXPixels", fixture.OriginXPixels), Number("OriginYPixels", fixture.OriginYPixels), fixture.Note is null ? null : new XElement("Note", fixture.Note)));

        /// <summary>讀取校正模型與可選公制尺度、治具原點欄位。</summary>
        internal static CalibrationVersion Parse(XElement payload)
        {
            string         Get(XElement    node, string key) => (string?)node.Element(key) ?? throw new InvalidDataException("缺少校正欄位：" + key);
            int            Int(string      key)              => int.Parse(Get(payload, key), NumberStyles.Integer, CultureInfo.InvariantCulture);
            double         Double(XElement node, string key) => double.Parse(Get(node, key), NumberStyles.Float, CultureInfo.InvariantCulture);
            double[]       Vector(string   key) => (payload.Element(key) ?? throw new InvalidDataException("缺少 " + key)).Elements("Value").Select(e => double.Parse(e.Value, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
            DateTimeOffset Date(string     key) => DateTimeOffset.ParseExact(Get(payload, key), "O", CultureInfo.InvariantCulture);

            if((int?)payload.Attribute("format") != 1)
            {
                throw new InvalidDataException("未知校正格式。");
            }
            var samples = (payload.Element("Samples") ?? throw new InvalidDataException("缺少校正樣本。")).Elements("Sample").Select(e => new CalibrationSample(Get(e, "FileName"), Get(e, "Sha256"), Double(e, "ErrorPx"))).ToArray();
            var model   = new CalibrationModel(Int("Width"), Int("Height"), Int("Columns"), Int("Rows"), Double(payload, "SquareMillimeters"), Vector("CameraMatrix"), Vector("Distortion"), Double(payload, "RmsPx"), samples.Select(s => s.ErrorPx).ToArray());

            if(payload.Element("Board") is { } board)
            {
                if(!Enum.TryParse<CalibrationBoardKind>(Get(board, "Kind"), false, out var kind) || kind == CalibrationBoardKind.Chessboard || !Enum.IsDefined(kind))
                {
                    throw new InvalidDataException("校正板種類無效。");
                }
                model = model with { BoardKind = kind, MarkerMillimeters = Double(board, "MarkerMillimeters"), Dictionary = int.Parse(Get(board, "Dictionary"), NumberStyles.Integer, CultureInfo.InvariantCulture) };
            }
            var metricNode  = payload.Element("MetricScale");
            var fixtureNode = payload.Element("FixtureFrame");
            var metric      = metricNode is null ? null : new MetricScale(Double(metricNode,    "MillimetersPerPixel"), Double(metricNode, "KnownLengthMillimeters"), Double(metricNode, "MeasuredLengthPixels"), (string?)metricNode.Element("Note"));
            var fixture     = fixtureNode is null ? null : new FixtureFrame(Double(fixtureNode, "OriginXPixels"), Double(fixtureNode,      "OriginYPixels"), (string?)fixtureNode.Element("Note"));
            return new CalibrationVersion(Guid.ParseExact(Get(payload, "Id"), "N"), Int("Version"), Get(payload, "Name"), Get(payload, "Actor"), Date("CreatedUtc"), Date("ExpiresUtc"), model, samples, metric, fixture);
        }
    }
}
