using System.Text;

namespace VisionPro
{
    internal static class AcquisitionVerification
    {
        internal static void Run(string parent) => Task.Run(() => RunAsync(parent)).GetAwaiter().GetResult();

        private static async Task RunAsync(string parent)
        {
            string root = Path.Combine(parent, "acquisition-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var             models     = new AiModelRepository(Path.Combine(root, "AI"));
            var             recipes    = new RecipeRepository(Path.Combine(root,  "Recipes"), models);
            var             results    = new ResultRepository(Path.Combine(root,  "Results"));
            var             runtime    = new Runtime(results);
            var             history    = new HistoryReviewService(results, recipes, runtime);
            string          mono       = Write("mono.pgm",       "P5", 64, 48, 64 * 48);
            string          wrongSize  = Write("wrong-size.pgm", "P5", 32, 48, 32 * 48);
            string          color      = Write("color.ppm",      "P6", 64, 48, 64 * 48 * 3);
            var             tool       = new InspectionTool(Guid.NewGuid(), "亮區", ToolKind.Bright, true, null, 200, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var             definition = new Recipe(Guid.NewGuid(), 1, "取像配方", "CAPTURE", [tool]) { Acquisition = new AcquisitionRequirement("fixture-camera", 64, 48, FramePixelFormat.Mono8), Lighting = new ManualLighting("人工環形光", "人工確認 50%\n不可視為實際光照量測。") };
            PublishedRecipe published  = recipes.Publish(definition, null);
            PublishedRecipe restored   = recipes.LoadPublished(definition.Id, published.Recipe.Version);
            Check(restored.Recipe.Acquisition == definition.Acquisition && restored.Recipe.Lighting == definition.Lighting && restored.Hash == published.Hash, "XML immutable snapshot");
            AdvancedPipelineVerification.ValidateSchema(Path.Combine(root, "Recipes", "published", definition.Id.ToString("N"), "00000001.xml"));
            PublishedRecipe copy = recipes.CopyDraft(restored.Recipe, null, "QA", "複製取像");
            Check(copy.Recipe.Acquisition == definition.Acquisition && copy.Recipe.Lighting == definition.Lighting, "draft copy preserves settings");
            RecipePackage package = new(recipes, models);
            string        zip     = Path.Combine(root, "portable.vrecipe");
            package.ExportPublished(definition.Id, 1, zip, "QA", _ => "Self-authored fixture; redistribution permitted.");
            PublishedRecipe imported = package.ImportDraft(zip, "QA", _ => true);
            Check(imported.Recipe.Acquisition == definition.Acquisition && imported.Recipe.Lighting == definition.Lighting, "portable ZIP round trip");
            using InspectionOutput good = await Inspect(new FileImageSource(mono, "fixture-camera"), mono, "CAPTURE-OK");
            Check(good.Record.Status == InspectionStatus.OK && good.Record.Frame is { Width: 64, Height: 48, PixelFormat: FramePixelFormat.Mono8, CameraId: "fixture-camera" }, "real accepted frame");
            NeverAcquire never = new();

            using(InspectionOutput rejected = await Inspect(never, "not-acquired", "CAMERA-ERROR"))
            {
                Check(rejected.Record.Status == InspectionStatus.ERROR && never.Calls == 0 && rejected.Record.Frame is null && rejected.Record.SourceHash.Length == 0 && rejected.Record.Tools.All(t => t.Status == InspectionStatus.NOT_INSPECTED), "camera mismatch before acquisition");
            }
            using InspectionOutput badSize   = await Inspect(new FileImageSource(wrongSize, "fixture-camera"), wrongSize, "SIZE-ERROR");
            using InspectionOutput badFormat = await Inspect(new FileImageSource(color,     "fixture-camera"), color,     "FORMAT-ERROR");

            foreach(InspectionOutput output in new[] { badSize, badFormat })
            {
                Check(output.Record.Status == InspectionStatus.ERROR && output.Record.Frame is not null && output.Record.Tools.All(t => t.Status == InspectionStatus.NOT_INSPECTED) && results.ReadSource(output.Record.RequestId) is { Length: > 0 } bytes && ResultFileCodec.Hash(bytes) == output.Record.SourceHash, "invalid frame preserved for diagnostics, no tools executed");
                Check(!(await history.LoadAsync(output.Record.RequestId)).CanReplay,                                                                                                                                                                                                                                    "historical nonconforming frame blocked");
            }

            using(InspectionOutput preview = await runtime.InspectAsync(published, mono, "PREVIEW", "", TimeSpan.FromSeconds(10), CancellationToken.None, persist: false, render: false))
            {
                Check(preview.Record.Status == InspectionStatus.OK, "engineering file preview may use a different camera ID");
            }

            using(InspectionOutput preview = await runtime.InspectAsync(published, wrongSize, "PREVIEW", "", TimeSpan.FromSeconds(10), CancellationToken.None, persist: false, render: false))
            {
                Check(preview.Record.Status == InspectionStatus.ERROR, "engineering preview still enforces image shape");
            }

            using(HistoryReplayResult replay = await history.ReplayAsync(good.Record.RequestId, TimeSpan.FromSeconds(10), render: false))
            {
                Check(replay.Output.Record.Status == InspectionStatus.OK && replay.Output.Record.CameraId == "history-replay", "history verifies original camera and replay's actual decoded image");
            }
            Check(results.Count(new ResultRepository.Filter()).Total == 4, "preview and replay never commit");
            Reject(() => recipes.Publish(definition with { Acquisition = definition.Acquisition! with { CameraId = @"C:\camera" } },             null));
            Reject(() => recipes.Publish(definition with { Acquisition = definition.Acquisition! with { Width = 0 } },                           null));
            Reject(() => recipes.Publish(definition with { Acquisition = definition.Acquisition! with { PixelFormat = (FramePixelFormat)999 } }, null));
            Reject(() => recipes.Publish(definition with { Lighting = new ManualLighting("", "invalid") },                                       null));

            string Write(string filename, string type, int width, int height, int length)
            {
                string path = Path.Combine(root, filename);
                File.WriteAllBytes(path, Encoding.ASCII.GetBytes($"{type}\n{width} {height}\n255\n").Concat(new byte[length]).ToArray());
                return path;
            }

            Task<InspectionOutput> Inspect(IImageSource source, string path, string serial) => runtime.InspectAsync(published, source, path, serial, "CAPTURE", TimeSpan.FromSeconds(10), CancellationToken.None, render: false);
        }

        private static void Check(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException("Acquisition verification: " + message);
            }
        }

        private static void Reject(Action operation)
        {
            try
            {
                operation();
            }
            catch(ArgumentException)
            {
                return;
            }
            throw new InvalidDataException("Invalid acquisition requirements were accepted.");
        }

        private sealed class NeverAcquire : IImageSource
        {
            internal int    Calls    { get; private set; }
            public   string CameraId { get => "different-camera"; }

            public Task<ImageFrame> AcquireAsync(ImageRequest request, CancellationToken token)
            {
                Calls++;
                throw new InvalidOperationException("Must not acquire mismatched camera");
            }
        }
    }
}
