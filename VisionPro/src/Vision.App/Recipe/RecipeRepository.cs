using System.Globalization;
using System.Security.Cryptography;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>以單一原子檔案保存完整配方及基準圖；發布版本不可覆寫。</summary>
    internal sealed class RecipeRepository
    {
        internal const   int                    MaxEncodedBytes = 128 * 1024 * 1024;
        /// <summary>提供發布與已發布載入時解析配方校正參照的存放區。</summary>
        private readonly CalibrationRepository? _calibrations;
        private readonly AiModelRepository?     _models;
        private readonly OcrDataRepository?     _ocr;
        private readonly string                 _root;

        /// <summary>建立配方存放區；可選擇提供 AI 模型、OCR 資料及供發布／載入解析的校正存放區。</summary>
        internal RecipeRepository(string root, AiModelRepository? models = null, OcrDataRepository? ocr = null, CalibrationRepository? calibrations = null)
        {
            _root         = Path.GetFullPath(root);
            _models       = models;
            _ocr          = ocr;
            _calibrations = calibrations;
            Directory.CreateDirectory(_root);
        }

        private string DraftDirectory { get => Path.Combine(_root, "drafts"); }

        internal void SaveDraft(Recipe recipe, byte[]? golden)
        {
            recipe = recipe with { PublishedBy = null, PublishedAt = null };
            Validate(recipe, golden, false);
            Directory.CreateDirectory(DraftDirectory);
            WriteAtomic(DraftPath(recipe.Id), Encode(recipe, golden), true);
        }

        internal PublishedRecipe LoadDraft(Guid id) => Read(DraftPath(id), false, id);
        internal bool            HasDraft(Guid  id) => File.Exists(DraftPath(id));

        /// <summary>
        ///     Idle draft autosave under the application's exclusive data-root ownership.
        ///     A changed or pre-existing draft is never silently overwritten.
        /// </summary>
        internal PublishedRecipe SaveDraftChecked(Recipe recipe, byte[]? golden, string? expectedHash)
        {
            recipe = recipe with { PublishedBy = null, PublishedAt = null };
            Validate(recipe, golden, false);
            Directory.CreateDirectory(DraftDirectory);
            string path = DraftPath(recipe.Id);

            if(expectedHash is null)
            {
                if(File.Exists(path))
                {
                    throw new InvalidOperationException("已有其他草稿；請載入原草稿，或手動確認覆寫。");
                }
                WriteAtomic(path, Encode(recipe, golden), false);
            }
            else
            {
                if(!File.Exists(path) || !string.Equals(Read(path, false, recipe.Id).Hash, expectedHash, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("草稿已變更或遺失；請重新載入，或手動確認覆寫。");
                }
                WriteAtomic(path, Encode(recipe, golden), true);
            }
            return LoadDraft(recipe.Id);
        }

        internal IReadOnlyList<RecipeSummary> ListDrafts() => Directory.Exists(DraftDirectory) ? Directory.EnumerateFiles(DraftDirectory, "*.xml").Select(path => Summarize(Read(path, false, Guid.Parse(Path.GetFileNameWithoutExtension(path))))).OrderBy(x => x.Product, StringComparer.CurrentCulture).ToArray() : [];

        /// <summary>驗證所有 ROI 與綁定校正，再以不可覆寫版本發布配方與基準圖。</summary>
        internal PublishedRecipe Publish(Recipe recipe, byte[]? golden, string? actor = null)
        {
            Validate(recipe, golden, true);

            foreach(var tool in recipe.Tools.Where(t => t.Enabled && AiToolRules.IsAi(t.Kind)))
                _ = AiToolRules.Resolve(_models, tool);

            foreach(var tool in recipe.Tools.Where(t => t.Enabled && t.Kind == ToolKind.OcrText))
                _ = IndustrialTextRules.Resolve(_ocr, tool.Ocr!);
            DateTimeOffset preparationTime = DateTimeOffset.UtcNow;

            // Resolve the binding before checking golden dimensions/bit depth and planar identity.
            var preparation          = ResolveCalibration(new PublishedRecipe(recipe, "", golden), preparationTime);
            var effectiveCalibration = preparation.Calibration ?? recipe.Calibration;
            effectiveCalibration?.RequireEffective(preparationTime);

            if(recipe.PlanarCalibration is { } planar && (DateTimeOffset.UtcNow < planar.CreatedUtc || DateTimeOffset.UtcNow >= planar.ExpiresUtc))
            {
                throw new InvalidOperationException("平面校正尚未生效或已過期，不能發布。");
            }

            if(golden is not null)
            {
                using var original  = NativeInspector.Open(golden);
                using var corrected = effectiveCalibration?.Undistort(original, preparationTime);
                var       image     = corrected ?? original;

                foreach(var tool in recipe.Tools.Where(x => x.Enabled && RequiresGolden(x.Kind)))
                {
                    var region = tool.Kind switch
                                 {
                                     ToolKind.TemplateLocation => tool.Template!.ReferenceRegion,
                                     ToolKind.FeatureLocation  => tool.Feature!.ReferenceRegion,
                                     var _                     => tool.Region,
                                 };

                    if(region is not null && !region.Fits(image.Width, image.Height))
                    {
                        throw new ArgumentException($"工具「{tool.Name}」檢區超出基準圖。");
                    }

                    if(tool.Kind == ToolKind.GoldenDifference)
                    {
                        foreach(var multi in tool.Regions ?? [])
                            if(!multi.Fits(image.Width, image.Height))
                            {
                                throw new ArgumentException($"工具「{tool.Name}」檢區超出基準圖。");
                            }
                    }

                    if(tool.Kind == ToolKind.FeatureLocation && image.BitDepth != 8)
                    {
                        throw new ArgumentException($"工具「{tool.Name}」需要 8-bit 基準圖。");
                    }

                    if(tool.Kind == ToolKind.Registration)
                    {
                        RegistrationRules.ValidateRegion(tool.Region ?? new Roi(0, 0, image.Width, image.Height), tool.Registration!);
                    }

                    if(tool.Shapes is { } shapes)
                    {
                        using var mask = NativeRoiMask.Rasterize(image.Width, image.Height, shapes);
                    }

                    if(tool.Kind == ToolKind.GoldenDifference && tool.Threshold > (image.BitDepth == 16 ? 65535 : 255))
                    {
                        throw new ArgumentException($"工具「{tool.Name}」門檻超過基準圖位元深度。");
                    }
                }
            }
            string directory = PublishedDirectory(recipe.Id);
            Directory.CreateDirectory(directory);

            // FileShare.None 序列化同一配方的跨程序發布；CreateNew + Move 避免覆寫已發布版本。
            using var publishLock = new FileStream(Path.Combine(directory, ".publish.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            int       latest      = Directory.EnumerateFiles(directory, "*.xml").Select(path => int.Parse(Path.GetFileNameWithoutExtension(path), CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();
            var       next        = recipe with { Version = checked(latest + 1), PublishedBy = actor ?? recipe.ModifiedBy, PublishedAt = DateTimeOffset.UtcNow };
            Validate(next, golden, true);
            string   path      = PublishedPath(next.Id, next.Version);
            XElement payload   = RecipeXml.CreatePayload(next, golden);
            var      candidate = new PublishedRecipe(next, Hash(RecipeXml.Serialize(payload)), golden?.ToArray()) { IsPublished = true };
            candidate = ResolveCalibration(candidate, DateTimeOffset.UtcNow);
            WriteAtomic(path, Encode(next, golden), false);

            // 回讀驗證寫出的檔案為標準化快照（LoadPublished 日後才讀得回來），再附上已解析的校正。
            return Read(path, true, next.Id, next.Version) with { Calibration = candidate.Calibration };
        }

        /// <summary>載入已發布配方，並在有參照時解析有效的校正快照。</summary>
        internal PublishedRecipe LoadPublished(Guid id, int version)
        {
            if(version < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(version));
            }
            return ResolveCalibration(Read(PublishedPath(id, version), true, id, version), DateTimeOffset.UtcNow);
        }

        /// <summary>
        ///     Verify immutable recipe and calibration reference contents without requiring current validity.
        ///     Archive/backup only; Runtime still requires the calibration to be effective before inspection.
        /// </summary>
        internal PublishedRecipe LoadPublishedForArchive(Guid id, int version)
        {
            if(version < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(version));
            }
            return ResolveCalibration(Read(PublishedPath(id, version), true, id, version), null);
        }

        internal IReadOnlyList<RecipeSummary> ListPublished()
        {
            string parent = Path.Combine(_root, "published");

            if(!Directory.Exists(parent))
            {
                return [];
            }

            return Directory.EnumerateDirectories(parent)
                            .SelectMany(directory =>
                            {
                                Guid id = Guid.Parse(Path.GetFileName(directory));
                                return Directory.EnumerateFiles(directory, "*.xml").Select(path => Summarize(Read(path, true, id, int.Parse(Path.GetFileNameWithoutExtension(path), CultureInfo.InvariantCulture))));
                            })
                            .OrderBy(x => x.Product, StringComparer.CurrentCulture)
                            .ThenByDescending(x => x.Version)
                            .ToArray();
        }

        private static RecipeSummary Summarize(PublishedRecipe item) => new(item.Recipe.Id, item.Recipe.Version, item.Recipe.Product, item.Recipe.PartNumber);

        internal IReadOnlyList<RecipeSummary> ListVersions(Guid id)
        {
            if(id == Guid.Empty)
            {
                throw new ArgumentException("配方識別碼不可為空。");
            }
            string directory = PublishedDirectory(id);
            return Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.xml").Select(path => Summarize(Read(path, true, id, int.Parse(Path.GetFileNameWithoutExtension(path), CultureInfo.InvariantCulture)))).OrderByDescending(x => x.Version).ToArray() : [];
        }

        /// <summary>
        ///     Preflight all calibration identity conflicts before importing any package resource.
        ///     The new draft is self-contained; neither external repository nor original published recipe changes.
        /// </summary>
        internal Recipe PreparePortableDraft(PublishedRecipe snapshot)
        {
            VerifySnapshot(snapshot, true);

            if(snapshot.Recipe.CalibrationReference is not { } reference)
            {
                if(snapshot.Calibration is not null)
                {
                    throw new InvalidDataException("未綁定配方不可攜帶外部校正資源。");
                }
                return snapshot.Recipe;
            }
            var resolved = snapshot.Calibration ?? throw new InvalidDataException("套件缺少配方參照的校正資源。");

            if(resolved.Id != reference.Id || resolved.Version != reference.Version)
            {
                throw new InvalidDataException("套件校正識別碼或版本與參照不符。");
            }
            CalibrationRepository.Validate(resolved);
            ValidateCalibrationIdentity(snapshot.Recipe, resolved);
            _calibrations?.CheckSnapshotConflict(resolved);
            var embedded = CalibrationRepository.Parse(CalibrationRepository.Payload(resolved));
            var portable = snapshot.Recipe with { CalibrationReference = null, Calibration = embedded };
            Validate(portable, snapshot.GoldenSample, true);
            return portable;
        }

        internal PublishedRecipe CopyDraft(Recipe source, byte[]? golden, string actor, string product)
        {
            if(string.IsNullOrWhiteSpace(actor) || actor.Length > 64)
            {
                throw new ArgumentException("複製配方需要有效操作者。");
            }
            Validate(source, golden, false);
            var copy = RecipeXml.ParsePayload(RecipeXml.CreatePayload(source, golden));
            var ids  = copy.Recipe.Tools.ToDictionary(tool => tool.Id, _ => Guid.NewGuid());
            Guid? Remap(Guid? id) => id.HasValue ? ids[id.Value] : null;
            var now = DateTimeOffset.UtcNow;

            var recipe = copy.Recipe with
            {
                Id = Guid.NewGuid(), Version = 1, Product = product, Tools = copy.Recipe.Tools.Select(t => t with { Id = ids[t.Id], Flow = t.Flow is { } node ? node with { Dependencies = node.Dependencies.Select(id => ids[id]).ToArray(), ImageInput = Remap(node.ImageInput), FixtureInput = Remap(node.FixtureInput), ConditionInput = Remap(node.ConditionInput) } : null }).ToArray(), CreatedBy = actor, CreatedAt = now, ModifiedBy = actor, ModifiedAt = now, PublishedBy = null, PublishedAt = null,
            };
            Validate(recipe, copy.GoldenSample, false);
            Directory.CreateDirectory(DraftDirectory);
            WriteAtomic(DraftPath(recipe.Id), Encode(recipe, copy.GoldenSample), false);
            return LoadDraft(recipe.Id);
        }

        internal PublishedRecipe RestoreDraft(Guid id, int version, string actor, bool overwriteDraft = false)
        {
            var published = LoadPublishedForArchive(id, version);
            var recipe    = published.Recipe with { ModifiedBy = actor, ModifiedAt = DateTimeOffset.UtcNow, PublishedBy = null, PublishedAt = null };
            Validate(recipe, published.GoldenSample, false);
            Directory.CreateDirectory(DraftDirectory);
            WriteAtomic(DraftPath(id), Encode(recipe, published.GoldenSample), overwriteDraft);
            return LoadDraft(id);
        }

        internal static void VerifySnapshot(PublishedRecipe snapshot, bool production)
        {
            ArgumentNullException.ThrowIfNull(snapshot);

            if(production && !snapshot.IsPublished)
            {
                throw new InvalidOperationException("量產必須使用已發布的配方版本。");
            }
            Validate(snapshot.Recipe, snapshot.GoldenSample, true, requireJudgment: production);

            if(!string.Equals(snapshot.Hash, Hash(RecipeXml.Serialize(RecipeXml.CreatePayload(snapshot.Recipe, snapshot.GoldenSample))), StringComparison.Ordinal))
            {
                throw new InvalidDataException("配方快照完整性驗證失敗。");
            }
        }

        internal static PublishedRecipe CreatePreview(Recipe recipe, byte[]? golden)
        {
            Validate(recipe, golden, true, requireJudgment: false);
            XElement payload = RecipeXml.CreatePayload(recipe, golden);
            var      copy    = RecipeXml.ParsePayload(payload);
            return new PublishedRecipe(copy.Recipe, Hash(RecipeXml.Serialize(payload)), copy.GoldenSample);
        }

        /// <summary>
        ///     Copy an already verified published snapshot, including the exact resolved calibration.
        ///     No lookup of a newer version or implicit uncalibrated fallback is permitted.
        /// </summary>
        internal static PublishedRecipe CopyPublishedSnapshot(PublishedRecipe snapshot)
        {
            VerifySnapshot(snapshot, true);
            PublishedRecipe copy = CreatePreview(snapshot.Recipe, snapshot.GoldenSample);

            if(!string.Equals(copy.Hash, snapshot.Hash, StringComparison.Ordinal))
            {
                throw new InvalidDataException("配方快照於複製時變更。");
            }
            CalibrationVersion? calibration = snapshot.Calibration is { } resolved ? CalibrationRepository.Parse(CalibrationRepository.Payload(resolved)) : null;

            if(copy.Recipe.CalibrationReference is { } reference)
            {
                if(calibration is null)
                {
                    throw new InvalidOperationException("配方已綁定校正，但校正版本尚未解析，禁止執行。");
                }

                if(calibration.Id != reference.Id || calibration.Version != reference.Version)
                {
                    throw new InvalidOperationException("配方參照與已解析的校正版本不一致。");
                }
                CalibrationRepository.Validate(calibration);
                calibration.RequireEffective(DateTimeOffset.UtcNow);
                ValidateCalibrationIdentity(copy.Recipe, calibration);
            }
            else if(calibration is not null)
            {
                throw new InvalidOperationException("未綁定校正的配方不可攜帶校正快照。");
            }
            return copy with { IsPublished = true, Calibration = calibration };
        }

        /// <summary>驗證配方、各工具 ROI 清單與範圍、工具參數及選擇性校正參照。</summary>
        internal static void Validate(Recipe recipe, byte[]? golden, bool ready, bool requireJudgment = true)
        {
            ArgumentNullException.ThrowIfNull(recipe);

            if(recipe.Id == Guid.Empty || recipe.Version < 1 || string.IsNullOrWhiteSpace(recipe.Product) || recipe.Product.Length > 200 || recipe.PartNumber is null || recipe.PartNumber.Length > 100 || recipe.Tools is null || recipe.Tools.Length > 256)
            {
                throw new ArgumentException("請填寫有效產品名稱、料號及配方資訊（最多 256 個工具）。");
            }

            if(golden is { Length: 0 or > MaxEncodedBytes })
            {
                throw new ArgumentException("基準圖檔案不可為空或超過 128 MiB。");
            }

            if(recipe.CreatedBy is { Length: > 64 } || recipe.ModifiedBy is { Length: > 64 } || recipe.PublishedBy is { Length: > 64 } || (recipe.PublishedBy is not null && recipe.PublishedAt is null) || (recipe.CreatedAt.HasValue && recipe.ModifiedAt.HasValue && recipe.CreatedAt > recipe.ModifiedAt))
            {
                throw new ArgumentException("配方作者或時間欄位無效。");
            }

            if(recipe.CalibrationReference is { } reference && (reference.Id == Guid.Empty || reference.Version <= 0))
            {
                throw new ArgumentException("配方綁定的校正識別碼或版本無效。");
            }

            if(recipe.CalibrationReference is { } binding && recipe.Calibration is { } embedded && (embedded.Id != binding.Id || embedded.Version != binding.Version))
            {
                throw new ArgumentException("內嵌校正與指定校正參照不一致。");
            }

            if(ready && !recipe.Tools.Any(t => t is { Enabled: true }))
            {
                throw new ArgumentException("至少啟用一個工具。");
            }

            if(ready && requireJudgment && !recipe.Tools.Any(t => t is { Enabled: true } && t.Kind != ToolKind.Preprocess))
            {
                throw new ArgumentException("至少啟用一個具有工件判定能力的檢測工具，前處理不算檢測。");
            }

            if(recipe.Calibration is { } calibration)
            {
                CalibrationRepository.Validate(calibration);
            }

            if(recipe.PlanarCalibration is { } planar)
            {
                PlanarCalibrationRepository.Validate(planar);

                if(planar.Plane != (recipe.Calibration is null && recipe.CalibrationReference is null ? PlanarImagePlane.Raw : PlanarImagePlane.Undistorted) || (recipe.Calibration is { } intrinsics && (planar.PlaneIdentity != PlanarCalibrationRepository.Hash(CalibrationRepository.Payload(intrinsics)) || planar.Model.Width != intrinsics.Model.Width || planar.Model.Height != intrinsics.Model.Height)))
                {
                    throw new ArgumentException("平面校正與 Recipe 影像平面或內參版本不符。");
                }
            }
            AcquisitionRules.Validate(recipe);
            HashSet<Guid> ids                = new();
            bool          fixtureEstablished = false;

            foreach(var t in recipe.Tools)
            {
                if(t is null || t.Id == Guid.Empty || !ids.Add(t.Id) || string.IsNullOrWhiteSpace(t.Name) || t.Name.Length > 100 || !Enum.IsDefined(t.Kind) || !Enum.IsDefined(t.Alignment) || !Enum.IsDefined(t.Morphology) || t.Threshold is < 0 or > 65535 || t.MinArea < 1 || t.MinCount < 0 || (t.MaxCount != -1 && t.MaxCount < t.MinCount) || (t.MaxItemArea != -1 && t.MaxItemArea < t.MinArea) || t.KernelSize is < 3 or > 31 || t.KernelSize % 2 != 1 || (t.Region is { } r && !r.Fits(int.MaxValue, int.MaxValue)) || (t.Kind != ToolKind.GoldenDifference && t.Alignment != AlignmentMode.Fixed))
                {
                    throw new ArgumentException($"工具「{t?.Name}」的設定無效。請檢查 ROI、門檻、面積、件數與配準。");
                }

                if(t.Regions is { } regions)
                {
                    if(regions.Count is < 2 or > 64 || t.Region != regions[0] || regions.Any(region => region is null || !region.Fits(int.MaxValue, int.MaxValue)))
                    {
                        throw new ArgumentException($"工具「{t.Name}」的 ROI 清單須有 2 至 64 個有效區域，且首項須與 Region 相同。");
                    }

                    if(!SupportsOrderedRegions(t.Kind))
                    {
                        throw new ArgumentException($"工具「{t.Name}」的類型目前不支援多 ROI。");
                    }
                }

                if(ready && t.Enabled && RequiresGolden(t.Kind) && golden is null)
                {
                    throw new ArgumentException($"工具「{t.Name}」需要基準圖。");
                }

                if(t.Kind == ToolKind.ImageQuality)
                {
                    QualityLimits? q = t.Quality;

                    if(q is null || q.BitDepth is not (8 or 16) || !double.IsFinite(q.MinMean) || !double.IsFinite(q.MaxMean) || !double.IsFinite(q.MinStdDev) || !double.IsFinite(q.MinLaplacianVariance) || q.MinMean < 0 || q.MaxMean < q.MinMean || q.MaxMean > (q.BitDepth == 8 ? 255 : 65535) || q.MinStdDev < 0 || q.MinStdDev > (q.BitDepth == 8 ? 255 : 65535) || q.MinLaplacianVariance < 0 || q.MinLaplacianVariance > 70000000000d)
                    {
                        throw new ArgumentException($"工具「{t.Name}」的品質位元深度或允收設定無效。");
                    }
                }
                else if(t.Quality is not null)
                {
                    throw new ArgumentException("品質設定與工具類型不符。");
                }

                if(t.Kind == ToolKind.QrCode)
                {
                    QrLimits? q = t.Qr;

                    if(q is null || q.MinDecoded is < 1 or > 1024 || q.MaxDecoded > 1024 || (q.MaxDecoded != -1 && q.MaxDecoded < q.MinDecoded) || q.ExpectedText is null || q.ExpectedText.Length > 4096 || (t.Regions ?? (t.Region is { } singleQrRegion ? [singleQrRegion] : [])).Any(qrRegion => qrRegion.Width <= 20 || qrRegion.Height <= 20))
                    {
                        throw new ArgumentException($"工具「{t.Name}」的 QR 數量、文字或 ROI 設定無效。");
                    }
                }
                else if(t.Qr is not null)
                {
                    throw new ArgumentException("QR 設定與工具類型不符。");
                }

                if(t.Kind == ToolKind.TemplateLocation)
                {
                    TemplateLimits? m = t.Template;

                    if(m is null || m.ReferenceRegion is null || !m.ReferenceRegion.Fits(int.MaxValue, int.MaxValue) || !m.ReferenceRegion.Fits(16384, 16384) || m.ReferenceRegion.Width < 3 || m.ReferenceRegion.Height < 3 || !double.IsFinite(m.MinimumScore) || m.MinimumScore is <= 0 or > 1 || !double.IsFinite(m.MinimumPeakGap) || m.MinimumPeakGap is <= 0 or > 2 || (m.Pattern is null && t.Region is { } search && (search.Width < m.ReferenceRegion.Width || search.Height < m.ReferenceRegion.Height)))
                    {
                        throw new ArgumentException($"工具「{t.Name}」的模板範圍或相似度設定無效。");
                    }
                    ValidatePattern(t, m);
                }
                else if(t.Template is not null)
                {
                    throw new ArgumentException("模板設定與工具類型不符。");
                }

                if(t.Kind == ToolKind.FeatureLocation)
                {
                    FeatureLocationLimits? f = t.Feature;
                    static bool ValidRegion(Roi? r) => r is not null && r.Fits(16384, 16384) && r.Width >= 64 && r.Height >= 64 && (long)r.Width * r.Height <= 4000000;

                    if(f is null || !ValidRegion(f.ReferenceRegion) || (t.Region is not null && !ValidRegion(t.Region)) || !Enum.IsDefined(f.Detector) || !Enum.IsDefined(f.Matcher) || (f.Detector == FeatureDetectorKind.Orb && f.Matcher == FeatureMatcherKind.Flann) || f.MaximumFeatures is < 200 or > 3000 || f.MinimumInliers < 12 || f.MinimumInliers > f.MaximumFeatures || !double.IsFinite(f.RatioThreshold) || f.RatioThreshold is < .5 or > .9 || !double.IsFinite(f.MinimumInlierRatio) || f.MinimumInlierRatio is < .5 or > 1 || !double.IsFinite(f.MaximumReprojectionError) || f.MaximumReprojectionError is < .5 or > 5 || t.UseFixture)
                    {
                        throw new ArgumentException($"工具「{t.Name}」特徵定位設定無效：需 64×64 至 4MP 檢區、有效特徵門檻；ORB 不支援 FLANN，且不可用作平移 Fixture。");
                    }
                }
                else if(t.Feature is not null)
                {
                    throw new ArgumentException("特徵定位設定與工具類型不符。");
                }

                if(t.Kind == ToolKind.Caliper)
                {
                    CaliperLimits? m = t.Caliper;

                    if(m is null || !Enum.IsDefined(m.Axis) || !Enum.IsDefined(m.FirstPolarity) || !double.IsFinite(m.MinimumGradient) || m.MinimumGradient is <= 0 or > 65535 || !double.IsFinite(m.MinimumPx) || !double.IsFinite(m.MaximumPx) || m.MinimumPx < 0 || m.MaximumPx < m.MinimumPx || m.MaximumPx > 16384)
                    {
                        throw new ArgumentException($"工具「{t.Name}」的邊緣梯度或像素允收設定無效。");
                    }

                    if(m.World is { } world && (!m.MeasurePair || !double.IsFinite(world.Nominal) || !double.IsFinite(world.Minimum) || !double.IsFinite(world.Maximum) || world.Minimum < 0 || world.Maximum > 3000000 || world.Nominal < world.Minimum || world.Nominal > world.Maximum || (ready && t.Enabled && recipe.PlanarCalibration is null)))
                    {
                        throw new ArgumentException($"工具「{t.Name}」的 mm 量測需要有效平面校正、雙邊緣及允收規格。");
                    }
                }
                else if(t.Caliper is not null)
                {
                    throw new ArgumentException("Caliper 設定與工具類型不符。");
                }
                AdvancedToolRules.Validate(t);
                CompositeToolRules.Validate(t, recipe, ready);
                PositionRules.Validate(t);
                RegistrationRules.Validate(t);
                PreprocessingRules.Validate(t, golden, ready);
                AiToolRules.Validate(t);
                IndustrialTextRules.Validate(t);

                if(t.Shapes is { } shapes)
                {
                    if(t.Region is not null || t.Regions is not null || !SupportsGeometricRoi(t.Kind) || t.Alignment != AlignmentMode.Fixed || t.UseFixture)
                    {
                        throw new ArgumentException($"工具「{t.Name}」的幾何 ROI 僅可用於固定座標亮區、暗區或基準差異，不可與矩形 ROI、配準、Fixture 並用。");
                    }
                    NativeRoiMask.ValidateShapes(shapes);
                }

                if(t.UseFixture)
                {
                    if(t.Region is null || RequiresGolden(t.Kind))
                    {
                        throw new ArgumentException($"工具「{t.Name}」的 Fixture 僅支援具有 ROI 的非基準差異／非定位工具。");
                    }

                    if(recipe.FlowParallelism is null && ready && t.Enabled && !fixtureEstablished)
                    {
                        throw new ArgumentException($"工具「{t.Name}」前方必須有已啟用且建立 Fixture 的模板定位。");
                    }
                }

                if(t.Enabled && t.Template?.EstablishFixture == true)
                {
                    if(recipe.FlowParallelism is null && ready && fixtureEstablished)
                    {
                        throw new ArgumentException("每個線性流程只可建立一組平移 Fixture。");
                    }
                    fixtureEstablished = true;
                }
            }
            FlowRules.Validate(recipe, ready && requireJudgment);
        }

        internal static void ValidatePattern(InspectionTool tool, TemplateLimits template)
        {
            if(template.Pattern is not { } p)
            {
                return;
            }

            static int Count(double min, double max, double step, double lower, double upper)
            {
                if(!double.IsFinite(min) || !double.IsFinite(max) || !double.IsFinite(step) || min < lower || max > upper || min > max || step <= 0)
                {
                    return 0;
                }
                double intervals = (max - min) / step;

                if(!double.IsFinite(intervals) || intervals > 80 + 1e-8 || Math.Abs(intervals - Math.Round(intervals)) > 1e-8 || (Math.Round(intervals) == 0 && min != max))
                {
                    return 0;
                }
                return (int)Math.Round(intervals) + 1;
            }

            static bool Accepted(double min, double max, double lower, double upper) => double.IsFinite(min) && double.IsFinite(max) && min >= lower && max <= upper && min <= max;
            int angles = Count(p.MinimumAngle, p.MaximumAngle, p.AngleStep, -180, 180);
            int scales = Count(p.MinimumScale, p.MaximumScale, p.ScaleStep, .25,  4);

            if(angles == 0 || scales == 0 || angles * scales > 81 || p.MaximumAngle - p.MinimumAngle >= 360 || !Accepted(p.AcceptedMinimumAngle, p.AcceptedMaximumAngle, p.MinimumAngle, p.MaximumAngle) || !Accepted(p.AcceptedMinimumScale, p.AcceptedMaximumScale, p.MinimumScale, p.MaximumScale) || (long)template.ReferenceRegion.Width * template.ReferenceRegion.Height > 262144 || (tool.Region is { } search && (long)search.Width * search.Height > 4000000))
            {
                throw new ArgumentException($"工具「{tool.Name}」的角度/比例搜尋或允收範圍無效。");
            }

            if(template.EstablishFixture && !p.IsTranslationOnly)
            {
                throw new ArgumentException($"工具「{tool.Name}」的旋轉或縮放定位不可建立平移 Fixture。");
            }
        }

        internal static bool RequiresGolden(ToolKind kind) => kind is ToolKind.GoldenDifference or ToolKind.TemplateLocation or ToolKind.ColorDifference or ToolKind.FeatureLocation or ToolKind.Registration;

        internal static bool SupportsGeometricRoi(ToolKind kind) => kind is ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference;

        private        string DraftPath(Guid          id)              => Path.Combine(DraftDirectory,         $"{id:N}.xml");
        private        string PublishedDirectory(Guid id)              => Path.Combine(_root,                  "published", id.ToString("N"));
        private        string PublishedPath(Guid      id, int version) => Path.Combine(PublishedDirectory(id), $"{version:D8}.xml");
        private static string Hash(byte[]             bytes) => Convert.ToHexString(SHA256.HashData(bytes));

        /// <summary>為已發布配方載入其指定校正版本，或拒絕缺少校正存放區的綁定配方。</summary>
        private PublishedRecipe ResolveCalibration(PublishedRecipe snapshot, DateTimeOffset? now)
        {
            if(snapshot.Recipe.CalibrationReference is not { } reference)
            {
                return snapshot;
            }

            if(_calibrations is null)
            {
                throw new InvalidOperationException("配方綁定校正尚未解析；請設定校正存放區後再發布或載入。");
            }

            // Historical reads verify the same referenced immutable file, but don't
            // pretend that an expired version is eligible for a new inspection.
            CalibrationVersion resolved = now is { } timestamp ? CalibrationBinding.Resolve(reference, _calibrations, timestamp) : _calibrations.Load(reference.Id, reference.Version);
            ValidateCalibrationIdentity(snapshot.Recipe, resolved);
            return snapshot with { Calibration = resolved };
        }

        internal static void ValidateCalibrationIdentity(Recipe recipe, CalibrationVersion calibration)
        {
            if(recipe.Calibration is { } embedded && !XNode.DeepEquals(CalibrationRepository.Payload(embedded), CalibrationRepository.Payload(calibration)))
            {
                throw new InvalidDataException("內嵌校正與解析的校正版本內容不一致。");
            }

            if(recipe.PlanarCalibration is { } planar && (planar.Plane != PlanarImagePlane.Undistorted || planar.PlaneIdentity != PlanarCalibrationRepository.Hash(CalibrationRepository.Payload(calibration)) || planar.Model.Width != calibration.Model.Width || planar.Model.Height != calibration.Model.Height))
            {
                throw new InvalidDataException("平面校正與解析的校正版本不一致。");
            }
        }

        // Ordered rectangles are independent inspections, not a union mask.
        // Only the original multi-ROI tools have complete aggregation and overlay semantics.
        internal static bool SupportsOrderedRegions(ToolKind kind) => kind is ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference or ToolKind.ImageQuality or ToolKind.QrCode;

        private static byte[] Encode(Recipe recipe, byte[]? golden)
        {
            XElement payload = RecipeXml.CreatePayload(recipe, golden);
            return RecipeXml.Serialize(new XElement("RecipeEnvelope", new XAttribute("sha256", Hash(RecipeXml.Serialize(payload))), payload));
        }

        private static PublishedRecipe Read(string path, bool published, Guid? id, int? version = null)
        {
            // XML 包含完整工具設定與 Base64 基準圖，不依賴來源路徑。
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(stream.Length is <= 0 or > RecipeXml.MaxDocumentBytes)
            {
                throw new InvalidDataException("配方檔案超過大小限制。");
            }
            XElement envelope       = RecipeXml.ReadEnvelope(stream);
            XElement payloadElement = envelope.Element("Payload")!;
            string   sha256         = (string)envelope.Attribute("sha256")!;

            if(!string.Equals(sha256, Hash(RecipeXml.Serialize(payloadElement)), StringComparison.Ordinal))
            {
                throw new InvalidDataException("配方 SHA-256 驗證失敗。");
            }
            (Recipe Recipe, byte[]? GoldenSample) payload = RecipeXml.ParsePayload(payloadElement);

            if((id.HasValue && payload.Recipe.Id != id.Value) || (version.HasValue && payload.Recipe.Version != version.Value))
            {
                throw new InvalidDataException("配方 Schema、識別碼或版本不符。");
            }
            Validate(payload.Recipe, payload.GoldenSample, published);

            // 強制標準化 XML，拒絕未定義、重複、缺少或非標準表示的欄位。
            if(!string.Equals(sha256, Hash(RecipeXml.Serialize(RecipeXml.CreatePayload(payload.Recipe, payload.GoldenSample))), StringComparison.Ordinal))
            {
                throw new InvalidDataException("配方不是有效的標準化快照。");
            }
            return new PublishedRecipe(payload.Recipe, sha256, payload.GoldenSample) { IsPublished = published };
        }

        internal static void WriteAtomic(string path, byte[] bytes, bool replace)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                using(FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(true);
                    stream.Position = 0;

                    if(!SHA256.HashData(stream).AsSpan().SequenceEqual(SHA256.HashData(bytes)))
                    {
                        throw new IOException("配方暫存檔完整性驗證失敗。");
                    }
                }

                if(replace && File.Exists(path))
                {
                    File.Replace(temporary, path, path + ".bak");
                }
                else
                {
                    File.Move(temporary, path, false);
                }
            }
            finally
            {
                if(File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }
    }
}
