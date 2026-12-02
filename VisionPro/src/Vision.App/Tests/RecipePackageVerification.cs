using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;

namespace VisionPro
{
    internal static class RecipePackageVerification
    {
        /// <summary>驗證自含 AI 配方套件的完整性、資源衝突及匯入重試。</summary>
        internal static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "VisionPro-package-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);

            try
            {
                string source        = Path.Combine(root, "source");
                var    sourceModels  = new AiModelRepository(Path.Combine(source, "AI"));
                var    sourceRecipes = new RecipeRepository(Path.Combine(source,  "Recipes"), sourceModels);
                var    exporter      = new RecipePackage(sourceRecipes, sourceModels);
                string fixture       = Path.Combine(root, "fixture.onnx");
                File.WriteAllBytes(fixture, AiVerification.FlattenModel(1, 1, 2));
                Guid         modelId  = Guid.NewGuid();
                var          settings = new AiModelSettings("pixels", "scores", 2, 1, 1, 1f / 255, 0, AiOutputKind.Probabilities, "dark\nlight");
                const string license  = "Self-authored test fixture; commercial use and redistribution permitted by test author.";
                const string rights   = "Test author confirms commercial use and redistribution rights for these generated fixtures.";
                var          m1       = sourceModels.Import(modelId, "fixture", "QA", license, fixture, settings);
                var          m2       = sourceModels.Import(modelId, "fixture", "QA", license, fixture, settings);
                Require(m2.Version == 2 && m2.ManifestSha256 != m1.ManifestSha256, "Fixture versions not distinct.");
                var    tool        = new InspectionTool(Guid.NewGuid(), "AI", ToolKind.AiClassification, true, null, 10, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Ai = new AiInspectionLimits(modelId, 2, m2.ManifestSha256, 1, .9) };
                var    recipe      = new Recipe(Guid.NewGuid(), 1, "portable", "P1", [tool, tool with { Id = Guid.NewGuid(), Name = "disabled", Enabled = false }]);
                byte[] golden      = [80, 53, 10, 50, 32, 49, 10, 50, 53, 53, 10, 0, 255]; // self-authored PGM 2x1
                var    published   = sourceRecipes.Publish(recipe, golden);
                string packagePath = Path.Combine(root, "portable.vrecipe");
                int    approvals   = 0;

                exporter.ExportPublished(published.Recipe.Id, published.Recipe.Version, packagePath, "QA", resource =>
                {
                    approvals++;
                    return rights;
                });
                var info = exporter.Inspect(packagePath);
                Require(approvals == 2 && info.Resources.Length == 3 && info.RecipeId == published.Recipe.Id && info.RecipeHash == published.Hash && info.Resources.All(r => r.RedistributionDeclaration == rights), "Package deduplication, identity or rights declaration failed.");

                using(var zip = ZipFile.OpenRead(packagePath))
                {
                    Require(zip.Entries.Count == 4 && zip.Entries.All(e => !e.FullName.Contains('\\') && !e.FullName.Contains(':')) && zip.Entries.Single(e => e.FullName.EndsWith("/model.onnx", StringComparison.Ordinal)).FullName.Contains("/00000002/", StringComparison.Ordinal), "Package isn't self-contained/version-pinned.");
                }
                string denied = Path.Combine(root, "denied.vrecipe");
                Reject(() => exporter.ExportPublished(published.Recipe.Id, published.Recipe.Version, denied, "QA", resource => resource.Path == "recipe.xml" ? rights : null));
                Require(!File.Exists(denied), "Denied export created package.");
                Reject(() => exporter.ExportPublished(published.Recipe.Id, published.Recipe.Version, packagePath, "QA", _ => rights));
                string target        = Path.Combine(root, "target");
                var    targetModels  = new AiModelRepository(Path.Combine(target, "AI"));
                var    targetRecipes = new RecipeRepository(Path.Combine(target,  "Recipes"), targetModels);
                var    importer      = new RecipePackage(targetRecipes, targetModels);
                Reject(() => importer.ImportDraft(packagePath, "QA", _ => false));
                Require(targetModels.List().Count == 0 && targetRecipes.ListDrafts().Count == 0, "Rights refusal mutated target repositories.");
                string bad = Path.Combine(root, "bad.vrecipe");

                void Mutate(Action<ZipArchive> change)
                {
                    File.Copy(packagePath, bad, overwrite: true);
                    using var zip = ZipFile.Open(bad, ZipArchiveMode.Update);
                    change(zip);
                }

                void RejectBad()
                {
                    Reject(() => importer.ImportDraft(bad, "QA", _ => true));
                    Require(targetModels.List().Count == 0 && targetRecipes.ListDrafts().Count == 0 && targetRecipes.ListPublished().Count == 0, "Invalid package mutated target.");
                }

                Mutate(zip =>
                {
                    using var entry = zip.CreateEntry("../escape.txt").Open();
                    entry.WriteByte(1);
                });
                RejectBad();

                Mutate(zip =>
                {
                    using var entry = zip.CreateEntry("recipe.xml").Open();
                    entry.WriteByte(1);
                });
                RejectBad();
                Mutate(zip => zip.Entries.Single(e => e.FullName.EndsWith("/model.onnx", StringComparison.Ordinal)).Delete());
                RejectBad();

                Mutate(zip =>
                {
                    var    entry = zip.Entries.Single(e => e.FullName.EndsWith("/model.onnx", StringComparison.Ordinal));
                    string name  = entry.FullName;
                    entry.Delete();
                    using var output = zip.CreateEntry(name).Open();
                    output.Write([1, 2, 3]);
                });
                RejectBad();

                // Even with a recomputed package manifest, non-referenced resources may not enter the repository.
                Mutate(zip =>
                {
                    var      manifest = zip.GetEntry("manifest.xml")!;
                    XElement envelope;

                    using(var input = manifest.Open())
                        envelope = XElement.Load(input, LoadOptions.PreserveWhitespace);
                    var    payload   = envelope.Element("Payload")!;
                    var    list      = payload.Element("Resources")!;
                    var    original  = list.Elements("Resource").Single(e => ((string)e.Attribute("path")!).EndsWith("/model.onnx", StringComparison.Ordinal));
                    string extraPath = $"ai/{Guid.NewGuid():N}/00000001/model.onnx";
                    byte[] extra     = [1];
                    var    item      = new XElement(original);
                    item.SetAttributeValue("path",   extraPath);
                    item.SetAttributeValue("length", 1);
                    item.SetAttributeValue("sha256", Convert.ToHexString(SHA256.HashData(extra)));
                    var all = list.Elements("Resource").Append(item).OrderBy(e => (string)e.Attribute("path")!, StringComparer.Ordinal).ToArray();
                    list.ReplaceNodes(all);
                    envelope.SetAttributeValue("sha256", Convert.ToHexString(SHA256.HashData(RecipeXml.Serialize(payload))));
                    manifest.Delete();

                    using(var output = zip.CreateEntry("manifest.xml").Open())
                        output.Write(RecipeXml.Serialize(envelope));

                    using(var output = zip.CreateEntry(extraPath).Open())
                        output.Write(extra);
                });
                RejectBad();

                // Pre-existing different manifest at exact ID/version must not be overwritten.
                string conflictRoot    = Path.Combine(root, "conflict");
                var    conflictModels  = new AiModelRepository(Path.Combine(conflictRoot, "AI"));
                var    conflictRecipes = new RecipeRepository(Path.Combine(conflictRoot,  "Recipes"), conflictModels);
                _ = conflictModels.Import(modelId, "fixture", "QA", license, fixture, settings);
                var conflict = conflictModels.Import(modelId, "fixture-other", "QA", license, fixture, settings);
                Reject(() => new RecipePackage(conflictRecipes, conflictModels).ImportDraft(packagePath, "QA", _ => true));
                Require(conflictModels.Load(modelId, 2) == conflict && conflictRecipes.ListDrafts().Count == 0 && conflictRecipes.ListPublished().Count == 0, "Conflict overwrote resources or created recipe.");
                var draft = importer.ImportDraft(packagePath, "Importer", p => p.Resources.Length == 3);
                Require(!draft.IsPublished && draft.Recipe.Id != recipe.Id && draft.Recipe.Tools[0].Id != tool.Id && draft.Recipe.Tools[0].Ai == tool.Ai && draft.GoldenSample!.SequenceEqual(golden) && targetModels.List().Count == 1 && targetModels.Load(modelId, 2) == m2 && targetRecipes.ListPublished().Count == 0, "Self-contained recipe/model roundtrip failed.");
                var duplicate = importer.ImportDraft(packagePath, "Importer", _ => true);
                Require(duplicate.Recipe.Id != draft.Recipe.Id && targetModels.List().Count == 1, "Same model snapshot not reused.");
                VerifyInterruptedMultiResourceImport(root, fixture, settings, license, rights);

                // Explicit publication uses the ordinary recipe gate; actual inference works on the target only.
                var       targetPublished = targetRecipes.Publish(draft.Recipe, draft.GoldenSample);
                using var candidate       = NativeInspector.FromSamples([0, 255], 2, 1, 2, PixelFormatKind.Mono8);
                var       predicted       = AiClassifier.Predict(targetModels, targetModels.Load(modelId, 2), candidate, CancellationToken.None);
                Require(targetPublished.IsPublished && predicted.ClassIndex == 1 && predicted.Confidence > .99, "Imported model is not actually executable.");
                var restricted       = sourceModels.Import(Guid.NewGuid(), "restricted", "QA", "僅供測試，不可散布", fixture, settings);
                var restrictedRecipe = sourceRecipes.Publish(recipe with { Id = Guid.NewGuid(), Tools = [tool with { Id = Guid.NewGuid(), Ai = tool.Ai! with { ModelId = restricted.Id, ModelVersion = restricted.Version, ManifestSha256 = restricted.ManifestSha256 } }] }, golden);
                Reject(() => exporter.ExportPublished(restrictedRecipe.Recipe.Id, 1, denied, "QA", _ => rights));
                Require(!File.Exists(denied), "Restricted model was redistributed.");
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        /// <summary>以第一個資源已提交的中斷狀態驗證取消不發布配方，且相同資源可冪等重試。</summary>
        private static void VerifyInterruptedMultiResourceImport(string root, string modelPath, AiModelSettings settings, string license, string rights)
        {
            string sourceRoot = Path.Combine(root, "multi-resource-source");
            string targetRoot = Path.Combine(root, "multi-resource-target");
            var sourceModels = new AiModelRepository(Path.Combine(sourceRoot, "AI"));
            var sourceRecipes = new RecipeRepository(Path.Combine(sourceRoot, "Recipes"), sourceModels);
            Guid firstId = Guid.ParseExact("00000000000000000000000000000001", "N");
            Guid secondId = Guid.ParseExact("00000000000000000000000000000002", "N");
            AiModelVersion firstModel = sourceModels.Import(firstId, "first", "QA", license, modelPath, settings);
            AiModelVersion secondModel = sourceModels.Import(secondId, "second", "QA", license, modelPath, settings);
            InspectionTool firstTool = new(Guid.NewGuid(), "first", ToolKind.AiClassification, true, null, 10, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Ai = new AiInspectionLimits(firstModel.Id, firstModel.Version, firstModel.ManifestSha256, 1, .9) };
            InspectionTool secondTool = new(Guid.NewGuid(), "second", ToolKind.AiClassification, true, null, 10, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Ai = new AiInspectionLimits(secondModel.Id, secondModel.Version, secondModel.ManifestSha256, 1, .9) };
            Recipe recipe = new(Guid.NewGuid(), 1, "two resources", "MR", [firstTool, secondTool]);
            PublishedRecipe published = sourceRecipes.Publish(recipe, null);
            var exporter = new RecipePackage(sourceRecipes, sourceModels);
            string packagePath = Path.Combine(root, "multi-resource.vrecipe");
            exporter.ExportPublished(published.Recipe.Id, published.Recipe.Version, packagePath, "QA", _ => rights);

            var targetModels = new AiModelRepository(Path.Combine(targetRoot, "AI"));
            var targetRecipes = new RecipeRepository(Path.Combine(targetRoot, "Recipes"), targetModels);
            var importer = new RecipePackage(targetRecipes, targetModels);
            string secondDirectory = Path.Combine(targetRoot, "AI", secondId.ToString("N"));
            Directory.CreateDirectory(secondDirectory);
            string secondLockPath = Path.Combine(secondDirectory, ".publish.lock");

            using(FileStream lease = new(secondLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                Reject(() => importer.ImportDraft(packagePath, "QA", _ => true));
                Require(targetModels.List().Count == 1 && targetModels.Load(firstModel.Id, firstModel.Version) == firstModel && targetRecipes.ListDrafts().Count == 0 && targetRecipes.ListPublished().Count == 0, "Failure after the first resource commit created or published a recipe.");
            }

            PublishedRecipe draft = importer.ImportDraft(packagePath, "Importer", _ => true);
            Require(!draft.IsPublished && targetModels.List().Count == 2 && targetModels.Load(firstModel.Id, firstModel.Version) == firstModel && targetRecipes.ListDrafts().Count == 1 && targetRecipes.ListPublished().Count == 0, "Retry failed to reuse the identical committed resource or created a published recipe.");
            Require(targetRecipes.Publish(draft.Recipe, draft.GoldenSample).IsPublished, "Retried multi-resource draft could not be published.");
        }

        // Only call with an independently rights-verified source, e.g. the official
        // tessdata_fast Apache-2.0 eng data. This test never distributes the package.
        internal static void RunOcr(string sourcePath, string expectedSha256, string licenseDeclaration)
        {
            string root = Path.Combine(Path.GetTempPath(), "VisionPro-package-ocr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);

            try
            {
                using(var input = File.OpenRead(sourcePath))
                    Require(Convert.ToHexString(SHA256.HashData(input)) == expectedSha256, "OCR fixture SHA-256 mismatch.");
                const string rights        = "QA confirms verified fixture rights for this isolated package test; no external distribution.";
                string       source        = Path.Combine(root, "source");
                var          sourceModels  = new AiModelRepository(Path.Combine(source, "AI"));
                var          sourceOcr     = new OcrDataRepository(Path.Combine(source, "OCR"));
                var          sourceRecipes = new RecipeRepository(Path.Combine(source,  "Recipes"), sourceModels, sourceOcr);
                var          exporter      = new RecipePackage(sourceRecipes, sourceModels, sourceOcr);
                var          ocr           = sourceOcr.Import(sourcePath, "eng", licenseDeclaration, "QA");
                string       modelPath     = Path.Combine(root, "fixture.onnx");
                File.WriteAllBytes(modelPath, AiVerification.FlattenModel(1, 1, 2));
                var model = sourceModels.Import(Guid.NewGuid(), "fixture", "QA", "Self-authored test fixture, commercial redistribution permitted.", modelPath, new AiModelSettings("pixels", "scores", 2, 1, 1, 1f / 255, 0, AiOutputKind.Probabilities, "dark\nlight"));
                InspectionTool Tool(ToolKind kind) => new(Guid.NewGuid(), kind.ToString(), kind, true, null, 10, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3);
                var aiTool  = Tool(ToolKind.AiClassification) with { Ai = new AiInspectionLimits(model.Id, model.Version, model.ManifestSha256, 1, .9) };
                var ocrTool = Tool(ToolKind.OcrText) with { Ocr = new OcrInspectionLimits("eng", ocr.DataSha256, ocr.ManifestSha256, OcrLayout.Block, "LOT 12345", .5, true) };

                var recipe = new Recipe(Guid.NewGuid(), 1, "mixed", "P2", [
                    aiTool, ocrTool,
                    ocrTool with { Id = Guid.NewGuid(), Enabled = false, Name = "disabled OCR" },
                ]);
                var    published   = sourceRecipes.Publish(recipe, null);
                string packagePath = Path.Combine(root, "mixed.vrecipe");
                int    approvals   = 0;

                exporter.ExportPublished(published.Recipe.Id, published.Recipe.Version, packagePath, "QA", resource =>
                {
                    approvals++;
                    return rights;
                });
                var info = exporter.Inspect(packagePath);
                Require(approvals == 3 && info.Resources.Length == 5 && info.Resources.Count(r => r.Path.StartsWith("ocr/", StringComparison.Ordinal)) == 2 && info.Resources.Single(r => r.Path.EndsWith(".traineddata", StringComparison.Ordinal)).Sha256 == expectedSha256, "Mixed package OCR resource deduplication/hash failed.");
                string target        = Path.Combine(root, "target");
                var    targetModels  = new AiModelRepository(Path.Combine(target, "AI"));
                var    targetOcr     = new OcrDataRepository(Path.Combine(target, "OCR"));
                var    targetRecipes = new RecipeRepository(Path.Combine(target,  "Recipes"), targetModels, targetOcr);
                var    importer      = new RecipePackage(targetRecipes, targetModels, targetOcr);

                try
                {
                    _ = new RecipePackage(targetRecipes, targetModels).ImportDraft(packagePath, "QA", _ => true);
                    throw new Exception("Missing OCR repository was accepted.");
                }
                catch(InvalidOperationException)
                {
                }
                Require(targetModels.List().Count == 0 && targetRecipes.ListDrafts().Count == 0, "Missing OCR repository caused partial import.");
                string brokenPath = Path.Combine(root, "broken.vrecipe");
                File.Copy(packagePath, brokenPath);

                using(var zip = ZipFile.Open(brokenPath, ZipArchiveMode.Update))
                    zip.Entries.Single(e => e.FullName.EndsWith(".traineddata", StringComparison.Ordinal)).Delete();
                Reject(() => importer.ImportDraft(brokenPath, "QA", _ => true));
                Require(targetModels.List().Count == 0 && targetOcr.List().Count == 0 && targetRecipes.ListDrafts().Count == 0, "Missing OCR resource caused partial import.");

                // OCR data bytes match but the immutable manifest does not. The AI
                // resource must not be imported before this conflict is detected.
                string conflictRoot    = Path.Combine(root, "conflict");
                var    conflictModels  = new AiModelRepository(Path.Combine(conflictRoot, "AI"));
                var    conflictOcr     = new OcrDataRepository(Path.Combine(conflictRoot, "OCR"));
                var    conflictRecipes = new RecipeRepository(Path.Combine(conflictRoot,  "Recipes"), conflictModels, conflictOcr);
                var    conflict        = conflictOcr.Import(sourcePath, "eng", licenseDeclaration, "OtherQA");
                Require(conflict.ManifestSha256 != ocr.ManifestSha256, "OCR conflict fixture is not distinct.");
                Reject(() => new RecipePackage(conflictRecipes, conflictModels, conflictOcr).ImportDraft(packagePath, "QA", _ => true));
                Require(conflictModels.List().Count == 0 && conflictOcr.Load("eng", ocr.DataSha256) == conflict && conflictRecipes.ListDrafts().Count == 0 && conflictRecipes.ListPublished().Count == 0, "OCR manifest conflict caused partial import/overwrite.");
                var draft  = importer.ImportDraft(packagePath, "Importer", _ => true);
                var loaded = targetOcr.Load("eng", ocr.DataSha256);
                Require(!draft.IsPublished && draft.Recipe.Tools[1].Ocr == ocrTool.Ocr && loaded.ManifestSha256 == ocr.ManifestSha256 && loaded.DataDirectory != ocr.DataDirectory && loaded.LicenseDeclaration == ocr.LicenseDeclaration && targetModels.Load(model.Id, model.Version) == model && targetRecipes.ListPublished().Count == 0, "Mixed OCR+AI exact-resource import failed.");
                _ = importer.ImportDraft(packagePath, "Importer", _ => true);
                Require(targetModels.List().Count == 1 && targetOcr.List().Count == 1,       "Identical OCR snapshot not reused.");
                Require(targetRecipes.Publish(draft.Recipe, draft.GoldenSample).IsPublished, "Imported mixed recipe could not publish.");
                IndustrialCodesVerification.RunOcr(loaded.DataDirectory, expectedSha256);

                // A test-only/unknown-rights OCR resource cannot be exported even
                // when the callback offers a positive statement.
                string restrictedRoot    = Path.Combine(root, "restricted");
                var    restrictedOcr     = new OcrDataRepository(Path.Combine(restrictedRoot, "OCR"));
                var    restrictedRecipes = new RecipeRepository(Path.Combine(restrictedRoot,  "Recipes"), sourceModels, restrictedOcr);
                var    restricted        = restrictedOcr.Import(sourcePath, "eng", "僅供本機測試，不可散布", "QA");

                var forbidden = restrictedRecipes.Publish(recipe with
                {
                    Id = Guid.NewGuid(), Tools =
                    [
                        ocrTool with { Id = Guid.NewGuid(), Ocr = ocrTool.Ocr! with { ManifestSha256 = restricted.ManifestSha256 } },
                    ],
                }, null);
                string denied = Path.Combine(root, "denied.vrecipe");
                Reject(() => new RecipePackage(restrictedRecipes, sourceModels, restrictedOcr).ExportPublished(forbidden.Recipe.Id, forbidden.Recipe.Version, denied, "QA", _ => rights));
                Require(!File.Exists(denied), "Restricted OCR language data was exported.");
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void Reject(Action action)
        {
            try
            {
                action();
            }
            catch(Exception ex) when(ex is InvalidDataException or IOException or OperationCanceledException or ArgumentException)
            {
                return;
            }
            throw new InvalidOperationException("Invalid/conflicting/unauthorized package was accepted.");
        }
    }
}
