using System.Security.Cryptography;
using System.Xml.Linq;

namespace VisionPro;

/// <summary>以單一原子檔案保存完整配方及基準圖；發布版本不可覆寫。</summary>
internal sealed class RecipeRepository
{
    internal const int MaxEncodedBytes = 128 * 1024 * 1024;
    private readonly string _root;
    /// <summary>提供發布與已發布載入時解析配方校正參照的存放區。</summary>
    private readonly CalibrationRepository? _calibrations;

    /// <summary>建立配方存放區，並可選擇設定供發布及載入解析的校正存放區。</summary>
    internal RecipeRepository(string root, CalibrationRepository? calibrations = null)
    {
        _root = Path.GetFullPath(root);
        _calibrations = calibrations;
        Directory.CreateDirectory(_root);
    }

    internal void SaveDraft(Recipe recipe, byte[]? golden)
    {
        Validate(recipe, golden, false);
        Directory.CreateDirectory(DraftDirectory);
        WriteAtomic(DraftPath(recipe.Id), Encode(recipe, golden), true);
    }

    internal PublishedRecipe LoadDraft(Guid id) => Read(DraftPath(id), false, id);

    internal IReadOnlyList<RecipeSummary> ListDrafts() => Directory.Exists(DraftDirectory)
        ? Directory.EnumerateFiles(DraftDirectory, "*.xml").Select(path =>
            Summarize(Read(path, false, Guid.Parse(Path.GetFileNameWithoutExtension(path)))))
            .OrderBy(x => x.Product, StringComparer.CurrentCulture).ToArray()
        : [];

    /// <summary>驗證所有 ROI 與綁定校正，再以不可覆寫版本發布配方與基準圖。</summary>
    internal PublishedRecipe Publish(Recipe recipe, byte[]? golden)
    {
        Validate(recipe, golden, true);
        if (golden is not null)
        {
            using var image = NativeInspector.Open(golden);
            foreach (var tool in recipe.Tools.Where(x => x.Enabled && (x.Kind is ToolKind.GoldenDifference or ToolKind.TemplateLocation)))
            {
                if (tool.Kind == ToolKind.TemplateLocation &&
                    !tool.Template!.ReferenceRegion.Fits(image.Width, image.Height))
                    throw new ArgumentException($"工具「{tool.Name}」檢區超出基準圖。");
                if (tool.Kind == ToolKind.GoldenDifference)
                    foreach (var region in tool.Regions ?? (tool.Region is { } single ? [single] : []))
                        if (!region.Fits(image.Width, image.Height))
                            throw new ArgumentException($"工具「{tool.Name}」檢區超出基準圖。");
                if (tool.Kind == ToolKind.GoldenDifference && tool.Threshold > (image.BitDepth == 16 ? 65535 : 255))
                    throw new ArgumentException($"工具「{tool.Name}」門檻超過基準圖位元深度。");
            }
        }
        string directory = PublishedDirectory(recipe.Id);
        Directory.CreateDirectory(directory);
        // FileShare.None 序列化同一配方的跨程序發布；CreateNew + Move 避免覆寫已發布版本。
        using var publishLock = new FileStream(Path.Combine(directory, ".publish.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        int latest = Directory.EnumerateFiles(directory, "*.xml")
            .Select(path => int.Parse(Path.GetFileNameWithoutExtension(path), System.Globalization.CultureInfo.InvariantCulture))
            .DefaultIfEmpty(0).Max();
        var next = recipe with { Version = checked(latest + 1) };
        string path = PublishedPath(next.Id, next.Version);
        XElement payload = RecipeXml.CreatePayload(next, golden);
        var candidate = new PublishedRecipe(next, Hash(RecipeXml.Serialize(payload)), golden?.ToArray())
            { IsPublished = true };
        candidate = ResolveCalibration(candidate, DateTimeOffset.UtcNow);
        WriteAtomic(path, Encode(next, golden), false);
        // 回讀驗證寫出的檔案為標準化快照（LoadPublished 日後才讀得回來），再附上已解析的校正。
        return Read(path, true, next.Id, next.Version) with { Calibration = candidate.Calibration };
    }

    /// <summary>載入已發布配方，並在有參照時解析有效的校正快照。</summary>
    internal PublishedRecipe LoadPublished(Guid id, int version)
    {
        if (version < 1) throw new ArgumentOutOfRangeException(nameof(version));
        return ResolveCalibration(Read(PublishedPath(id, version), true, id, version), DateTimeOffset.UtcNow);
    }

    internal IReadOnlyList<RecipeSummary> ListPublished()
    {
        string parent = Path.Combine(_root, "published");
        if (!Directory.Exists(parent)) return [];
        return Directory.EnumerateDirectories(parent)
            .SelectMany(directory =>
            {
                Guid id = Guid.Parse(Path.GetFileName(directory));
                return Directory.EnumerateFiles(directory, "*.xml").Select(path =>
                    Summarize(Read(path, true, id, int.Parse(Path.GetFileNameWithoutExtension(path),
                        System.Globalization.CultureInfo.InvariantCulture))));
            })
            .OrderBy(x => x.Product, StringComparer.CurrentCulture)
            .ThenByDescending(x => x.Version).ToArray();
    }

    private static RecipeSummary Summarize(PublishedRecipe item) =>
        new(item.Recipe.Id, item.Recipe.Version, item.Recipe.Product, item.Recipe.PartNumber);

    internal void ExportPublished(Guid id, int version, string destinationPath)
    {
        string path = Path.GetFullPath(destinationPath);
        if (!string.Equals(Path.GetExtension(path), ".vrecipe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("配方匯出副檔名須為 .vrecipe。");
        var published = LoadPublished(id, version);
        WriteAtomic(path, Encode(published.Recipe, published.GoldenSample), false);
    }

    internal PublishedRecipe ImportDraft(string sourcePath, string actor)
    {
        var imported = Read(Path.GetFullPath(sourcePath), true, null);
        var now = DateTimeOffset.UtcNow;
        var recipe = imported.Recipe with
        {
            Id = Guid.NewGuid(), Version = 1,
            Tools = imported.Recipe.Tools.Select(t => t with { Id = Guid.NewGuid() }).ToArray(),
            CreatedBy = actor, CreatedAt = now, ModifiedBy = actor, ModifiedAt = now
        };
        SaveDraft(recipe, imported.GoldenSample);
        return LoadDraft(recipe.Id);
    }

    internal PublishedRecipe RestoreDraft(Guid id, int version, string actor, bool overwriteDraft = false)
    {
        var published = LoadPublished(id, version);
        var recipe = published.Recipe with { ModifiedBy = actor, ModifiedAt = DateTimeOffset.UtcNow };
        Validate(recipe, published.GoldenSample, false);
        Directory.CreateDirectory(DraftDirectory);
        WriteAtomic(DraftPath(id), Encode(recipe, published.GoldenSample), overwriteDraft);
        return LoadDraft(id);
    }

    internal static void VerifySnapshot(PublishedRecipe snapshot, bool production)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (production && !snapshot.IsPublished)
            throw new InvalidOperationException("量產必須使用已發布的配方版本。");
        Validate(snapshot.Recipe, snapshot.GoldenSample, true);
        if (!string.Equals(snapshot.Hash, Hash(RecipeXml.Serialize(RecipeXml.CreatePayload(snapshot.Recipe, snapshot.GoldenSample))),
                StringComparison.Ordinal))
            throw new InvalidDataException("配方快照完整性驗證失敗。");
    }

    internal static PublishedRecipe CreatePreview(Recipe recipe, byte[]? golden)
    {
        Validate(recipe, golden, true);
        XElement payload = RecipeXml.CreatePayload(recipe, golden);
        var copy = RecipeXml.ParsePayload(payload);
        return new(copy.Recipe, Hash(RecipeXml.Serialize(payload)), copy.GoldenSample);
    }

    /// <summary>驗證配方、各工具 ROI 清單與範圍、工具參數及選擇性校正參照。</summary>
    internal static void Validate(Recipe recipe, byte[]? golden, bool ready)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        if (recipe.Id == Guid.Empty || recipe.Version < 1 || string.IsNullOrWhiteSpace(recipe.Product) ||
            recipe.Product.Length > 200 || recipe.PartNumber is null || recipe.PartNumber.Length > 100 ||
            recipe.Tools is null || recipe.Tools.Length > 256)
            throw new ArgumentException("請填寫有效產品名稱、料號及配方資訊（最多 256 個工具）。");
        if (golden is { Length: 0 or > MaxEncodedBytes })
            throw new ArgumentException("基準圖檔案不可為空或超過 128 MiB。");
        if (recipe.CreatedBy is { Length: > 64 } || recipe.ModifiedBy is { Length: > 64 } ||
            (recipe.CreatedAt.HasValue && recipe.ModifiedAt.HasValue && recipe.CreatedAt > recipe.ModifiedAt))
            throw new ArgumentException("配方作者或時間欄位無效。");
        if (recipe.CalibrationReference is { } calibration &&
            (calibration.Id == Guid.Empty || calibration.Version <= 0))
            throw new ArgumentException("配方綁定的校正識別碼或版本無效。");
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
            if (t.Regions is { } regions)
            {
                if (regions.Count is < 2 or > 64 || t.Region != regions[0] ||
                    regions.Any(region => region is null || !region.Fits(int.MaxValue, int.MaxValue)))
                    throw new ArgumentException($"工具「{t.Name}」的 ROI 清單須有 2 至 64 個有效區域，且首項須與 Region 相同。");
                if (regions.Count > 1 && (t.Kind is ToolKind.Caliper or ToolKind.TemplateLocation))
                    throw new ArgumentException($"工具「{t.Name}」的類型目前不支援多 ROI。");
            }
            if (ready && t.Enabled && (t.Kind is ToolKind.GoldenDifference or ToolKind.TemplateLocation) && golden is null)
                throw new ArgumentException($"工具「{t.Name}」需要基準圖。");
            if (t.Kind == ToolKind.ImageQuality)
            {
                var q = t.Quality;
                if (q is null || q.BitDepth is not (8 or 16) ||
                    !double.IsFinite(q.MinMean) || !double.IsFinite(q.MaxMean) ||
                    !double.IsFinite(q.MinStdDev) || !double.IsFinite(q.MinLaplacianVariance) ||
                    q.MinMean < 0 || q.MaxMean < q.MinMean ||
                    q.MaxMean > (q.BitDepth == 8 ? 255 : 65535) ||
                    q.MinStdDev < 0 || q.MinStdDev > (q.BitDepth == 8 ? 255 : 65535) ||
                    q.MinLaplacianVariance < 0 || q.MinLaplacianVariance > 70000000000d)
                    throw new ArgumentException($"工具「{t.Name}」的品質位元深度或允收設定無效。");
            }
            else if (t.Quality is not null) throw new ArgumentException("品質設定與工具類型不符。");
            if (t.Kind == ToolKind.QrCode)
            {
                var q = t.Qr;
                if (q is null || q.MinDecoded is < 1 or > 1024 || q.MaxDecoded > 1024 ||
                    (q.MaxDecoded != -1 && q.MaxDecoded < q.MinDecoded) ||
                    q.ExpectedText is null || q.ExpectedText.Length > 4096 ||
                    (t.Regions ?? (t.Region is { } singleQrRegion ? [singleQrRegion] : []))
                        .Any(qrRegion => qrRegion.Width <= 20 || qrRegion.Height <= 20))
                    throw new ArgumentException($"工具「{t.Name}」的 QR 數量、文字或 ROI 設定無效。");
            }
            else if (t.Qr is not null) throw new ArgumentException("QR 設定與工具類型不符。");
            if (t.Kind == ToolKind.TemplateLocation)
            {
                var m = t.Template;
                if (m is null || m.ReferenceRegion is null ||
                    !m.ReferenceRegion.Fits(int.MaxValue, int.MaxValue) ||
                    !m.ReferenceRegion.Fits(16384, 16384) ||
                    m.ReferenceRegion.Width < 2 || m.ReferenceRegion.Height < 2 ||
                    !double.IsFinite(m.MinimumScore) || m.MinimumScore is < 0 or > 1 ||
                    !double.IsFinite(m.MinimumPeakGap) || m.MinimumPeakGap is <= 0 or > 2 ||
                    (t.Region is { } search && (search.Width < m.ReferenceRegion.Width ||
                        search.Height < m.ReferenceRegion.Height)))
                    throw new ArgumentException($"工具「{t.Name}」的模板範圍或相似度設定無效。");
            }
            else if (t.Template is not null) throw new ArgumentException("模板設定與工具類型不符。");
            if (t.Kind == ToolKind.Caliper)
            {
                var m = t.Caliper;
                if (m is null || !Enum.IsDefined(m.Axis) || !Enum.IsDefined(m.FirstPolarity) ||
                    !double.IsFinite(m.MinimumGradient) || m.MinimumGradient is <= 0 or > 65535 ||
                    !double.IsFinite(m.MinimumPx) || !double.IsFinite(m.MaximumPx) ||
                    m.MinimumPx < 0 || m.MaximumPx < m.MinimumPx || m.MaximumPx > 16384)
                    throw new ArgumentException($"工具「{t.Name}」的邊緣梯度或像素允收設定無效。");
            }
            else if (t.Caliper is not null) throw new ArgumentException("Caliper 設定與工具類型不符。");
        }
    }

    private string DraftDirectory => Path.Combine(_root, "drafts");
    private string DraftPath(Guid id) => Path.Combine(DraftDirectory, $"{id:N}.xml");
    private string PublishedDirectory(Guid id) => Path.Combine(_root, "published", id.ToString("N"));
    private string PublishedPath(Guid id, int version) => Path.Combine(PublishedDirectory(id), $"{version:D8}.xml");
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>為已發布配方載入其指定校正版本，或拒絕缺少校正存放區的綁定配方。</summary>
    private PublishedRecipe ResolveCalibration(PublishedRecipe snapshot, DateTimeOffset now)
    {
        if (snapshot.Recipe.CalibrationReference is null)
            return snapshot with { Calibration = null };
        if (_calibrations is null)
            throw new InvalidOperationException("配方綁定校正尚未解析；請設定校正存放區後再發布或載入。");
        return CalibrationBinding.Resolve(snapshot, _calibrations, now);
    }

    private static byte[] Encode(Recipe recipe, byte[]? golden)
    {
        XElement payload = RecipeXml.CreatePayload(recipe, golden);
        return RecipeXml.Serialize(new XElement("RecipeEnvelope",
            new XAttribute("sha256", Hash(RecipeXml.Serialize(payload))), payload));
    }

    private static PublishedRecipe Read(string path, bool published, Guid? id, int? version = null)
    {
        // XML 包含完整工具設定與 Base64 基準圖，不依賴來源路徑。
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > RecipeXml.MaxDocumentBytes)
            throw new InvalidDataException("配方檔案超過大小限制。");
        XElement envelope = RecipeXml.ReadEnvelope(stream);
        XElement payloadElement = envelope.Element("Payload")!;
        string sha256 = (string)envelope.Attribute("sha256")!;
        if (!string.Equals(sha256, Hash(RecipeXml.Serialize(payloadElement)), StringComparison.Ordinal))
            throw new InvalidDataException("配方 SHA-256 驗證失敗。");
        var payload = RecipeXml.ParsePayload(payloadElement);
        if ((id.HasValue && payload.Recipe.Id != id.Value) || (version.HasValue && payload.Recipe.Version != version.Value))
            throw new InvalidDataException("配方 Schema、識別碼或版本不符。");
        Validate(payload.Recipe, payload.GoldenSample, published);
        // 強制標準化 XML，拒絕未定義、重複、缺少或非標準表示的欄位。
        if (!string.Equals(sha256, Hash(RecipeXml.Serialize(RecipeXml.CreatePayload(payload.Recipe, payload.GoldenSample))),
                StringComparison.Ordinal))
            throw new InvalidDataException("配方不是有效的標準化快照。");
        return new(payload.Recipe, sha256, payload.GoldenSample) { IsPublished = published };
    }

    internal static void WriteAtomic(string path, byte[] bytes, bool replace)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
                stream.Position = 0;
                if (!SHA256.HashData(stream).AsSpan().SequenceEqual(SHA256.HashData(bytes)))
                    throw new IOException("配方暫存檔完整性驗證失敗。");
            }
            if (replace && File.Exists(path))
                File.Replace(temporary, path, path + ".bak");
            else
                File.Move(temporary, path, false);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
