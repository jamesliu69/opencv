using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    internal sealed record RecipePackageResource(string Path,     long Length,        string Sha256,     string LicenseDeclaration, string                  RedistributionDeclaration);
    internal sealed record RecipePackageInfo(Guid       RecipeId, int  RecipeVersion, string RecipeHash, string Actor,              RecipePackageResource[] Resources);

    /// <summary>
    ///     Portable .vrecipe ZIP. Validate every byte and reference before writing immutable resources or a draft.
    ///     A package hash is integrity evidence, not a signature or legal opinion.
    /// </summary>
    internal sealed class RecipePackage
    {
        private const    string             ManifestName       = "manifest.xml";
        private const    string             RecipeName         = "recipe.xml";
        private const    int                MaxManifestBytes   = 8     * 1024 * 1024;
        private const    long               MaxPackageBytes    = 1024L * 1024 * 1024;
        private const    int                MaxEntries         = 515; // recipe + manifest + calibration + 2 entries per distinct model (max 256 tools).
        private const    string             CalibrationLicense = "校正模型及樣本識別資料（匯出者需確認商用及再散布權利）";
        private readonly AiModelRepository  _models;
        private readonly OcrDataRepository? _ocr;
        private readonly RecipeRepository   _recipes;

        internal RecipePackage(RecipeRepository recipes, AiModelRepository models, OcrDataRepository? ocr = null)
        {
            _recipes = recipes ?? throw new ArgumentNullException(nameof(recipes));
            _models  = models  ?? throw new ArgumentNullException(nameof(models));
            _ocr     = ocr;
        }

        internal void ExportPublished(Guid id, int version, string destinationPath, string actor, Func<RecipePackageResource, string?> confirmRedistribution, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(confirmRedistribution);
            ValidateActor(actor);
            token.ThrowIfCancellationRequested();
            string destination = PackagePath(destinationPath);

            if(File.Exists(destination) || Directory.Exists(destination))
            {
                throw new IOException("配方套件已存在，禁止覆寫。");
            }
            PublishedRecipe published = _recipes.LoadPublished(id, version);
            RecipeRepository.VerifySnapshot(published, production: true);
            ModelReference[]            refs      = ModelReferences(published.Recipe);
            AiModelVersion[]            models    = refs.Select(r => ResolveModel(_models.Load(r.Id, r.Version), r.Tools)).ToArray();
            OcrDataVersion[]            ocrModels = OcrReferences(published.Recipe).Select(r => ResolveOcr(RequireOcr().Load(r.Language, r.DataSha256), r.Tools)).ToArray();
            List<RecipePackageResource> resources = new();
            string                      stage     = Path.Combine(Path.GetDirectoryName(destination)!, ".vrecipe-" + Guid.NewGuid().ToString("N") + ".tmp");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            RejectReparsePath(destination);
            long total        = 0;
            bool stageCreated = false;

            try
            {
                using(FileStream output = new(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    stageCreated = true;

                    using(ZipArchive zip = new(output, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        byte[] xml = EncodeRecipe(published);
                        AddAuthorized(RecipeName, xml, "配方、基準圖及校正資料（匯出者需確認商用及再散布權利）");

                        if(published.Recipe.CalibrationReference is { } binding)
                        {
                            CalibrationVersion calibration = published.Calibration ?? throw new InvalidDataException("套件缺少已解析的外部校正版本。");
                            AddAuthorized(CalibrationPath(binding), CalibrationRepository.ExportSnapshot(calibration), CalibrationLicense);
                        }

                        foreach(AiModelVersion model in models)
                        {
                            token.ThrowIfCancellationRequested();
                            (byte[] manifest, byte[] bytes) = _models.ExportSnapshot(model);
                            string prefix = ModelPrefix(model.Id, model.Version);

                            // One explicit rights declaration covers the model and its own manifest.
                            string declaration = Authorize(prefix + "model.onnx", bytes, model.License);
                            Add(prefix + "manifest.xml", manifest, model.License, declaration);
                            Add(prefix + "model.onnx",   bytes,    model.License, declaration);
                        }

                        foreach(OcrDataVersion model in ocrModels)
                        {
                            token.ThrowIfCancellationRequested();
                            (byte[] manifest, byte[] bytes) = RequireOcr().ExportSnapshot(model);
                            string prefix      = OcrPrefix(model.Language, model.DataSha256);
                            string name        = prefix + model.Language + ".traineddata";
                            string declaration = Authorize(name, bytes, model.LicenseDeclaration);
                            Add(prefix + "manifest.xml", manifest, model.LicenseDeclaration, declaration);
                            Add(name,                    bytes,    model.LicenseDeclaration, declaration);
                        }
                        RecipePackageInfo info        = new(id, version, published.Hash, actor, resources.ToArray());
                        byte[]            manifestXml = EncodeManifest(info);

                        if(manifestXml.Length > MaxManifestBytes || total + manifestXml.Length > MaxPackageBytes)
                        {
                            throw new InvalidDataException("配方套件超過大小上限。");
                        }
                        WriteEntry(zip, ManifestName, manifestXml, token);
                        void AddAuthorized(string name, byte[] data, string license) => Add(name, data, license, Authorize(name, data, license));

                        string Authorize(string name, byte[] data, string license)
                        {
                            ValidateRights(license);
                            token.ThrowIfCancellationRequested();
                            string? declaration = confirmRedistribution(new RecipePackageResource(name, data.LongLength, Hash(data), license, ""));

                            if(declaration is null)
                            {
                                throw new OperationCanceledException("未確認資源商用及再散布權利。");
                            }
                            declaration = CanonicalDeclaration(declaration);
                            ValidateRights(declaration);
                            return declaration;
                        }

                        void Add(string name, byte[] data, string license, string declaration)
                        {
                            token.ThrowIfCancellationRequested();
                            total = checked(total + data.LongLength);

                            if(data.LongLength <= 0 || data.LongLength > LimitFor(name) || total > MaxPackageBytes)
                            {
                                throw new InvalidDataException("配方資源超過大小上限。");
                            }
                            resources.Add(new RecipePackageResource(name, data.LongLength, Hash(data), license, declaration));
                            WriteEntry(zip, name, data, token);
                        }
                    }
                    output.Flush(flushToDisk: true);

                    if(output.Length > MaxPackageBytes)
                    {
                        throw new InvalidDataException("配方 ZIP 超過大小上限。");
                    }
                }

                // Re-open the actual completed archive and verify its entire contents before exposing it.
                using(VerifiedArchive checkedPackage = Open(stage, token))
                {
                    if(checkedPackage.Info.RecipeHash != published.Hash)
                    {
                        throw new InvalidDataException("配方套件匯出後校驗失敗。");
                    }
                }
                token.ThrowIfCancellationRequested();
                RejectReparsePath(destination);
                File.Move(stage, destination, overwrite: false);
            }
            finally
            {
                if(stageCreated && File.Exists(stage))
                {
                    RejectReparsePath(stage);
                    File.Delete(stage);
                }
            }
        }

        internal RecipePackageInfo Inspect(string sourcePath, CancellationToken token = default(CancellationToken))
        {
            using VerifiedArchive package = Open(PackagePath(sourcePath), token);
            return package.Info;
        }

        internal PublishedRecipe ImportDraft(string sourcePath, string actor, Func<RecipePackageInfo, bool> confirmRights, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(confirmRights);
            ValidateActor(actor);
            using VerifiedArchive package = Open(PackagePath(sourcePath), token);

            // Validate all destination conflicts before changing any repository.
            Recipe portable = _recipes.PreparePortableDraft(package.Snapshot);

            foreach(AiModelVersion model in package.Models)
            {
                _models.CheckSnapshotConflict(model);
            }

            foreach(OcrDataVersion model in package.OcrModels)
            {
                RequireOcr().CheckSnapshotConflict(model);
            }
            token.ThrowIfCancellationRequested();

            if(!confirmRights(package.Info with { Resources = package.Info.Resources.ToArray() }))
            {
                throw new OperationCanceledException("未確認套件資源授權及匯入權利。");
            }
            token.ThrowIfCancellationRequested();

            // The rights dialog may pump messages; recheck all destinations before
            // committing even the first immutable resource.
            portable = _recipes.PreparePortableDraft(package.Snapshot);

            foreach(AiModelVersion model in package.Models)
            {
                _models.CheckSnapshotConflict(model);
            }

            foreach(OcrDataVersion model in package.OcrModels)
            {
                RequireOcr().CheckSnapshotConflict(model);
            }

            foreach(AiModelVersion model in package.Models)
            {
                token.ThrowIfCancellationRequested();
                string prefix = ModelPrefix(model.Id, model.Version);
                _models.ImportSnapshot(model.Id, model.Version, package.Read(prefix + "manifest.xml", token), package.Read(prefix + "model.onnx", token), token);
            }

            foreach(OcrDataVersion model in package.OcrModels)
            {
                token.ThrowIfCancellationRequested();
                string prefix = OcrPrefix(model.Language, model.DataSha256);
                RequireOcr().ImportSnapshot(model.Language, model.DataSha256, package.Read(prefix + "manifest.xml", token), package.Read(prefix + model.Language + ".traineddata", token), token);
            }

            // Every referenced version must resolve in the destination, even disabled tools.
            foreach(ModelReference reference in ModelReferences(package.Snapshot.Recipe))
            {
                ResolveModel(_models.Load(reference.Id, reference.Version), reference.Tools);
            }

            foreach(OcrReference reference in OcrReferences(package.Snapshot.Recipe))
            {
                ResolveOcr(RequireOcr().Load(reference.Language, reference.DataSha256), reference.Tools);
            }
            token.ThrowIfCancellationRequested();

            // Copy only the already validated canonical snapshot into a new draft.
            // Already committed immutable resources may remain if later I/O fails; no cross-directory atomicity.
            return _recipes.CopyDraft(portable, package.Snapshot.GoldenSample, actor, portable.Product);
        }

        private static ModelReference[] ModelReferences(Recipe recipe) => recipe.Tools.Where(t => AiToolRules.IsAi(t.Kind)).GroupBy(t => (Id: t.Ai!.ModelId, Version: t.Ai.ModelVersion)).Select(g => new ModelReference(g.Key.Id, g.Key.Version, g.ToArray())).OrderBy(x => x.Id).ThenBy(x => x.Version).ToArray();

        private static AiModelVersion ResolveModel(AiModelVersion model, InspectionTool[] tools)
        {
            foreach(InspectionTool tool in tools)
            {
                AiInspectionLimits limits = tool.Ai!;

                if(model.Id != limits.ModelId || model.Version != limits.ModelVersion || model.ManifestSha256 != limits.ManifestSha256 || model.Settings.TaskKind != AiToolRules.Task(tool.Kind) || limits.AcceptedClass < 0 || limits.AcceptedClass >= model.Settings.Labels.Length)
                {
                    throw new InvalidDataException("套件模型版本、任務、SHA-256 或允收類別不符。");
                }
            }
            return model;
        }

        private static string ModelPrefix(Guid id, int version) => $"ai/{id:N}/{version.ToString("D8", CultureInfo.InvariantCulture)}/";

        private static OcrReference[] OcrReferences(Recipe recipe) => recipe.Tools.Where(t => t.Kind == ToolKind.OcrText).GroupBy(t => (t.Ocr!.Language, t.Ocr.DataSha256)).Select(g => new OcrReference(g.Key.Language, g.Key.DataSha256, g.ToArray())).OrderBy(x => x.Language, StringComparer.Ordinal).ThenBy(x => x.DataSha256, StringComparer.Ordinal).ToArray();

        private static OcrDataVersion ResolveOcr(OcrDataVersion model, InspectionTool[] tools)
        {
            foreach(InspectionTool tool in tools)
            {
                OcrInspectionLimits limits = tool.Ocr!;

                if(model.Language != limits.Language || model.DataSha256 != limits.DataSha256 || model.ManifestSha256 != limits.ManifestSha256)
                {
                    throw new InvalidDataException("套件 OCR 語言、資料或 manifest SHA-256 不符。");
                }
            }
            return model;
        }

        private OcrDataRepository RequireOcr() => _ocr ?? throw new InvalidOperationException("配方含 OCR 工具，但未設定 OCR 資料儲存庫。");

        private static string OcrPrefix(string language, string sha) => $"ocr/{language}/{sha}/";

        private static string CalibrationPath(CalibrationReference binding) => $"calibration/{binding.Id:N}/{binding.Version.ToString("D8", CultureInfo.InvariantCulture)}/snapshot.xml";

        private static byte[] EncodeRecipe(PublishedRecipe recipe) => RecipeXml.Serialize(new XElement("RecipeEnvelope", new XAttribute("sha256", recipe.Hash), RecipeXml.CreatePayload(recipe.Recipe, recipe.GoldenSample)));

        private static PublishedRecipe DecodeRecipe(byte[] data)
        {
            using MemoryStream                    stream   = new(data, writable: false);
            XElement                              envelope = RecipeXml.ReadEnvelope(stream);
            (Recipe Recipe, byte[]? GoldenSample) parsed   = RecipeXml.ParsePayload(envelope.Element("Payload")!);
            PublishedRecipe                       snapshot = new(parsed.Recipe, (string)envelope.Attribute("sha256")!, parsed.GoldenSample) { IsPublished = true };
            RecipeRepository.VerifySnapshot(snapshot, production: true);

            if(!data.AsSpan().SequenceEqual(EncodeRecipe(snapshot)))
            {
                throw new InvalidDataException("配方 XML 非 canonical 快照。");
            }
            return snapshot;
        }

        private static void ValidateImages(PublishedRecipe snapshot)
        {
            // A recomputed hash does not prove valid image geometry or a correct calibration plane.
            CalibrationVersion? calibration = snapshot.Calibration ?? snapshot.Recipe.Calibration;

            if(calibration is not null)
            {
                RecipeRepository.ValidateCalibrationIdentity(snapshot.Recipe, calibration);

                if(snapshot.Recipe.Acquisition is { } acquisition && (acquisition.Width != calibration.Model.Width || acquisition.Height != calibration.Model.Height || acquisition.PixelFormat is not (FramePixelFormat.Mono8 or FramePixelFormat.Bgr24)))
                {
                    throw new InvalidDataException("套件取像規格與校正影像尺寸或位元深度不符。");
                }
            }

            if(snapshot.GoldenSample is { } golden)
            {
                using VisionImage image = NativeInspector.Open(golden);

                if(calibration is not null && (image.Width != calibration.Model.Width || image.Height != calibration.Model.Height || image.BitDepth != 8))
                {
                    throw new InvalidDataException("套件基準圖與內參校正影像規格不符。");
                }

                if(snapshot.Recipe.CalibrationReference is not null && snapshot.Recipe.PlanarCalibration is { } planar && (image.Width != planar.Model.Width || image.Height != planar.Model.Height))
                {
                    throw new InvalidDataException("套件基準圖與平面校正影像尺寸不符。");
                }

                foreach(InspectionTool tool in snapshot.Recipe.Tools.Where(t => t.Enabled && RecipeRepository.RequiresGolden(t.Kind)))
                {
                    Roi? region = tool.Kind switch
                                  {
                                      ToolKind.TemplateLocation => tool.Template!.ReferenceRegion,
                                      ToolKind.FeatureLocation  => tool.Feature!.ReferenceRegion,
                                      var _                     => tool.Region,
                                  };

                    if(region is not null && !region.Fits(image.Width, image.Height))
                    {
                        throw new InvalidDataException("套件工具基準檢區超出影像範圍。");
                    }

                    if(tool.Kind == ToolKind.GoldenDifference && tool.Regions is { } regions && regions.Any(r => !r.Fits(image.Width, image.Height)))
                    {
                        throw new InvalidDataException("套件多 ROI 超出基準圖。");
                    }

                    if(tool.Kind == ToolKind.FeatureLocation && image.BitDepth != 8)
                    {
                        throw new InvalidDataException("套件特徵定位需要 8-bit 基準圖。");
                    }

                    if(tool.Kind == ToolKind.Registration)
                    {
                        RegistrationRules.ValidateRegion(tool.Region ?? new Roi(0, 0, image.Width, image.Height), tool.Registration!);
                    }

                    if(tool.Shapes is { } shapes)
                    {
                        using VisionImage mask = NativeRoiMask.Rasterize(image.Width, image.Height, shapes);
                    }

                    if(tool.Kind == ToolKind.GoldenDifference && tool.Threshold > (image.BitDepth == 16 ? 65535 : 255))
                    {
                        throw new InvalidDataException("套件基準差異門檻超過影像位元深度。");
                    }
                }
            }
        }

        private static XElement ManifestPayload(RecipePackageInfo info) => new("Payload", new XAttribute("format", 1), new XElement("RecipeId", info.RecipeId.ToString("N")), new XElement("RecipeVersion", info.RecipeVersion), new XElement("RecipeHash", info.RecipeHash), new XElement("Actor", info.Actor), new XElement("Resources", info.Resources.OrderBy(x => x.Path, StringComparer.Ordinal).Select(x => new XElement("Resource", new XAttribute("path", x.Path), new XAttribute("length", x.Length), new XAttribute("sha256", x.Sha256), new XElement("LicenseDeclaration", x.LicenseDeclaration), new XElement("RedistributionDeclaration", x.RedistributionDeclaration)))));

        private static byte[] EncodeManifest(RecipePackageInfo info)
        {
            XElement payload = ManifestPayload(info);
            return RecipeXml.Serialize(new XElement("RecipePackageEnvelope", new XAttribute("sha256", Hash(RecipeXml.Serialize(payload))), payload));
        }

        private static RecipePackageInfo DecodeManifest(byte[] bytes)
        {
            using MemoryStream stream   = new(bytes, writable: false);
            using XmlReader    reader   = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxManifestBytes });
            XElement           envelope = XElement.Load(reader, LoadOptions.PreserveWhitespace);

            if(envelope.Name != "RecipePackageEnvelope" || envelope.Attributes().Count() != 1 || envelope.Nodes().Count() != 1 || envelope.Element("Payload") is not { } payload || (string?)envelope.Attribute("sha256") != Hash(RecipeXml.Serialize(payload)) || (int?)payload.Attribute("format") != 1)
            {
                throw new InvalidDataException("配方套件 manifest SHA-256 或格式不符。");
            }
            string Get(string name) => (string?)payload.Element(name) ?? throw new InvalidDataException("套件 manifest 欄位缺失：" + name);
            XElement                list      = payload.Element("Resources") ?? throw new InvalidDataException("套件缺少資源清單。");
            RecipePackageResource[] resources = list.Elements("Resource").Select(x => new RecipePackageResource((string?)x.Attribute("path") ?? "", (long?)x.Attribute("length") ?? 0, (string?)x.Attribute("sha256") ?? "", (string?)x.Element("LicenseDeclaration") ?? "", (string?)x.Element("RedistributionDeclaration") ?? "")).ToArray();
            RecipePackageInfo       info      = new(Guid.ParseExact(Get("RecipeId"), "N"), int.Parse(Get("RecipeVersion"), NumberStyles.None, CultureInfo.InvariantCulture), Get("RecipeHash"), Get("Actor"), resources);
            ValidateActor(info.Actor);

            if(info.RecipeId == Guid.Empty || info.RecipeVersion <= 0 || !IsHash(info.RecipeHash) || resources.Length is < 1 or >= MaxEntries || resources.Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != resources.Length)
            {
                throw new InvalidDataException("套件 manifest 配方或資源清單無效。");
            }
            long total = 0;

            foreach(RecipePackageResource r in resources)
            {
                ValidateEntryPath(r.Path);

                if(!IsHash(r.Sha256) || r.Length <= 0 || r.Length > LimitFor(r.Path))
                {
                    throw new InvalidDataException("套件資源大小或 SHA-256 無效。");
                }
                total = checked(total + r.Length);
                ValidateRights(r.LicenseDeclaration);
                ValidateRights(r.RedistributionDeclaration);
            }

            if(total + bytes.Length > MaxPackageBytes || !bytes.AsSpan().SequenceEqual(EncodeManifest(info)))
            {
                throw new InvalidDataException("套件 manifest 非 canonical 或總容量超限。");
            }
            return info;
        }

        private static VerifiedArchive Open(string path, CancellationToken token)
        {
            RejectReparsePath(path);
            FileStream  file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            ZipArchive? zip  = null;

            try
            {
                if(file.Length is <= 0 or > MaxPackageBytes)
                {
                    throw new InvalidDataException("配方 ZIP 大小無效。");
                }
                zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);

                if(zip.Entries.Count is < 2 or > MaxEntries)
                {
                    throw new InvalidDataException("配方 ZIP 項目數無效。");
                }
                Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.OrdinalIgnoreCase);
                long                                total   = 0;

                foreach(ZipArchiveEntry entry in zip.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    ValidateEntryPath(entry.FullName);
                    int attributes = entry.ExternalAttributes;
                    int unixType   = (attributes >> 16) & 0xF000;

                    if((unixType != 0 && unixType != 0x8000) || (attributes & 0x410) != 0 || !entries.TryAdd(entry.FullName, entry) || entry.Length <= 0 || entry.Length > LimitFor(entry.FullName))
                    {
                        throw new InvalidDataException("ZIP 含重複、非一般檔案或容量無效項目。");
                    }
                    total = checked(total + entry.Length);

                    if(total > MaxPackageBytes)
                    {
                        throw new InvalidDataException("ZIP 解壓縮總容量超限。");
                    }
                }

                if(!entries.TryGetValue(ManifestName, out ZipArchiveEntry? manifest) || manifest.FullName != ManifestName)
                {
                    throw new InvalidDataException("ZIP 缺少 manifest.xml。");
                }
                RecipePackageInfo info = DecodeManifest(ReadEntry(manifest, MaxManifestBytes, token));

                if(entries.Count != info.Resources.Length + 1)
                {
                    throw new InvalidDataException("ZIP 存在未列入 manifest 的項目。");
                }

                foreach(RecipePackageResource resource in info.Resources)
                {
                    token.ThrowIfCancellationRequested();

                    if(!entries.TryGetValue(resource.Path, out ZipArchiveEntry? entry) || entry.FullName != resource.Path || entry.Length != resource.Length || HashEntry(entry, token) != resource.Sha256)
                    {
                        throw new InvalidDataException("ZIP 資源內容或 SHA-256 不符：" + resource.Path);
                    }
                }

                if(!entries.TryGetValue(RecipeName, out ZipArchiveEntry? recipeEntry))
                {
                    throw new InvalidDataException("套件缺少 recipe.xml。");
                }
                PublishedRecipe snapshot = DecodeRecipe(ReadEntry(recipeEntry, RecipeXml.MaxDocumentBytes, token));

                if(snapshot.Recipe.Id != info.RecipeId || snapshot.Recipe.Version != info.RecipeVersion || snapshot.Hash != info.RecipeHash)
                {
                    throw new InvalidDataException("套件 Recipe 身分與 hash 不符。");
                }
                HashSet<string>                           expected  = new(StringComparer.Ordinal) { RecipeName };
                List<AiModelVersion>                      models    = new();
                List<OcrDataVersion>                      ocrModels = new();
                Dictionary<string, RecipePackageResource> byPath    = info.Resources.ToDictionary(r => r.Path, StringComparer.Ordinal);

                if(snapshot.Recipe.CalibrationReference is { } binding)
                {
                    string name = CalibrationPath(binding);
                    expected.Add(name);

                    if(!byPath.TryGetValue(name, out RecipePackageResource? resource))
                    {
                        throw new InvalidDataException("套件缺少配方參照的校正資源。");
                    }

                    if(resource.LicenseDeclaration != CalibrationLicense)
                    {
                        throw new InvalidDataException("套件校正資源授權聲明不符。");
                    }
                    CalibrationVersion calibration = CalibrationRepository.ValidateSnapshot(binding.Id, binding.Version, ReadEntry(entries[name], CalibrationRepository.MaxDocumentBytes, token));
                    RecipeRepository.ValidateCalibrationIdentity(snapshot.Recipe, calibration);
                    snapshot = snapshot with { Calibration = calibration };
                }
                ValidateImages(snapshot);

                foreach(ModelReference reference in ModelReferences(snapshot.Recipe))
                {
                    token.ThrowIfCancellationRequested();
                    string prefix    = ModelPrefix(reference.Id, reference.Version);
                    string modelPath = prefix + "model.onnx", metaPath = prefix + "manifest.xml";
                    expected.Add(modelPath);
                    expected.Add(metaPath);

                    if(!byPath.TryGetValue(modelPath, out RecipePackageResource? modelResource) || !byPath.TryGetValue(metaPath, out RecipePackageResource? metaResource))
                    {
                        throw new InvalidDataException("套件缺少 Recipe 所需 AI 模型或 manifest。");
                    }
                    AiModelVersion model = ResolveModel(AiModelRepository.ValidateSnapshot(reference.Id, reference.Version, ReadEntry(entries[metaPath], AiModelRepository.MaxManifestBytes, token), ReadEntry(entries[modelPath], AiModelRepository.MaxModelBytes, token)), reference.Tools);

                    if(modelResource.LicenseDeclaration != model.License || metaResource.LicenseDeclaration != model.License || modelResource.RedistributionDeclaration != metaResource.RedistributionDeclaration)
                    {
                        throw new InvalidDataException("套件 AI 資源授權聲明與模型 manifest 不符。");
                    }
                    models.Add(model);
                }

                foreach(OcrReference reference in OcrReferences(snapshot.Recipe))
                {
                    token.ThrowIfCancellationRequested();
                    string prefix   = OcrPrefix(reference.Language, reference.DataSha256);
                    string dataPath = prefix + reference.Language + ".traineddata", metaPath = prefix + "manifest.xml";
                    expected.Add(dataPath);
                    expected.Add(metaPath);

                    if(!byPath.TryGetValue(dataPath, out RecipePackageResource? dataResource) || !byPath.TryGetValue(metaPath, out RecipePackageResource? metaResource))
                    {
                        throw new InvalidDataException("套件缺少 Recipe 所需 OCR 資料或 manifest。");
                    }
                    OcrDataVersion model = ResolveOcr(OcrDataRepository.ValidateSnapshot(reference.Language, reference.DataSha256, ReadEntry(entries[metaPath], OcrDataRepository.MaximumManifestBytes, token), ReadEntry(entries[dataPath], OcrDataRepository.MaximumDataBytes, token)), reference.Tools);

                    if(dataResource.LicenseDeclaration != model.LicenseDeclaration || metaResource.LicenseDeclaration != model.LicenseDeclaration || dataResource.RedistributionDeclaration != metaResource.RedistributionDeclaration)
                    {
                        throw new InvalidDataException("套件 OCR 資源授權聲明與 manifest 不符。");
                    }
                    ocrModels.Add(model);
                }

                if(!expected.SetEquals(byPath.Keys))
                {
                    throw new InvalidDataException("套件資源清單含非配方所需項目。");
                }
                return new VerifiedArchive(file, zip, entries, info, snapshot, models.ToArray(), ocrModels.ToArray());
            }
            catch
            {
                zip?.Dispose();
                file.Dispose();
                throw;
            }
        }

        private static byte[] ReadEntry(ZipArchiveEntry entry, long limit, CancellationToken token)
        {
            if(entry.Length <= 0 || entry.Length > limit || entry.Length > int.MaxValue)
            {
                throw new InvalidDataException("ZIP 項目大小無效。");
            }
            byte[]       result   = new byte[(int)entry.Length];
            using Stream input    = entry.Open();
            int          position = 0;

            while(position < result.Length)
            {
                token.ThrowIfCancellationRequested();
                int read = input.Read(result, position, Math.Min(65536, result.Length - position));

                if(read == 0)
                {
                    throw new InvalidDataException("ZIP 項目提前結束。");
                }
                position += read;
            }

            if(input.ReadByte() != -1)
            {
                throw new InvalidDataException("ZIP 項目超過宣告大小。");
            }
            return result;
        }

        private static string HashEntry(ZipArchiveEntry entry, CancellationToken token)
        {
            using Stream          input  = entry.Open();
            using IncrementalHash hash   = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[]                buffer = new byte[65536];
            long                  total  = 0;
            int                   read;

            while((read = input.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                total += read;

                if(total > entry.Length)
                {
                    throw new InvalidDataException("ZIP 項目超過宣告大小。");
                }
                hash.AppendData(buffer, 0, read);
            }

            if(total != entry.Length)
            {
                throw new InvalidDataException("ZIP 項目大小不符。");
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        private static void WriteEntry(ZipArchive zip, string name, byte[] data, CancellationToken token)
        {
            using Stream entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();

            for(int offset = 0; offset < data.Length;)
            {
                token.ThrowIfCancellationRequested();
                int count = Math.Min(65536, data.Length - offset);
                entry.Write(data, offset, count);
                offset += count;
            }
        }

        private static long LimitFor(string name)
        {
            if(name == ManifestName)
            {
                return MaxManifestBytes;
            }

            if(name == RecipeName)
            {
                return RecipeXml.MaxDocumentBytes;
            }

            if(name.StartsWith("calibration/", StringComparison.Ordinal))
            {
                return CalibrationRepository.MaxDocumentBytes;
            }

            if(name.StartsWith("ocr/", StringComparison.Ordinal))
            {
                return name.EndsWith("/manifest.xml", StringComparison.Ordinal) ? OcrDataRepository.MaximumManifestBytes : OcrDataRepository.MaximumDataBytes;
            }
            return name.EndsWith("/manifest.xml", StringComparison.Ordinal) ? AiModelRepository.MaxManifestBytes : AiModelRepository.MaxModelBytes;
        }

        private static void ValidateEntryPath(string path)
        {
            if(path is ManifestName or RecipeName)
            {
                return;
            }
            string[] parts = path.Split('/');

            if(parts.Length == 4 && parts[0] == "ocr")
            {
                OcrDataRepository.CheckLanguage(parts[1]);
                OcrDataRepository.CheckSha256(parts[2]);

                if(parts[3] == "manifest.xml" || parts[3] == parts[1] + ".traineddata")
                {
                    return;
                }
                throw new InvalidDataException("ZIP OCR 資源名稱無效。");
            }

            if(parts.Length != 4 || parts[0] is not ("ai" or "calibration") || !Guid.TryParseExact(parts[1], "N", out Guid id) || id == Guid.Empty || parts[1] != id.ToString("N") || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version <= 0 || parts[2] != version.ToString("D8", CultureInfo.InvariantCulture) || (parts[0] == "calibration" ? parts[3] != "snapshot.xml" : parts[3] is not ("model.onnx" or "manifest.xml")))
            {
                throw new InvalidDataException("ZIP 資源路徑不符合固定白名單。");
            }
        }

        private static string PackagePath(string path)
        {
            string full = Path.GetFullPath(path);

            if(!string.Equals(Path.GetExtension(full), ".vrecipe", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("配方套件副檔名須為 .vrecipe。");
            }
            RejectReparsePath(full);
            return full;
        }

        private static string CanonicalDeclaration(string text) => text.Trim().Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        private static void ValidateRights(string declaration)
        {
            if(string.IsNullOrWhiteSpace(declaration) || declaration.Length > 4000 || declaration != CanonicalDeclaration(declaration) || declaration.Any(c => char.IsControl(c) && c is not ('\n' or '\t')) || new[] { "不可散布", "禁止散布", "不得散布", "禁止再散布", "禁止商用", "非商用", "non-commercial", "no redistribution", "not for redistribution", "not for commercial use" }.Any(term => declaration.Contains(term, StringComparison.OrdinalIgnoreCase)) || new[] { "unknown", "n/a", "none", "未確認", "未知", "不明", "無", "yes", "ok", "同意" }.Contains(declaration, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("套件資源需要明確有效的商用及再散布權利聲明。");
            }
        }

        private static void ValidateActor(string actor)
        {
            if(string.IsNullOrWhiteSpace(actor) || actor.Length > 64 || actor.Any(char.IsControl))
            {
                throw new ArgumentException("配方套件操作者無效。");
            }
        }

        private static bool   IsHash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigitUpper);
        private static string Hash(byte[]   data)  => Convert.ToHexString(SHA256.HashData(data));

        private static void RejectReparsePath(string path)
        {
            string? current = Path.GetFullPath(path);

            while(current is not null)
            {
                try
                {
                    if((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidDataException("配方套件路徑禁止 reparse point：" + current);
                    }
                }
                catch(FileNotFoundException)
                {
                }
                catch(DirectoryNotFoundException)
                {
                }
                current = Path.GetDirectoryName(current);
            }
        }

        private sealed record ModelReference(Guid Id, int Version, InspectionTool[] Tools);

        private sealed record OcrReference(string Language, string DataSha256, InspectionTool[] Tools);

        private sealed class VerifiedArchive : IDisposable
        {
            private readonly Dictionary<string, ZipArchiveEntry> _entries;
            private readonly FileStream                          _file;
            private readonly ZipArchive                          _zip;

            internal VerifiedArchive(FileStream file, ZipArchive zip, Dictionary<string, ZipArchiveEntry> entries, RecipePackageInfo info, PublishedRecipe snapshot, AiModelVersion[] models, OcrDataVersion[] ocrModels)
            {
                _file     = file;
                _zip      = zip;
                _entries  = entries;
                Info      = info;
                Snapshot  = snapshot;
                Models    = models;
                OcrModels = ocrModels;
            }

            internal RecipePackageInfo Info      { get; }
            internal PublishedRecipe   Snapshot  { get; }
            internal AiModelVersion[]  Models    { get; }
            internal OcrDataVersion[]  OcrModels { get; }

            public void Dispose()
            {
                _zip.Dispose();
                _file.Dispose();
            }

            internal byte[] Read(string name, CancellationToken token) => ReadEntry(_entries[name], LimitFor(name), token);
        }
    }
}
