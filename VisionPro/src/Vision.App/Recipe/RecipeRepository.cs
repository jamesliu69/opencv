using System.Security.Cryptography;
using System.Text.Json;

namespace VisionPro;

/// <summary>以單一原子檔案保存完整配方及基準圖；發布版本不可覆寫。</summary>
internal sealed class RecipeRepository
{
    private const int SchemaVersion = 1;
    internal const int MaxEncodedBytes = 128 * 1024 * 1024;
    private readonly string _root;
    private sealed record Payload(int SchemaVersion, Recipe Recipe, byte[]? GoldenSample);
    private sealed record Envelope(string Sha256, byte[] Payload);

    internal RecipeRepository(string root)
    {
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    internal void SaveDraft(Recipe recipe, byte[]? golden)
    {
        Validate(recipe, golden, false);
        Directory.CreateDirectory(DraftDirectory);
        WriteAtomic(DraftPath(recipe.Id), Encode(recipe, golden), true);
    }

    internal PublishedRecipe LoadDraft(Guid id) => Read(DraftPath(id), false, id);

    internal IReadOnlyList<PublishedRecipe> ListDrafts() => Directory.Exists(DraftDirectory)
        ? Directory.EnumerateFiles(DraftDirectory, "*.json").Select(path =>
            Read(path, false, Guid.Parse(Path.GetFileNameWithoutExtension(path))))
            .OrderBy(x => x.Recipe.Product, StringComparer.CurrentCulture).ToArray()
        : [];

    internal PublishedRecipe Publish(Recipe recipe, byte[]? golden)
    {
        Validate(recipe, golden, true);
        if (golden is not null)
        {
            using var image = NativeInspector.Open(golden);
            foreach (var tool in recipe.Tools.Where(x => x.Enabled && x.Kind == ToolKind.GoldenDifference))
            {
                if (tool.Region is { } region && !region.Fits(image.Width, image.Height))
                    throw new ArgumentException($"工具「{tool.Name}」檢區超出基準圖。");
                if (tool.Threshold > (image.BitDepth == 16 ? 65535 : 255))
                    throw new ArgumentException($"工具「{tool.Name}」門檻超過基準圖位元深度。");
            }
        }
        string directory = PublishedDirectory(recipe.Id);
        Directory.CreateDirectory(directory);
        // FileShare.None 序列化同一配方的跨程序發布；CreateNew + Move 避免覆寫已發布版本。
        using var publishLock = new FileStream(Path.Combine(directory, ".publish.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        int latest = Directory.EnumerateFiles(directory, "*.json")
            .Select(path => int.Parse(Path.GetFileNameWithoutExtension(path), System.Globalization.CultureInfo.InvariantCulture))
            .DefaultIfEmpty(0).Max();
        var next = recipe with { Version = checked(latest + 1) };
        string path = PublishedPath(next.Id, next.Version);
        WriteAtomic(path, Encode(next, golden), false);
        return Read(path, true, next.Id, next.Version);
    }

    internal PublishedRecipe LoadPublished(Guid id, int version)
    {
        if (version < 1) throw new ArgumentOutOfRangeException(nameof(version));
        return Read(PublishedPath(id, version), true, id, version);
    }

    internal IReadOnlyList<PublishedRecipe> ListPublished()
    {
        string parent = Path.Combine(_root, "published");
        if (!Directory.Exists(parent)) return [];
        return Directory.EnumerateDirectories(parent)
            .SelectMany(directory =>
            {
                Guid id = Guid.Parse(Path.GetFileName(directory));
                return Directory.EnumerateFiles(directory, "*.json").Select(path =>
                    Read(path, true, id, int.Parse(Path.GetFileNameWithoutExtension(path),
                        System.Globalization.CultureInfo.InvariantCulture)));
            })
            .OrderBy(x => x.Recipe.Product, StringComparer.CurrentCulture)
            .ThenByDescending(x => x.Recipe.Version).ToArray();
    }

    internal static void VerifySnapshot(PublishedRecipe snapshot, bool production)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (production && !snapshot.IsPublished)
            throw new InvalidOperationException("量產必須使用已發布的配方版本。");
        Validate(snapshot.Recipe, snapshot.GoldenSample, true);
        if (!string.Equals(snapshot.Hash, Hash(SerializePayload(snapshot.Recipe, snapshot.GoldenSample)),
                StringComparison.Ordinal))
            throw new InvalidDataException("配方快照完整性驗證失敗。");
    }

    internal static PublishedRecipe CreatePreview(Recipe recipe, byte[]? golden)
    {
        Validate(recipe, golden, true);
        byte[] payload = SerializePayload(recipe, golden);
        var copy = JsonSerializer.Deserialize<Payload>(payload, VisionJson.Options)
            ?? throw new InvalidDataException("配方快照無效。");
        return new(copy.Recipe, Hash(payload), copy.GoldenSample);
    }

    internal static void Validate(Recipe recipe, byte[]? golden, bool ready)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        if (recipe.Id == Guid.Empty || recipe.Version < 1 || string.IsNullOrWhiteSpace(recipe.Product) ||
            recipe.Product.Length > 200 || recipe.PartNumber is null || recipe.PartNumber.Length > 100 ||
            recipe.Tools is null || recipe.Tools.Length > 256)
            throw new ArgumentException("請填寫有效產品名稱、料號及配方資訊（最多 256 個工具）。");
        if (golden is { Length: 0 or > MaxEncodedBytes })
            throw new ArgumentException("基準圖檔案不可為空或超過 128 MiB。");
        if (ready && !recipe.Tools.Any(t => t is { Enabled: true }))
            throw new ArgumentException("至少啟用一個檢測工具。");
        var ids = new HashSet<Guid>();
        foreach (var t in recipe.Tools)
        {
            if (t is null || t.Id == Guid.Empty || !ids.Add(t.Id) ||
                string.IsNullOrWhiteSpace(t.Name) || t.Name.Length > 100 ||
                !Enum.IsDefined(t.Kind) || !Enum.IsDefined(t.Alignment) || !Enum.IsDefined(t.Morphology) ||
                t.Threshold is < 0 or > 65535 || t.MinArea < 1 || t.MinCount < 0 ||
                (t.MaxCount != -1 && t.MaxCount < t.MinCount) ||
                (t.MaxItemArea != -1 && t.MaxItemArea < t.MinArea) ||
                t.KernelSize is < 3 or > 31 || t.KernelSize % 2 != 1 ||
                (t.Region is { } r && !r.Fits(int.MaxValue, int.MaxValue)) ||
                (t.Kind != ToolKind.GoldenDifference && t.Alignment != AlignmentMode.Fixed))
                throw new ArgumentException($"工具「{t?.Name}」的設定無效。請檢查 ROI、門檻、面積、件數與配準。");
            if (ready && t.Enabled && t.Kind == ToolKind.GoldenDifference && golden is null)
                throw new ArgumentException($"工具「{t.Name}」需要基準圖。");
        }
    }

    private string DraftDirectory => Path.Combine(_root, "drafts");
    private string DraftPath(Guid id) => Path.Combine(DraftDirectory, $"{id:N}.json");
    private string PublishedDirectory(Guid id) => Path.Combine(_root, "published", id.ToString("N"));
    private string PublishedPath(Guid id, int version) => Path.Combine(PublishedDirectory(id), $"{version:D8}.json");
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] SerializePayload(Recipe recipe, byte[]? golden) =>
        JsonSerializer.SerializeToUtf8Bytes(new Payload(SchemaVersion, recipe, golden), VisionJson.Options);

    private static byte[] Encode(Recipe recipe, byte[]? golden)
    {
        byte[] payload = SerializePayload(recipe, golden);
        return JsonSerializer.SerializeToUtf8Bytes(new Envelope(Hash(payload), payload), VisionJson.Options);
    }

    private static PublishedRecipe Read(string path, bool published, Guid id, int? version = null)
    {
        // 兩層 Base64 的封裝允許跨機搬移，不依賴來源路徑；限制解碼前檔案大小。
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 240L * 1024 * 1024)
            throw new InvalidDataException("配方檔案超過大小限制。");
        var envelope = JsonSerializer.Deserialize<Envelope>(stream, VisionJson.Options);
        if (envelope?.Payload is null || !string.Equals(envelope.Sha256, Hash(envelope.Payload), StringComparison.Ordinal))
            throw new InvalidDataException("配方 SHA-256 驗證失敗。");
        var payload = JsonSerializer.Deserialize<Payload>(envelope.Payload, VisionJson.Options);
        if (payload is null || payload.SchemaVersion != SchemaVersion || payload.Recipe is null ||
            payload.Recipe.Id != id || (version.HasValue && payload.Recipe.Version != version.Value))
            throw new InvalidDataException("配方 Schema、識別碼或版本不符。");
        Validate(payload.Recipe, payload.GoldenSample, published);
        // 強制 canonical JSON，避免非標準表示造成執行時雜湊不一致。
        if (!envelope.Payload.AsSpan().SequenceEqual(SerializePayload(payload.Recipe, payload.GoldenSample)))
            throw new InvalidDataException("配方不是有效的標準化快照。");
        return new(payload.Recipe, envelope.Sha256, payload.GoldenSample) { IsPublished = published };
    }

    internal static void WriteAtomic(string path, byte[] bytes, bool replace)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporary, path, replace);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
