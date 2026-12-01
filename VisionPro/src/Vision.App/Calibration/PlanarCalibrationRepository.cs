using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>同一影像平面、相同光學配置與解析度的不可變校正版本。</summary>
    internal sealed class PlanarCalibrationVersion
    {
        private readonly PlanarStandard[] _standards;

        internal PlanarCalibrationVersion(Guid id, int version, string name, string actor, DateTimeOffset createdUtc, DateTimeOffset expiresUtc, PlanarImagePlane plane, string planeIdentity, PlanarModel model, double maximumRmsMm, PlanarStandard[] standards)
        {
            Id            = id;
            Version       = version;
            Name          = name;
            Actor         = actor;
            CreatedUtc    = createdUtc;
            ExpiresUtc    = expiresUtc;
            Plane         = plane;
            PlaneIdentity = planeIdentity;
            Model         = model ?? throw new ArgumentNullException(nameof(model));
            MaximumRmsMm  = maximumRmsMm;
            _standards    = (PlanarStandard[])standards.Clone();
        }

        internal Guid                   Id              { get; }
        internal int                    Version         { get; }
        internal string                 Name            { get; }
        internal string                 Actor           { get; }
        internal DateTimeOffset         CreatedUtc      { get; }
        internal DateTimeOffset         ExpiresUtc      { get; }
        internal PlanarImagePlane       Plane           { get; }
        internal string                 PlaneIdentity   { get; }
        internal PlanarModel            Model           { get; }
        internal double                 MaximumRmsMm    { get; }
        internal PlanarStandard[]       Standards       { get => (PlanarStandard[])_standards.Clone(); }
        internal PlanarStandardResult[] StandardResults { get => _standards.Select(Model.Verify).ToArray(); }
        internal string                 Sha256          { get => PlanarCalibrationRepository.Hash(PlanarCalibrationRepository.Payload(this)); }

        internal void RequireApplicable(VisionImage image, DateTimeOffset now, PlanarImagePlane plane, string planeIdentity)
        {
            ArgumentNullException.ThrowIfNull(image);

            if(now < CreatedUtc || now >= ExpiresUtc)
            {
                throw new InvalidOperationException("平面校正未生效或已過期。");
            }

            if(image.Width != Model.Width || image.Height != Model.Height || plane != Plane || !string.Equals(planeIdentity, PlaneIdentity, StringComparison.Ordinal))
            {
                throw new InvalidDataException("影像解析度、影像平面或光學配置識別與平面校正不符。");
            }
        }

        // 呼叫端需先 RequireApplicable；本組操作仍限制在校正凸包內。
        internal PlanarPoint Map(PlanarPoint      pixel)                     => Model.Map(pixel);
        internal double      Distance(PlanarPoint first, PlanarPoint second) => Model.Distance(first, second);
        internal double      Area(PlanarPoint[]   polygon) => Model.Area(polygon);
    }

    /// <summary>獨立平面校正版本；UTF-8 XML、SHA-256、不可覆寫及重算真值驗證。</summary>
    internal sealed class PlanarCalibrationRepository
    {
        private const           int          MaximumDocumentBytes = 1024 * 1024;
        private static readonly UTF8Encoding Utf8                 = new(false, true);
        private readonly        string       _root;

        internal PlanarCalibrationRepository(string directory) => _root = Path.GetFullPath(directory);

        internal IReadOnlyList<PlanarCalibrationVersion> List()
        {
            if(!Directory.Exists(_root))
            {
                return [];
            }
            var items = new List<PlanarCalibrationVersion>();

            foreach(string directory in Directory.EnumerateDirectories(_root))
            {
                if(!Guid.TryParseExact(Path.GetFileName(directory), "N", out Guid id) || id == Guid.Empty)
                {
                    throw new InvalidDataException("平面校正資料夾識別無效。");
                }

                foreach(string path in Directory.EnumerateFiles(directory, "*.xml"))
                    items.Add(Load(id, ParseVersionName(path)));
            }
            return items.OrderBy(x => x.Name, StringComparer.CurrentCulture).ThenBy(x => x.Id).ThenByDescending(x => x.Version).ToArray();
        }

        internal PlanarCalibrationVersion Publish(Guid id, string name, string actor, DateTimeOffset createdUtc, DateTimeOffset expiresUtc, PlanarImagePlane plane, string planeIdentity, PlanarModel model, double maximumRmsMm, PlanarStandard[] standards)
        {
            var directory = Path.Combine(_root, id.ToString("N"));
            var draft     = new PlanarCalibrationVersion(id, 1, name, actor, createdUtc.ToUniversalTime(), expiresUtc.ToUniversalTime(), plane, planeIdentity, model, maximumRmsMm, standards);
            Validate(draft);
            Directory.CreateDirectory(directory);
            using var lease  = new FileStream(Path.Combine(directory, ".publish.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            int       latest = 0;

            foreach(string path in Directory.EnumerateFiles(directory, "*.xml"))
            {
                int version = ParseVersionName(path);
                _      = Load(id, version);
                latest = Math.Max(latest, version);
            }
            var      result   = new PlanarCalibrationVersion(id, checked(latest + 1), name, actor, draft.CreatedUtc, draft.ExpiresUtc, plane, planeIdentity, model, maximumRmsMm, draft.Standards);
            XElement payload  = Payload(result);
            var      envelope = new XElement("PlanarCalibrationEnvelope", new XAttribute("sha256", Hash(payload)), payload);
            RecipeRepository.WriteAtomic(PathFor(id, result.Version), Encode(envelope), replace: false);
            return Load(id, result.Version);
        }

        internal PlanarCalibrationVersion Load(Guid id, int version)
        {
            if(id == Guid.Empty || version <= 0)
            {
                throw new ArgumentException("平面校正識別或版本無效。");
            }
            using var stream = new FileStream(PathFor(id, version), FileMode.Open, FileAccess.Read, FileShare.Read);

            if(stream.Length is <= 0 or > MaximumDocumentBytes)
            {
                throw new InvalidDataException("平面校正文件大小無效。");
            }
            using var reader   = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumDocumentBytes });
            var       envelope = XElement.Load(reader, LoadOptions.PreserveWhitespace);

            if(envelope.Name != "PlanarCalibrationEnvelope" || envelope.Attributes().Count() != 1 || envelope.Elements().Count() != 1 || envelope.Element("Payload") is not { } payload || (string?)envelope.Attribute("sha256") is not { } sha || Hash(payload) != sha)
            {
                throw new InvalidDataException("平面校正 XML 或 SHA-256 不符。");
            }
            var result = Parse(payload);

            if(result.Id != id || result.Version != version || result.Sha256 != sha)
            {
                throw new InvalidDataException("平面校正識別、版本或標準化內容不符。");
            }
            return result;
        }

        internal static void Validate(PlanarCalibrationVersion value)
        {
            ArgumentNullException.ThrowIfNull(value);

            if(value.Id == Guid.Empty || value.Version <= 0 || string.IsNullOrWhiteSpace(value.Name) || value.Name.Length > 200 || string.IsNullOrWhiteSpace(value.Actor) || value.Actor.Length > 128 || string.IsNullOrWhiteSpace(value.PlaneIdentity) || value.PlaneIdentity.Length > 256 || !Enum.IsDefined(value.Plane) || (value.Plane == PlanarImagePlane.Undistorted && (value.PlaneIdentity.Length != 64 || !value.PlaneIdentity.All(char.IsAsciiHexDigitUpper))) || value.CreatedUtc.Offset != TimeSpan.Zero || value.ExpiresUtc.Offset != TimeSpan.Zero || value.ExpiresUtc <= value.CreatedUtc || !double.IsFinite(value.MaximumRmsMm) || value.MaximumRmsMm <= 0 || value.Model.RmsMm > value.MaximumRmsMm || value.Standards.Length is < 1 or > 100)
            {
                throw new InvalidDataException("平面校正版本、影像平面、日期或 RMS 允收規格無效。");
            }
            value.Model.VerifyFit();
            var ids = new HashSet<string>(StringComparer.Ordinal);

            foreach(var result in value.StandardResults)
                if(!ids.Add(result.Standard.Id) || !result.Passed)
                {
                    throw new InvalidDataException("獨立標準件識別重複或量測超出允收差。");
                }
        }

        private string PathFor(Guid id, int version) => Path.Combine(_root, id.ToString("N"), version.ToString("D8", CultureInfo.InvariantCulture) + ".xml");

        private static int ParseVersionName(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);

            if(!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version <= 0 || name != version.ToString("D8", CultureInfo.InvariantCulture))
            {
                throw new InvalidDataException("平面校正版本檔名無效。");
            }
            return version;
        }

        private static  byte[] Encode(XElement node)    => Utf8.GetBytes(node.ToString(SaveOptions.DisableFormatting));
        internal static string Hash(XElement   payload) => Convert.ToHexString(SHA256.HashData(Encode(payload)));

        private static XElement Number(string name, double value) => new(name, value.ToString("R", CultureInfo.InvariantCulture));

        private static XElement Point(string name, PlanarPoint p) => new(name, Number("X", p.X), Number("Y", p.Y));

        internal static XElement Payload(PlanarCalibrationVersion value) => new("Payload", new XAttribute("format", 1), new XElement("Id", value.Id.ToString("N")), new XElement("Version", value.Version), new XElement("Name", value.Name), new XElement("Actor", value.Actor), new XElement("CreatedUtc", value.CreatedUtc.ToString("O", CultureInfo.InvariantCulture)), new XElement("ExpiresUtc", value.ExpiresUtc.ToString("O", CultureInfo.InvariantCulture)), new XElement("Plane", value.Plane.ToString()), new XElement("PlaneIdentity", value.PlaneIdentity), new XElement("Width", value.Model.Width), new XElement("Height", value.Model.Height), new XElement("Homography", value.Model.Matrix.Select(x => Number("Value", x))), Number("RmsMm", value.Model.RmsMm), Number("MaximumErrorMm", value.Model.MaximumErrorMm), Number("MaximumRmsMm", value.MaximumRmsMm), new XElement("Correspondences", value.Model.Points.Select(p => new XElement("Pair", Point("Pixel", p.Pixel), Point("World", p.World)))), new XElement("Standards", value.StandardResults.Select(result => new XElement("Standard", new XElement("Id", result.Standard.Id), Point("Start", result.Standard.StartPixel), Point("End", result.Standard.EndPixel), Number("KnownMm", result.Standard.KnownMm), Number("ToleranceMm", result.Standard.ToleranceMm), Number("MeasuredMm", result.MeasuredMm)))));

        internal static PlanarCalibrationVersion Parse(XElement payload)
        {
            XElement       Node(XElement   e, string name) => e.Element(name) ?? throw new InvalidDataException("缺少平面校正欄位：" + name);
            string         Text(XElement   e, string name) => Node(e, name).Value;
            double         Double(XElement e, string name) => double.Parse(Text(e, name), NumberStyles.Float, CultureInfo.InvariantCulture);
            int            Int(string      name) => int.Parse(Text(payload,                 name), NumberStyles.None, CultureInfo.InvariantCulture);
            DateTimeOffset Date(string     name) => DateTimeOffset.ParseExact(Text(payload, name), "O", CultureInfo.InvariantCulture);

            PlanarPoint ReadPoint(XElement e, string name)
            {
                var node = Node(e, name);
                return new PlanarPoint(Double(node, "X"), Double(node, "Y"));
            }

            if(payload.Name != "Payload" || (int?)payload.Attribute("format") != 1)
            {
                throw new InvalidDataException("未知平面校正 XML 格式。");
            }
            var points    = Node(payload, "Correspondences").Elements("Pair").Select(e => new PlanarCorrespondence(ReadPoint(e, "Pixel"), ReadPoint(e, "World"))).ToArray();
            var matrix    = Node(payload, "Homography").Elements("Value").Select(e => double.Parse(e.Value, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
            var model     = new PlanarModel(Int("Width"), Int("Height"), matrix, Double(payload, "RmsMm"), Double(payload, "MaximumErrorMm"), points);
            var standards = Node(payload, "Standards").Elements("Standard").Select(e => new PlanarStandard(Text(e, "Id"), ReadPoint(e, "Start"), ReadPoint(e, "End"), Double(e, "KnownMm"), Double(e, "ToleranceMm"))).ToArray();
            var value     = new PlanarCalibrationVersion(Guid.ParseExact(Text(payload, "Id"), "N"), Int("Version"), Text(payload, "Name"), Text(payload, "Actor"), Date("CreatedUtc"), Date("ExpiresUtc"), Enum.Parse<PlanarImagePlane>(Text(payload, "Plane")), Text(payload, "PlaneIdentity"), model, Double(payload, "MaximumRmsMm"), standards);
            Validate(value);

            // 重建整份標準化 payload；未知欄位、重複欄位、量測值篡改均不接受。
            if(Hash(payload) != value.Sha256)
            {
                throw new InvalidDataException("平面校正 XML 不是標準化內容。");
            }
            return value;
        }
    }
}
