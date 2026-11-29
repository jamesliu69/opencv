using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro;

internal sealed record CalibrationSample(string FileName, string Sha256, double ErrorPx);
internal sealed record CalibrationVersion(Guid Id, int Version, string Name, string Actor,
    DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc, CalibrationModel Model, CalibrationSample[] Samples)
{
    internal void RequireApplicable(VisionImage image, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (now < CreatedUtc || now >= ExpiresUtc)
            throw new InvalidOperationException("校正尚未生效或已過期，請重新校正。");
        if (image.BitDepth != 8 || image.Width != Model.Width || image.Height != Model.Height)
            throw new InvalidDataException("影像位元深度或尺寸與校正版本不符。");
        NativeCalibration.Validate(Model);
    }

    internal VisionImage Undistort(VisionImage image, DateTimeOffset now)
    {
        RequireApplicable(image, now);
        return NativeCalibration.Undistort(image, Model);
    }
}

/// <summary>Immutable, checksummed calibration snapshots; new versions never overwrite old ones.</summary>
internal sealed class CalibrationRepository
{
    private const long MaxDocumentBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string _root;

    internal CalibrationRepository(string directory)
    {
        _root = Path.GetFullPath(directory);
    }

    internal IReadOnlyList<CalibrationVersion> List()
    {
        if (!Directory.Exists(_root)) return [];
        var items = new List<CalibrationVersion>();
        foreach (string directory in Directory.EnumerateDirectories(_root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out Guid id) || id == Guid.Empty)
                throw new InvalidDataException("校正目錄名稱無效。");
            foreach (string path in Directory.EnumerateFiles(directory, "*.xml"))
            {
                if (!int.TryParse(Path.GetFileNameWithoutExtension(path), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int version) || version <= 0)
                    throw new InvalidDataException("校正版本檔名無效。");
                items.Add(Load(id, version));
            }
        }
        return items.OrderBy(x => x.Name, StringComparer.CurrentCulture).ThenBy(x => x.Id)
            .ThenByDescending(x => x.Version).ToArray();
    }

    internal CalibrationVersion Publish(Guid id, string name, string actor, DateTimeOffset createdUtc,
        DateTimeOffset expiresUtc, CalibrationModel model, CalibrationSample[] samples)
    {
        if (id == Guid.Empty) throw new ArgumentException("校正識別碼不可為空。", nameof(id));
        var directory = Path.Combine(_root, id.ToString("N"));
        var draft = new CalibrationVersion(id, 1, name, actor, createdUtc.ToUniversalTime(),
            expiresUtc.ToUniversalTime(), model, samples);
        Validate(draft);
        Directory.CreateDirectory(directory);
        using var lease = new FileStream(Path.Combine(directory, ".publish.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        int latest = 0;
        foreach (string path in Directory.EnumerateFiles(directory, "*.xml"))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(path), NumberStyles.None,
                CultureInfo.InvariantCulture, out int version) || version <= 0)
                throw new InvalidDataException("校正版本檔名無效。");
            _ = Load(id, version);
            latest = Math.Max(latest, version);
        }
        var snapshot = draft with { Version = checked(latest + 1) };
        XElement payload = Payload(snapshot);
        var envelope = new XElement("CalibrationEnvelope", new XAttribute("sha256", Hash(payload)), payload);
        // The existing atomic writer flushes, rereads and verifies the temporary file before moving it.
        RecipeRepository.WriteAtomic(PathFor(id, snapshot.Version), Encode(envelope), replace: false);
        return Load(id, snapshot.Version);
    }

    internal CalibrationVersion Load(Guid id, int version)
    {
        if (id == Guid.Empty || version <= 0) throw new ArgumentException("校正識別碼或版本無效。");
        using var stream = new FileStream(PathFor(id, version), FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > MaxDocumentBytes) throw new InvalidDataException("校正檔案大小無效。");
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxDocumentBytes
        });
        XElement envelope = XElement.Load(reader, LoadOptions.PreserveWhitespace);
        if (envelope.Name != "CalibrationEnvelope" || envelope.Attributes().Count() != 1 ||
            envelope.Elements().Count() != 1 || envelope.Element("Payload") is not { } payload ||
            (string?)envelope.Attribute("sha256") is not { } sha || sha != Hash(payload))
            throw new InvalidDataException("校正 SHA-256 或 XML 格式驗證失敗。");
        var result = Parse(payload);
        Validate(result);
        if (result.Id != id || result.Version != version || Hash(Payload(result)) != sha)
            throw new InvalidDataException("校正識別碼、版本或標準化內容不符。");
        return result;
    }

    private string PathFor(Guid id, int version) => Path.Combine(_root, id.ToString("N"),
        version.ToString("D8", CultureInfo.InvariantCulture) + ".xml");

    internal static void Validate(CalibrationVersion value)
    {
        NativeCalibration.Validate(value.Model);
        if (value.Id == Guid.Empty || value.Version <= 0 ||
            string.IsNullOrWhiteSpace(value.Name) || value.Name.Length > 200 ||
            string.IsNullOrWhiteSpace(value.Actor) || value.Actor.Length > 128 ||
            value.CreatedUtc.Offset != TimeSpan.Zero || value.ExpiresUtc.Offset != TimeSpan.Zero ||
            value.ExpiresUtc <= value.CreatedUtc ||
            value.Samples is null || value.Samples.Length != value.Model.ViewErrors.Length)
            throw new InvalidDataException("校正版本、日期或來源資料無效。");
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < value.Samples.Length; i++)
        {
            var sample = value.Samples[i];
            if (sample is null || string.IsNullOrWhiteSpace(sample.FileName) || sample.FileName.Length > 255 ||
                sample.FileName != Path.GetFileName(sample.FileName) || sample.FileName is "." or ".." ||
                sample.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                sample.Sha256 is null || sample.Sha256.Length != 64 ||
                sample.Sha256.Any(c => !char.IsAsciiHexDigitUpper(c)) || !hashes.Add(sample.Sha256) ||
                sample.ErrorPx != value.Model.ViewErrors[i])
                throw new InvalidDataException("校正樣本識別、雜湊或重投影誤差無效。");
        }
    }

    private static byte[] Encode(XElement element) => Utf8.GetBytes(element.ToString(SaveOptions.DisableFormatting));
    private static string Hash(XElement element) => Convert.ToHexString(SHA256.HashData(Encode(element)));
    private static XElement Number(string name, double value) => new(name, value.ToString("R", CultureInfo.InvariantCulture));
    private static XElement Values(string name, double[] values) => new(name, values.Select(x => Number("Value", x)));

    internal static XElement Payload(CalibrationVersion value) => new("Payload",
        new XAttribute("format", 1), new XElement("Id", value.Id.ToString("N")),
        new XElement("Version", value.Version), new XElement("Name", value.Name),
        new XElement("Actor", value.Actor),
        new XElement("CreatedUtc", value.CreatedUtc.ToString("O", CultureInfo.InvariantCulture)),
        new XElement("ExpiresUtc", value.ExpiresUtc.ToString("O", CultureInfo.InvariantCulture)),
        new XElement("Width", value.Model.Width), new XElement("Height", value.Model.Height),
        new XElement("Columns", value.Model.Columns), new XElement("Rows", value.Model.Rows),
        Number("SquareMillimeters", value.Model.SquareMillimeters),
        value.Model.BoardKind == CalibrationBoardKind.Chessboard ? null : new XElement("Board",
            new XElement("Kind", value.Model.BoardKind), Number("MarkerMillimeters", value.Model.MarkerMillimeters),
            new XElement("Dictionary", value.Model.Dictionary)),
        Values("CameraMatrix", value.Model.Matrix), Values("Distortion", value.Model.Distortion),
        Number("RmsPx", value.Model.Rms),
        new XElement("Samples", value.Samples.Select(x => new XElement("Sample",
            new XElement("FileName", x.FileName), new XElement("Sha256", x.Sha256), Number("ErrorPx", x.ErrorPx)))));

    internal static CalibrationVersion Parse(XElement payload)
    {
        string Get(XElement node, string key) => (string?)node.Element(key) ?? throw new InvalidDataException("缺少校正欄位：" + key);
        int Int(string key) => int.Parse(Get(payload, key), NumberStyles.Integer, CultureInfo.InvariantCulture);
        double Double(XElement node, string key) => double.Parse(Get(node, key), NumberStyles.Float, CultureInfo.InvariantCulture);
        double[] Vector(string key) => (payload.Element(key) ?? throw new InvalidDataException("缺少 " + key))
            .Elements("Value").Select(e => double.Parse(e.Value, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
        DateTimeOffset Date(string key) => DateTimeOffset.ParseExact(Get(payload, key), "O", CultureInfo.InvariantCulture);
        if ((int?)payload.Attribute("format") != 1) throw new InvalidDataException("未知校正格式。");
        var samples = (payload.Element("Samples") ?? throw new InvalidDataException("缺少校正樣本。"))
            .Elements("Sample").Select(e => new CalibrationSample(Get(e, "FileName"), Get(e, "Sha256"), Double(e, "ErrorPx"))).ToArray();
        var model = new CalibrationModel(Int("Width"), Int("Height"), Int("Columns"), Int("Rows"),
            Double(payload, "SquareMillimeters"), Vector("CameraMatrix"), Vector("Distortion"),
            Double(payload, "RmsPx"), samples.Select(s => s.ErrorPx).ToArray());
        if (payload.Element("Board") is { } board)
        {
            if (!Enum.TryParse<CalibrationBoardKind>(Get(board, "Kind"), false, out var kind) ||
                kind == CalibrationBoardKind.Chessboard || !Enum.IsDefined(kind))
                throw new InvalidDataException("校正板種類無效。");
            model = model with
            {
                BoardKind = kind, MarkerMillimeters = Double(board, "MarkerMillimeters"),
                Dictionary = int.Parse(Get(board, "Dictionary"), NumberStyles.Integer, CultureInfo.InvariantCulture)
            };
        }
        return new CalibrationVersion(Guid.ParseExact(Get(payload, "Id"), "N"), Int("Version"),
            Get(payload, "Name"), Get(payload, "Actor"), Date("CreatedUtc"), Date("ExpiresUtc"), model, samples);
    }
}
