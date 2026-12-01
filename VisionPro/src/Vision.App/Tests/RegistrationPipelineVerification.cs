using System.Text;

namespace VisionPro
{
    internal static class RegistrationPipelineVerification
    {
        internal static void Run(string parent)
        {
            string root = Path.Combine(parent, "register-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(root);
            var       recipes = new RecipeRepository(Path.Combine(root, "Recipes"));
            var       results = new ResultRepository(Path.Combine(root, "Results"));
            var       runtime = new Runtime(results);
            const int w       = 160, h = 128, dx = 5, dy = -4;
            var       random  = new Random(274);
            var       pixels  = new byte[w * h];
            random.NextBytes(pixels);
            byte[] shifted = new byte[pixels.Length];

            for(int y = 0; y < h; y++)
                for(int x = 0; x < w; x++)
                    shifted[y * w + x] = pixels[Math.Clamp(y - dy, 0, h - 1) * w + Math.Clamp(x - dx, 0, w - 1)];
            byte[] Pgm(byte[] data) => [.. Encoding.ASCII.GetBytes($"P5\n{w} {h}\n255\n"), .. data];
            byte[] golden = Pgm(pixels);
            string source = Path.Combine(root, "part.pgm");
            File.WriteAllBytes(source, Pgm(shifted));
            var tool   = new InspectionTool(Guid.NewGuid(), "registration", ToolKind.Registration, true, new Roi(16, 16, 128, 96), 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Registration = new RegistrationLimits(RegistrationMode.PhaseCorrelation, 10, .8, .04, .3, 6) };
            var recipe = new Recipe(Guid.NewGuid(), 1, "Registration", "", [tool]);

            foreach(var mode in Enum.GetValues<RegistrationMode>())
            {
                var configured = tool with { Registration = tool.Registration! with { Mode = mode } };
                var published  = recipes.Publish(recipe with { Tools = [configured] }, golden);
                var loaded     = recipes.LoadPublished(recipe.Id, published.Recipe.Version);
                Require(loaded.Recipe.Tools.Single() == configured, "registration XML roundtrip");
                AdvancedPipelineVerification.ValidateSchema(Path.Combine(root, "Recipes", "published", recipe.Id.ToString("N"), $"{published.Recipe.Version:D8}.xml"));
                using var outcome = Inspect(loaded);
                Require(outcome.Record.Status == InspectionStatus.OK && outcome.Overlay is not null, "registration runtime " + mode + ": " + outcome.Record.Detail);
                var metrics = outcome.Record.Tools.Single().Measurements!;
                Require(Math.Abs(metrics.Single(m => m.Name == "配準中心位移 X").Value - dx) <= .5 && Math.Abs(metrics.Single(m => m.Name == "配準中心位移 Y").Value - dy) <= .5, "independent translation truth");
                Require(results.Query(new ResultRepository.Filter(RequestId: outcome.Record.RequestId)).Single().Tools.Single().Measurements!.SequenceEqual(metrics), "registration persisted results");
            }
            var reject = recipes.Publish(recipe with { Tools = [tool with { Registration = tool.Registration! with { AcceptedMaximumShift = 2 } }] }, golden);

            using(var outcome = Inspect(reject))
                Require(outcome.Record.Status == InspectionStatus.NG && outcome.Record.Tools.Single().Measurements!.Single(m => m.Name == "配準中心位移 X").Result == InspectionStatus.NG, "registration confidence pass but position outside tolerance");
            byte[] flat = Pgm(new byte[pixels.Length]);
            File.WriteAllBytes(source, flat);
            var ambiguous = recipes.Publish(recipe, flat);

            using(var outcome = Inspect(ambiguous))
                Require(outcome.Record.Status == InspectionStatus.ERROR, "flat registration must fail closed");
            InspectionOutput Inspect(PublishedRecipe p) => runtime.InspectAsync(p, source, "REG-" + Guid.NewGuid().ToString("N"), "QA", TimeSpan.FromSeconds(15), CancellationToken.None).GetAwaiter().GetResult();
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException(message);
            }
        }
    }
}
