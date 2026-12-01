using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    internal sealed record SubflowTemplate(Guid Id, string Name, string Actor, DateTimeOffset CreatedUtc, string Sha256, string ContextSha256, string? GoldenSha256, Recipe Definition)
    {
        public override string ToString() => $"{Name} ({Definition.Tools.Length} 工具 / {CreatedUtc:yyyy-MM-dd})";
    }

    /// <summary>
    ///     Immutable closed DAG fragments. A template stores only settings and resource
    ///     identities, never a runtime reference or source machine path. Insertion is a pure
    ///     expansion into a new draft value, with independent tool/group identities.
    /// </summary>
    internal sealed class SubflowTemplateService
    {
        private const           int    MaxBytes     = 8 * 1024 * 1024;
        private const           int    MaxTemplates = 1000;
        private static readonly Guid   ContextId    = new("534ba111-67db-4505-9e41-1d4dc451f497");
        private readonly        string _dataRoot, _directory;

        internal SubflowTemplateService(string dataRoot)
        {
            _dataRoot  = Path.GetFullPath(dataRoot);
            _directory = Path.Combine(_dataRoot, "Subflows");
        }

        internal SubflowTemplate Save(Recipe source, byte[]? golden, IEnumerable<Guid> selectedIds, string name, string actor, Func<bool>? authorized = null)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(selectedIds);
            name  = RequireText(name,  100, "模板名稱");
            actor = RequireText(actor, 64,  "操作者");

            if(source.FlowParallelism is null)
            {
                throw new InvalidOperationException("請先建立明確 DAG 流程。");
            }
            RecipeRepository.Validate(source, golden, false);
            var selected = selectedIds.ToArray();

            if(selected.Length == 0 || selected.Length > 256 || selected.Distinct().Count() != selected.Length)
            {
                throw new ArgumentException("請選擇不重複的 1–256 個工具。");
            }
            var ids   = selected.ToHashSet();
            var tools = source.Tools.Where(t => ids.Contains(t.Id)).ToArray();

            if(tools.Length != ids.Count || tools.Any(t => t.Flow!.Dependencies.Any(id => !ids.Contains(id))))
            {
                throw new InvalidDataException("子流程必須封閉：所有依賴、影像輸入、Fixture 與條件來源均須在選取範圍內。");
            }

            if(!tools.Any(t => t.Enabled))
            {
                throw new InvalidDataException("子流程至少需要一個啟用工具。");
            }

            // Validate selected tools against the actual original recipe context.
            var subset = source with { Tools = tools };
            RecipeRepository.Validate(subset, golden, true, requireJudgment: false);
            string? goldenHash = RequiresGolden(tools) ? GoldenHash(golden) : null;
            ValidateResources(subset, golden, goldenHash);
            Guid   id         = Guid.NewGuid();
            var    definition = new Recipe(id, 1, name, "", tools) { FlowParallelism = source.FlowParallelism };
            var    template   = new SubflowTemplate(id, name, actor, DateTimeOffset.UtcNow, "", ContextHash(source), goldenHash, definition);
            byte[] bytes      = Encode(template);

            if(bytes.Length > MaxBytes)
            {
                throw new InvalidDataException("子流程模板超過 8 MiB。");
            }
            _ = Decode(bytes, id);

            if(authorized?.Invoke() == false)
            {
                throw new UnauthorizedAccessException("子流程模板操作權限已失效。");
            }
            RequirePlainChain(_directory, directory: true, allowMissing: true);
            Directory.CreateDirectory(_directory);
            RequirePlainChain(_directory, directory: true, allowMissing: false);

            if(Directory.EnumerateFiles(_directory, "*.xml").Take(MaxTemplates).Count() >= MaxTemplates)
            {
                throw new InvalidOperationException("子流程模板數量已達上限。");
            }
            string path = FilePath(id);

            if(authorized?.Invoke() == false)
            {
                throw new UnauthorizedAccessException("子流程模板操作權限已失效。");
            }
            RecipeRepository.WriteAtomic(path, bytes, replace: false);
            return Load(id);
        }

        internal SubflowTemplate Load(Guid id)
        {
            if(id == Guid.Empty)
            {
                throw new ArgumentException("模板 ID 不可為空。");
            }
            string path = FilePath(id);
            RequirePlainChain(path, directory: false, allowMissing: false);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(stream.Length is <= 0 or > MaxBytes)
            {
                throw new InvalidDataException("子流程模板檔案大小無效。");
            }
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            return Decode(bytes, id);
        }

        internal IReadOnlyList<SubflowTemplate> List()
        {
            RequirePlainChain(_directory, directory: true, allowMissing: true);

            if(!Directory.Exists(_directory))
            {
                return [];
            }
            var items = new List<SubflowTemplate>();

            foreach(string path in Directory.EnumerateFiles(_directory, "*.xml"))
            {
                if(items.Count >= MaxTemplates)
                {
                    throw new InvalidDataException("子流程模板超過數量上限。");
                }
                string file = Path.GetFileNameWithoutExtension(path);

                if(!Guid.TryParseExact(file, "N", out Guid id) || id == Guid.Empty || file != id.ToString("N"))
                {
                    throw new InvalidDataException("子流程模板檔名無效。");
                }
                items.Add(Load(id));
            }
            return items.OrderBy(t => t.Name, StringComparer.CurrentCulture).ThenBy(t => t.Id).ToArray();
        }

        internal Recipe Insert(Recipe target, byte[]? targetGolden, Guid templateId, string? expectedSha256 = null)
        {
            ArgumentNullException.ThrowIfNull(target);
            var template = Load(templateId);

            if(expectedSha256 is not null && template.Sha256 != expectedSha256)
            {
                throw new InvalidDataException("模板已變更，請重新載入並確認。");
            }
            RecipeRepository.Validate(target, targetGolden, false);

            if(target.Tools.Length > 0 && target.FlowParallelism is null)
            {
                throw new InvalidOperationException("目標已有線性工具；請先明確轉換為 DAG，再插入子流程。");
            }

            if(target.Tools.Length + template.Definition.Tools.Length > 256)
            {
                throw new InvalidOperationException("插入後超過 256 工具限制。");
            }

            if(ContextHash(target) != template.ContextSha256)
            {
                throw new InvalidDataException("目標校正、平面校正、取像或照明條件與模板來源不一致；禁止隱含更換。");
            }
            ValidateResources(target with { Tools = template.Definition.Tools, FlowParallelism = template.Definition.FlowParallelism }, targetGolden, template.GoldenSha256);
            var ids     = template.Definition.Tools.ToDictionary(t => t.Id, _ => Guid.NewGuid());
            var usedIds = target.Tools.Select(t => t.Id).ToHashSet();

            foreach(Guid oldId in ids.Keys.ToArray())
            {
                while(!usedIds.Add(ids[oldId]))
                    ids[oldId] = Guid.NewGuid();
            }
            Guid? Map(Guid? value) => value.HasValue ? ids[value.Value] : null;
            var usedGroups = target.Tools.Select(t => t.Flow?.Group ?? "").ToHashSet(StringComparer.Ordinal);
            var groups     = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach(var group in template.Definition.Tools.Select(t => t.Flow!.Group).Distinct(StringComparer.Ordinal))
            {
                // Empty group remains ungrouped; named groups acquire an instance
                // namespace. All members preserve equality within this insertion.
                if(group.Length == 0)
                {
                    groups.Add(group, "");
                    continue;
                }
                string mapped;

                do
                {
                    mapped = "Subflow-" + Guid.NewGuid().ToString("N");
                } while(!usedGroups.Add(mapped));
                groups.Add(group, mapped);
            }
            var expanded = template.Definition.Tools.Select(t => t with { Id = ids[t.Id], Flow = t.Flow! with { Dependencies = t.Flow.Dependencies.Select(id => ids[id]).ToArray(), ImageInput = Map(t.Flow.ImageInput), FixtureInput = Map(t.Flow.FixtureInput), ConditionInput = Map(t.Flow.ConditionInput), Group = groups[t.Flow.Group] } }).ToArray();
            var next     = target with { Tools = [.. target.Tools, .. expanded], FlowParallelism = target.FlowParallelism ?? template.Definition.FlowParallelism, PublishedBy = null, PublishedAt = null };
            RecipeRepository.Validate(next, targetGolden, true, requireJudgment: false);

            // Round-trip the canonical Recipe codec to isolate arrays and ensure the
            // result is exactly what normal draft/publish will persist. No template ID
            // or template file location is present in the expanded definition.
            var copy = RecipeXml.ParsePayload(RecipeXml.CreatePayload(next, null)).Recipe;
            return copy;
        }

        private string FilePath(Guid id) => Path.Combine(_directory, id.ToString("N") + ".xml");

        private static bool RequiresGolden(IEnumerable<InspectionTool> tools) => tools.Any(t => RecipeRepository.RequiresGolden(t.Kind) || PreprocessingRules.UsesGolden(t));

        private static string GoldenHash(byte[]? golden)
        {
            if(golden is null || golden.Length is <= 0 or > RecipeRepository.MaxEncodedBytes)
            {
                throw new InvalidDataException("子流程需要明確且有效的基準圖。");
            }
            return ResultFileCodec.Hash(golden);
        }

        // Context identity also distinguishes absence from presence. Do not serialize
        // camera IDs, lighting notes or calibration material into a reusable fragment.
        private static string ContextHash(Recipe source)
        {
            var context = new Recipe(ContextId, 1, "SubflowContext", "", []) { Calibration = source.Calibration, CalibrationReference = source.CalibrationReference, PlanarCalibration = source.PlanarCalibration, Acquisition = source.Acquisition, Lighting = source.Lighting };
            return ResultFileCodec.Hash(RecipeXml.Serialize(RecipeXml.CreatePayload(context, null)));
        }

        private void ValidateResources(Recipe recipe, byte[]? golden, string? expectedGolden)
        {
            if(RequiresGolden(recipe.Tools) != expectedGolden is not null)
            {
                throw new InvalidDataException("模板的基準圖依賴宣告與工具不符。");
            }

            if(expectedGolden is not null)
            {
                if(GoldenHash(golden) != expectedGolden)
                {
                    throw new InvalidDataException("目標基準圖 SHA-256 與子流程來源不符。");
                }
                using var image = NativeInspector.Open(golden!);

                // Verify the persisted geometry contract; calibration is pinned by
                // context identity and publication independently verifies validity.
                foreach(var tool in recipe.Tools.Where(t => RecipeRepository.RequiresGolden(t.Kind)))
                {
                    var region = tool.Kind switch
                                 {
                                     ToolKind.TemplateLocation => tool.Template!.ReferenceRegion,
                                     ToolKind.FeatureLocation  => tool.Feature!.ReferenceRegion,
                                     var _                     => tool.Region,
                                 };

                    if(region is not null && !region.Fits(image.Width, image.Height))
                    {
                        throw new InvalidDataException("子流程基準圖 ROI 超出影像。");
                    }

                    if(tool.Kind == ToolKind.FeatureLocation && image.BitDepth != 8)
                    {
                        throw new InvalidDataException("特徵定位需要 8-bit 基準圖。");
                    }

                    if(tool.Shapes is { } shapes)
                    {
                        using var mask = NativeRoiMask.Rasterize(image.Width, image.Height, shapes);
                    }
                }
            }

            foreach(var tool in recipe.Tools)
            {
                if((tool.Caliper?.World is not null || tool.Composite?.World == true) && recipe.PlanarCalibration is null)
                {
                    throw new InvalidDataException("子流程實體量測需要已鎖定的平面校正。");
                }

                // Validate even disabled tool resource references; later enabling them
                // must never silently substitute a different model or traineddata.
                if(AiToolRules.IsAi(tool.Kind))
                {
                    _ = AiToolRules.Resolve(new AiModelRepository(Path.Combine(_dataRoot, "AI")), tool);
                }

                if(tool.Kind == ToolKind.OcrText)
                {
                    _ = IndustrialTextRules.Resolve(new OcrDataRepository(Path.Combine(_dataRoot, "OCR")), tool.Ocr!);
                }
            }
        }

        private static XElement Body(SubflowTemplate t) => new("Subflow", new XAttribute("version", 1), new XElement("Id", t.Id.ToString("N")), new XElement("Name", t.Name), new XElement("Actor", t.Actor), new XElement("CreatedUtc", t.CreatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)), new XElement("ContextSha256", t.ContextSha256), new XElement("GoldenSha256", t.GoldenSha256 ?? ""), RecipeXml.CreatePayload(t.Definition, null));

        private static byte[] Encode(SubflowTemplate t)
        {
            var body = Body(t);
            return RecipeXml.Serialize(new XElement("SubflowEnvelope", new XAttribute("sha256", ResultFileCodec.Hash(RecipeXml.Serialize(body))), body));
        }

        private static SubflowTemplate Decode(byte[] bytes, Guid expectedId)
        {
            try
            {
                using var stream   = new MemoryStream(bytes, writable: false);
                using var reader   = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes });
                var       document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
                var       root     = document.Root                     ?? throw new InvalidDataException("子流程缺少 XML 根節點。");
                var       body     = root.Element("Subflow")           ?? throw new InvalidDataException("子流程缺少內容。");
                string    hash     = (string?)root.Attribute("sha256") ?? "";

                if(root.Name != "SubflowEnvelope" || root.Attributes().Count() != 1 || root.Nodes().Count() != 1 || document.Nodes().Count() != 1 || !IsHash(hash) || hash != ResultFileCodec.Hash(RecipeXml.Serialize(body)))
                {
                    throw new InvalidDataException("子流程 SHA-256 或封裝無效。");
                }
                string Field(string name) => body.Element(name)?.Value ?? throw new InvalidDataException("子流程缺少 " + name);
                Guid   id      = Guid.ParseExact(Field("Id"), "N");
                string name    = RequireText(Field("Name"), 100, "模板名稱"), actor = RequireText(Field("Actor"), 64, "操作者");
                var    created = DateTimeOffset.ParseExact(Field("CreatedUtc"), "O", CultureInfo.InvariantCulture);
                string context = Field("ContextSha256"), golden = Field("GoldenSha256");

                if(id == Guid.Empty || id != expectedId || created.Offset != TimeSpan.Zero || created == default(DateTimeOffset) || !IsHash(context) || (golden.Length != 0 && !IsHash(golden)))
                {
                    throw new InvalidDataException("子流程識別、時間或資源 SHA-256 無效。");
                }
                (Recipe Recipe, byte[]? GoldenSample) parsed     = RecipeXml.ParsePayload(body.Element("Payload") ?? throw new InvalidDataException("子流程缺少工具。"));
                Recipe                                definition = parsed.Recipe;

                if(parsed.GoldenSample is not null || definition.Id != id || definition.Version != 1 || definition.Product != name || definition.PartNumber != "" || definition.FlowParallelism is null || definition.Tools.Length == 0 || !definition.Tools.Any(t => t.Enabled) || definition.Calibration is not null || definition.CalibrationReference is not null || definition.PlanarCalibration is not null || definition.Acquisition is not null || definition.Lighting is not null || definition.CreatedBy is not null || definition.CreatedAt is not null || definition.ModifiedBy is not null || definition.ModifiedAt is not null || definition.PublishedBy is not null || definition.PublishedAt is not null || RequiresGolden(definition.Tools) != (golden.Length != 0))
                {
                    throw new InvalidDataException("子流程必須只包含封閉 DAG 工具及明確資源識別。");
                }
                RecipeRepository.Validate(definition, null, false, requireJudgment: false);
                SubflowTemplate template = new(id, name, actor, created, hash, context, golden.Length == 0 ? null : golden, definition);

                if(!bytes.AsSpan().SequenceEqual(Encode(template)))
                {
                    throw new InvalidDataException("子流程 XML 非標準格式或含未知欄位。");
                }
                return template;
            }
            catch(Exception ex) when(ex is XmlException or FormatException or OverflowException or ArgumentException)
            {
                throw new InvalidDataException("子流程 XML 或 DAG 無效。", ex);
            }
        }

        private static bool IsHash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigitUpper);

        private static string RequireText(string value, int max, string label)
        {
            if(string.IsNullOrWhiteSpace(value) || value.Length > max || value != value.Trim() || value.Any(char.IsControl))
            {
                throw new ArgumentException(label + "無效。");
            }
            return value;
        }

        private static void RequirePlainChain(string path, bool directory, bool allowMissing)
        {
            for(string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current), directory = true)
            {
                try
                {
                    FileAttributes attr = File.GetAttributes(current);

                    if((attr & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 || (attr & FileAttributes.Directory) != 0 != directory)
                    {
                        throw new InvalidDataException("子流程路徑不是安全的一般檔案或目錄。");
                    }
                }
                catch(FileNotFoundException) when(allowMissing)
                {
                }
                catch(DirectoryNotFoundException) when(allowMissing)
                {
                }
            }
        }
    }
}
