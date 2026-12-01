using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace VisionPro
{
    internal static class BoundCalibrationPackageVerification
    {
        internal static void Run(string parent)
        {
            string root = Path.Combine(parent, "bound-package-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            const string rights        = "Self-authored QA fixture; commercial use and redistribution permitted.";
            var          now           = DateTimeOffset.UtcNow;
            var          sourceCal     = new CalibrationRepository(Path.Combine(root, "source", "Calibration"));
            var          sourceModels  = new AiModelRepository(Path.Combine(root,     "source", "AI"));
            var          sourceRecipes = new RecipeRepository(Path.Combine(root,      "source", "Recipes"), sourceModels, calibrations: sourceCal);
            var          exporter      = new RecipePackage(sourceRecipes, sourceModels);
            var          model         = new CalibrationModel(120, 100, 6, 5, 10, [100, 0, 60, 0, 100, 50, 0, 0, 1], new double[5], 0, new double[5]) { BoardKind = CalibrationBoardKind.Charuco, MarkerMillimeters = 7, Dictionary = 0 };
            var          samples       = Enumerable.Range(0, 5).Select(i => new CalibrationSample($"view{i}.png", Hash([(byte)i]), 0)).ToArray();
            var          metric        = new MetricScale(.5, 5, 10, "QA standard");
            var          fixture       = new FixtureFrame(10, 20, "QA origin");
            var          calibration   = sourceCal.Publish(Guid.NewGuid(), "QA calibration", "QA", now.AddMinutes(-1), now.AddDays(1), model, samples, metric, fixture);
            var          reference     = new CalibrationReference(calibration.Id, calibration.Version);
            string       calEntry      = $"calibration/{calibration.Id:N}/{calibration.Version:D8}/snapshot.xml";
            byte[]       calBytes      = CalibrationRepository.ExportSnapshot(calibration);
            string       calPath       = Path.Combine(root, "source", "Calibration", calibration.Id.ToString("N"), "00000001.xml");
            Require(File.ReadAllBytes(calPath).SequenceEqual(calBytes), "source calibration canonical bytes");
            PlanarPoint[]  pixels     = [new(10, 10), new(100, 10), new(100, 80), new(10, 80), new(40, 30), new(70, 60)];
            var            planeModel = NativePlanarCalibration.Solve(120, 100, pixels.Select(p => new PlanarCorrespondence(p, new PlanarPoint(.5 * p.X, .5 * p.Y))).ToArray());
            var            plane      = new PlanarCalibrationRepository(Path.Combine(root, "source", "Planar")).Publish(Guid.NewGuid(), "plane", "QA", now.AddMinutes(-1), now.AddDays(1), PlanarImagePlane.Undistorted, PlanarCalibrationRepository.Hash(CalibrationRepository.Payload(calibration)), planeModel, .001, [new PlanarStandard("independent", new PlanarPoint(20, 20), new PlanarPoint(80, 60), Math.Sqrt(3600 + 1600) / 2, .001)]);
            InspectionTool bright     = new(Guid.NewGuid(), "Bright", ToolKind.Bright, true, new Roi(10, 10, 40, 40), 200, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3);
            string         onnx       = Path.Combine(root, "fixture.onnx");
            File.WriteAllBytes(onnx, AiVerification.FlattenModel(1, 1, 2));
            AiModelVersion  ai             = sourceModels.Import(Guid.NewGuid(), "QA model", "QA", rights, onnx, new AiModelSettings("pixels", "scores", 2, 1, 1, 1f / 255, 0, AiOutputKind.Probabilities, "dark\nlight"));
            InspectionTool  aiTool         = bright with { Id = Guid.NewGuid(), Name = "disabled AI", Kind = ToolKind.AiClassification, Enabled = false, Region = null, Ai = new AiInspectionLimits(ai.Id, ai.Version, ai.ManifestSha256, 1, .9) };
            byte[]          golden         = Pgm(120, 100);
            Recipe          recipe         = new(Guid.NewGuid(), 1, "bound package", "QA", [bright, aiTool]) { CalibrationReference = reference, PlanarCalibration = plane, Acquisition = new AcquisitionRequirement(null, 120, 100, FramePixelFormat.Mono8) };
            PublishedRecipe published      = sourceRecipes.Publish(recipe, golden, "QA");
            string          publishedPath  = Path.Combine(root, "source", "Recipes", "published", recipe.Id.ToString("N"), "00000001.xml");
            byte[]          publishedBytes = File.ReadAllBytes(publishedPath);
            string          package        = Path.Combine(root, "bound.vrecipe");
            List<string>    approvals      = new();

            exporter.ExportPublished(recipe.Id, 1, package, "QA", r =>
            {
                approvals.Add(r.Path);
                return rights;
            });
            byte[]            packageBytes = File.ReadAllBytes(package);
            RecipePackageInfo info         = exporter.Inspect(package);
            Require(info.RecipeHash == published.Hash && info.Resources.Length == 4 && info.Resources.Single(r => r.Path == calEntry).Sha256 == Hash(calBytes) && approvals.Contains(calEntry), "manifest and separate calibration rights");
            string denied = Path.Combine(root, "denied.vrecipe");
            Reject(() => exporter.ExportPublished(recipe.Id, 1, denied, "QA", r => r.Path == calEntry ? null : rights), "denied calibration export");
            Require(!File.Exists(denied), "denied package not published");
            string                destination   = Path.Combine(root, "target");
            CalibrationRepository targetCal     = new(Path.Combine(destination, "Calibration"));
            AiModelRepository     targetModels  = new(Path.Combine(destination, "AI"));
            RecipeRepository      targetRecipes = new(Path.Combine(destination, "Recipes"), targetModels, calibrations: targetCal);
            RecipePackage         importer      = new(targetRecipes, targetModels);
            void Empty() => Require(targetCal.List().Count == 0 && targetModels.List().Count == 0 && targetRecipes.ListDrafts().Count == 0 && targetRecipes.ListPublished().Count == 0, "rejected package wrote resources");
            Reject(() => importer.ImportDraft(package, "QA", _ => false), "import rights");
            Empty();
            string bad = Path.Combine(root, "bad.vrecipe");

            void Mutate(Action<Dictionary<string, byte[]>, XElement> action)
            {
                Dictionary<string, byte[]> entries;

                using(ZipArchive zip = ZipFile.OpenRead(package))
                {
                    entries = zip.Entries.ToDictionary(e => e.FullName, e =>
                    {
                        using Stream       input = e.Open();
                        using MemoryStream ms    = new();
                        input.CopyTo(ms);
                        return ms.ToArray();
                    }, StringComparer.Ordinal);
                }
                XElement manifest = XElement.Parse(Encoding.UTF8.GetString(entries["manifest.xml"]), LoadOptions.PreserveWhitespace);
                action(entries, manifest);
                XElement payload   = manifest.Element("Payload")!;
                XElement resources = payload.Element("Resources")!;

                foreach(XElement r in resources.Elements("Resource"))
                {
                    string path = (string)r.Attribute("path")!;
                    r.SetAttributeValue("length", entries[path].Length);
                    r.SetAttributeValue("sha256", Hash(entries[path]));
                }
                resources.ReplaceNodes(resources.Elements("Resource").OrderBy(e => (string)e.Attribute("path")!, StringComparer.Ordinal).ToArray());
                manifest.SetAttributeValue("sha256", Hash(RecipeXml.Serialize(payload)));
                entries["manifest.xml"] = RecipeXml.Serialize(manifest);
                using FileStream file   = new(bad, FileMode.Create);
                using ZipArchive output = new(file, ZipArchiveMode.Create);

                foreach(KeyValuePair<string, byte[]> e in entries)
                {
                    using Stream stream = output.CreateEntry(e.Key).Open();
                    stream.Write(e.Value);
                }
            }

            void Bad(Action<Dictionary<string, byte[]>, XElement> mutation, string reason)
            {
                Mutate(mutation);
                Reject(() => importer.ImportDraft(bad, "QA", _ => true), reason);
                Empty();
            }

            Bad((entries, manifest) =>
            {
                entries.Remove(calEntry);
                manifest.Descendants("Resource").Single(r => (string?)r.Attribute("path") == calEntry).Remove();
            }, "missing calibration with rehashed manifest");
            Bad((entries, _) => entries[calEntry] = CalibrationRepository.ExportSnapshot(calibration with { Id = Guid.NewGuid() }), "wrong calibration id");
            Bad((entries, _) => entries[calEntry] = CalibrationRepository.ExportSnapshot(calibration with { Version = 2 }),         "wrong calibration version");
            Bad((entries, _) => entries[calEntry] = CalibrationRepository.ExportSnapshot(calibration with { Name = "altered" }),    "planar identity mismatch");
            Bad((entries, _) => entries[calEntry] = Encoding.UTF8.GetBytes(" " + Encoding.UTF8.GetString(calBytes)),                "noncanonical calibration");

            Bad((entries, manifest) =>
            {
                string extra = $"calibration/{Guid.NewGuid():N}/00000001/snapshot.xml";
                entries.Add(extra, calBytes);
                XElement original   = manifest.Descendants("Resource").Single(r => (string?)r.Attribute("path") == calEntry);
                XElement additional = new(original);
                additional.SetAttributeValue("path", extra);
                original.AddAfterSelf(additional);
            }, "extra calibration resource");
            Bad((_, manifest) => manifest.Descendants("Resource").Single(r => (string?)r.Attribute("path") == calEntry).Element("LicenseDeclaration")!.Value = "unknown", "invalid calibration rights");

            void ChangeRecipe(Dictionary<string, byte[]> entries, XElement manifest, Recipe value, byte[] image)
            {
                XElement payload = RecipeXml.CreatePayload(value, image);
                string   hash    = Hash(RecipeXml.Serialize(payload));
                entries["recipe.xml"]                                     = RecipeXml.Serialize(new XElement("RecipeEnvelope", new XAttribute("sha256", hash), payload));
                manifest.Element("Payload")!.Element("RecipeHash")!.Value = hash;
            }

            Bad((entries, manifest) => ChangeRecipe(entries, manifest, published.Recipe,                                                                                                                     Pgm(119, 100)), "wrong golden dimensions");
            Bad((entries, manifest) => ChangeRecipe(entries, manifest, published.Recipe with { PlanarCalibration = null, Acquisition = new AcquisitionRequirement(null, 119, 100, FramePixelFormat.Mono8) }, golden),        "wrong acquisition dimensions");
            Bad((entries, manifest) => ChangeRecipe(entries, manifest, published.Recipe with { PlanarCalibration = null, Calibration = calibration with { Name = "different embedded" } },                   golden),        "embedded/reference mismatch");
            string                conflictRoot    = Path.Combine(root, "conflict");
            CalibrationRepository conflictCal     = new(Path.Combine(conflictRoot, "Calibration"));
            CalibrationVersion    conflict        = conflictCal.Publish(calibration.Id, "different local calibration", "QA", calibration.CreatedUtc, calibration.ExpiresUtc, model, samples, metric, fixture);
            AiModelRepository     conflictModels  = new(Path.Combine(conflictRoot, "AI"));
            RecipeRepository      conflictRecipes = new(Path.Combine(conflictRoot, "Recipes"), conflictModels, calibrations: conflictCal);
            Reject(() => new RecipePackage(conflictRecipes, conflictModels).ImportDraft(package, "QA", _ => true), "destination calibration conflict");
            Require(conflictModels.List().Count == 0 && conflictRecipes.ListDrafts().Count == 0 && CalibrationRepository.ExportSnapshot(conflictCal.Load(conflict.Id, conflict.Version)).SequenceEqual(CalibrationRepository.ExportSnapshot(conflict)), "conflict performed writes");
            PublishedRecipe draft = importer.ImportDraft(package, "QA", p => p.Resources.Any(r => r.Path == calEntry));
            Require(!draft.IsPublished && draft.Recipe.Id != recipe.Id && draft.Recipe.CalibrationReference is null && draft.Recipe.Calibration is { } embedded && CalibrationRepository.ExportSnapshot(embedded).SequenceEqual(calBytes) && draft.Recipe.PlanarCalibration?.Sha256 == plane.Sha256 && draft.GoldenSample!.SequenceEqual(golden) && targetCal.List().Count == 0 && targetModels.List().Count == 1, "self-contained import semantics");
            PublishedRecipe loaded = targetRecipes.LoadDraft(draft.Recipe.Id);
            Require(loaded.Recipe.CalibrationReference is null && loaded.Recipe.Calibration is { } stored && CalibrationRepository.ExportSnapshot(stored).SequenceEqual(calBytes), "persisted calibration identity");
            PublishedRecipe    targetPublished = targetRecipes.Publish(loaded.Recipe, loaded.GoldenSample, "QA");
            using VisionImage  image           = NativeInspector.Open(golden);
            using VisionImage? corrected       = Runtime.PrepareFrame(targetPublished, image, now);
            Require(corrected is { Width: 120, Height: 100 }               && targetCal.List().Count == 0,                                                                                          "portable calibration executes without external repo");
            Require(File.ReadAllBytes(package).SequenceEqual(packageBytes) && File.ReadAllBytes(publishedPath).SequenceEqual(publishedBytes) && File.ReadAllBytes(calPath).SequenceEqual(calBytes), "source immutable bytes changed");

            // Unbound recipe remains the existing recipe+manifest format.
            PublishedRecipe plain        = sourceRecipes.Publish(new Recipe(Guid.NewGuid(), 1, "plain", "QA", [bright]), null, "QA");
            string          plainPackage = Path.Combine(root, "plain.vrecipe");
            exporter.ExportPublished(plain.Recipe.Id, 1, plainPackage, "QA", _ => rights);
            Require(exporter.Inspect(plainPackage).Resources is [{ Path: "recipe.xml" }], "unbound package format changed");
        }

        private static byte[] Pgm(int w, int h) => Encoding.ASCII.GetBytes($"P5\n{w} {h}\n255\n").Concat(Enumerable.Repeat((byte)50, w * h)).ToArray();

        private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

        private static void Require(bool ok, string reason)
        {
            if(!ok)
            {
                throw new InvalidDataException("Bound calibration package: " + reason);
            }
        }

        private static void Reject(Action action, string reason)
        {
            try
            {
                action();
            }
            catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or OperationCanceledException)
            {
                return;
            }
            throw new InvalidDataException("Bound calibration package unexpectedly accepted: " + reason);
        }
    }
}
