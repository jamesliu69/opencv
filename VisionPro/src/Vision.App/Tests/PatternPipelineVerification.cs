using System.Text;

namespace VisionPro
{
    /// <summary>Real XML, native geometry, runtime judgment, overlay, and persisted result tests.</summary>
    internal static class PatternPipelineVerification
    {
        internal static void Run(string parent)
        {
            string root = Path.Combine(parent, "pattern-pipeline-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var       repo       = new RecipeRepository(Path.Combine(root, "Recipes"));
            string    resultRoot = Path.Combine(root, "Results");
            var       runtime    = new Runtime(new ResultRepository(resultRoot));
            const int w          = 80, h = 64, cx = 30, cy = 26;
            var       reference  = new Roi(4, 5, 11, 9);
            var       search     = new Roi(2, 3, 76, 58);
            byte[]    golden     = new byte[w * h], candidate = new byte[w * h];
            var       random     = new Random(132);

            for(int y = 0; y < reference.Height; y++)
                for(int x = 0; x < reference.Width; x++)
                    golden[(reference.Y + y) * w + reference.X + x] = (byte)random.Next(30, 230);

            // Independent inverse sampling for 90-degree CCW, scale 2; not a native self-generated fixture.
            void PasteRotated(int centerX, int centerY)
            {
                for(int y = centerY - 10; y <= centerY + 10; y++)
                    for(int x = centerX - 8; x <= centerX + 8; x++)
                    {
                        double u  = 5 - (y - centerY) / 2.0;
                        double v  = 4 + (x - centerX) / 2.0;
                        int    u0 = (int)Math.Floor(u),   v0 = (int)Math.Floor(v);
                        int    u1 = Math.Min(u0 + 1, 10), v1 = Math.Min(v0 + 1, 8);
                        double a  = u - u0,               b  = v - v0;
                        byte Pixel(int px, int py) => golden[(reference.Y + py) * w + reference.X + px];
                        candidate[y * w + x] = (byte)Math.Round((1 - b) * ((1 - a) * Pixel(u0, v0) + a * Pixel(u1, v0)) + b * ((1 - a) * Pixel(u0, v1) + a * Pixel(u1, v1)));
                    }
            }

            PasteRotated(cx, cy);
            string source = Path.Combine(root, "part.pgm");
            File.WriteAllBytes(source, Pgm(w, h, candidate));
            byte[] goldenBytes = Pgm(w,       h, golden);
            var    limits      = new PatternSearchLimits(-90, 90, 90, 1, 2, 1, 80, 90, 1.9, 2);
            var    location    = Tool(ToolKind.TemplateLocation, "pattern", search) with { Template = new TemplateLimits(reference, .95, .05) { Pattern = limits } };
            var    recipe      = new Recipe(Guid.NewGuid(), 1, "Pattern", "", [location]);
            var    published   = repo.Publish(recipe, goldenBytes);
            var    read        = repo.LoadPublished(recipe.Id, 1);
            Require(read.Recipe.Tools.Single() == location, "Pattern XML roundtrip");
            AdvancedPipelineVerification.ValidateSchema(Path.Combine(root, "Recipes", "published", recipe.Id.ToString("N"), "00000001.xml"));

            using(var result = Inspect(runtime, read, source, "PASS"))
            {
                Require(result.Record.Status == InspectionStatus.OK && result.Overlay is not null, "Pattern OK and overlay");
                var row   = result.Record.Tools.Single();
                var angle = Measurement(row, "定位角度");
                var scale = Measurement(row, "定位比例");
                Require(angle.Value == 90 && angle.LowerLimit == 80  && angle.UpperLimit == 90 && angle.Result == InspectionStatus.OK, "Angle truth and limits");
                Require(scale.Value == 2  && scale.LowerLimit == 1.9 && scale.UpperLimit == 2  && scale.Result == InspectionStatus.OK, "Scale truth and limits");
                Near(Measurement(row, "定位中心 X").Value,   cx);
                Near(Measurement(row, "定位中心 Y").Value,   cy);
                Near(Measurement(row, "仿射 M00").Value,   0);
                Near(Measurement(row, "仿射 M01").Value,   2);
                Near(Measurement(row, "仿射 M02").Value,   cx - 18);
                Near(Measurement(row, "仿射 M10").Value,   -2);
                Near(Measurement(row, "仿射 M11").Value,   0);
                Near(Measurement(row, "仿射 M12").Value,   cy + 18);
                Near(Measurement(row, "定位角點 1 X").Value, cx - 9);
                Near(Measurement(row, "定位角點 1 Y").Value, cy + 11);
                Require(row.ToolVersion == "ABI2/TemplateLocation/3", "Pattern implementation version");
                var restored = new ResultRepository(resultRoot).Query(new ResultRepository.Filter(RequestId: result.Record.RequestId)).Single().Tools.Single();
                Require(restored.Measurements!.SequenceEqual(row.Measurements!) && restored.ToolVersion == row.ToolVersion, "Persisted pattern measurements/limits");
            }
            var ng             = location with { Template = location.Template! with { Pattern = limits with { AcceptedMinimumAngle = -90, AcceptedMaximumAngle = 0, AcceptedMinimumScale = 1, AcceptedMaximumScale = 1.5 } } };
            var position       = location with { Position = new PositionAcceptance(cx, cy, .1, .1) };
            var positionRecipe = repo.Publish(recipe with { Tools = [position] }, goldenBytes);
            Require(repo.LoadPublished(recipe.Id, positionRecipe.Recipe.Version).Recipe.Tools.Single() == position, "Position acceptance XML roundtrip");
            AdvancedPipelineVerification.ValidateSchema(Path.Combine(root, "Recipes", "published", recipe.Id.ToString("N"), $"{positionRecipe.Recipe.Version:D8}.xml"));

            using(var result = Inspect(runtime, positionRecipe, source, "POSITION-OK"))
            {
                var x = Measurement(result.Record.Tools.Single(), "定位中心 X");
                Require(result.Record.Status == InspectionStatus.OK && x.Nominal == cx && x.LowerLimit == cx - .1 && x.UpperLimit == cx + .1 && x.Result == InspectionStatus.OK, "Position accepted with real measured center");
            }

            using(var result = Inspect(runtime, repo.Publish(recipe with { Tools = [position with { Position = new PositionAcceptance(cx + 3, cy, .1, .1) }] }, goldenBytes), source, "POSITION-NG"))
            {
                var row = result.Record.Tools.Single();
                var x   = Measurement(row, "定位中心 X");
                Require(result.Record.Status == InspectionStatus.NG && x.Result == InspectionStatus.NG && Measurement(row, "定位中心 Y").Result == InspectionStatus.OK && x.Nominal == cx + 3, "Out-of-tolerance label position must be NG");
                Near(x.Value, cx);
                var restored = new ResultRepository(resultRoot).Query(new ResultRepository.Filter(RequestId: result.Record.RequestId)).Single().Tools.Single();
                Require(restored.Measurements!.SequenceEqual(row.Measurements!) && row.ToolVersion?.EndsWith("/Position1", StringComparison.Ordinal) == true, "Position result provenance");
            }
            Reject(() => repo.Publish(recipe with { Tools = [position with { Position = new PositionAcceptance(cx, cy, double.NaN, .1) }] },                      goldenBytes));
            Reject(() => repo.Publish(recipe with { Tools = [position with { Template = position.Template! with { EstablishFixture = true, Pattern = null } }] }, goldenBytes));
            var rejected = repo.Publish(recipe with { Tools = [ng] }, goldenBytes);

            using(var result = Inspect(runtime, rejected, source, "NG"))
            {
                Require(result.Record.Status == InspectionStatus.NG && result.Overlay is not null, "Pose NG still produces geometry");
                var row = result.Record.Tools.Single();
                Require(Measurement(row, "定位角度").Result == InspectionStatus.NG && Measurement(row, "定位比例").Result == InspectionStatus.NG, "Per-measurement NG");
                Near(Measurement(row, "定位角度").Value, 90);
                Near(Measurement(row, "定位比例").Value, 2);
            }
            void RejectPattern(PatternSearchLimits invalid, bool fixture = false) => Reject(() => repo.Publish(recipe with { Tools = [location with { Template = location.Template! with { Pattern = invalid, EstablishFixture = fixture } }] }, goldenBytes));
            RejectPattern(limits, fixture: true);
            RejectPattern(limits with { AngleStep = 31 });
            RejectPattern(limits with { MaximumScale = 4, ScaleStep = .1 });
            RejectPattern(limits with { AcceptedMaximumAngle = 91 });
            RejectPattern(limits with { MinimumScale = double.NaN });
            RejectPattern(limits with { MinimumAngle = -180, MaximumAngle = 180 });
            var downstream = Tool(ToolKind.Bright, "downstream", new Roi(4, 5, 11, 9));
            Reject(() => repo.Publish(recipe with { Tools = [location, downstream with { UseFixture = true }] }, goldenBytes));
            var twoTools = repo.Publish(recipe with { Tools = [location, downstream] }, goldenBytes);
            PasteRotated(60, 43);
            File.WriteAllBytes(source, Pgm(w, h, candidate));

            using(var result = Inspect(runtime, twoTools, source, "DUPLICATE"))
                Require(result.Record.Status == InspectionStatus.ERROR && result.Record.Tools[1].Status == InspectionStatus.NOT_INSPECTED, "Ambiguous localization stops downstream");
            Array.Clear(candidate);
            const int dx = 13, dy = 12;

            for(int y = 0; y < reference.Height; y++)
                Array.Copy(golden, (reference.Y + y) * w + reference.X, candidate, (reference.Y + y + dy) * w + reference.X + dx, reference.Width);

            for(int y = 38; y < 43; y++)
                for(int x = 40; x < 46; x++)
                    candidate[(y + dy) * w + x + dx] = 255;
            File.WriteAllBytes(source, Pgm(w, h, candidate));
            var translatedPosition = position with { Template = position.Template! with { Pattern = null }, Position = new PositionAcceptance(reference.X + dx + 5, reference.Y + dy + 4, .01, .01) };

            using(var result = Inspect(runtime, repo.Publish(recipe with { Tools = [translatedPosition] }, goldenBytes), source, "TRANSLATED-POSITION"))
            {
                Require(result.Record.Status == InspectionStatus.OK, "Translation center acceptance");
                Near(Measurement(result.Record.Tools.Single(), "定位中心 X").Value, reference.X + dx + 5);
            }
            var translation       = location with { Template = location.Template! with { EstablishFixture = true, Pattern = new PatternSearchLimits(0, 0, 1, 1, 1, 1, 0, 0, 1, 1) } };
            var blob              = Tool(ToolKind.BlobAnalysis, "translated blob", new Roi(39, 37, 8, 7)) with { UseFixture = true, Advanced = new AdvancedLimits(AdvancedMetric.TotalArea, false, 30, 30, 30) };
            var translationRecipe = repo.Publish(recipe with { Tools = [translation, blob] }, goldenBytes);

            using(var result = Inspect(runtime, translationRecipe, source, "TRANSLATION"))
            {
                Require(result.Record.Status == InspectionStatus.OK, "Pure translation fixture works");
                Near(Measurement(result.Record.Tools[0], "Fixture X 位移").Value, dx);
                Near(Measurement(result.Record.Tools[0], "Fixture Y 位移").Value, dy);
                Near(Measurement(result.Record.Tools[1], "總面積").Value,          30);
            }
        }

        private static InspectionTool Tool(ToolKind kind, string name, Roi roi) => new(Guid.NewGuid(), name, kind, true, roi, 180, 3, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3);

        private static byte[] Pgm(int w, int h, byte[] pixels) => Encoding.ASCII.GetBytes(FormattableString.Invariant($"P5\n{w} {h}\n255\n")).Concat(pixels).ToArray();

        private static InspectionOutput Inspect(Runtime runtime, PublishedRecipe recipe, string source, string serial) => runtime.InspectAsync(recipe, source, serial, "PATTERN", TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();

        private static ImageMeasurement Measurement(ToolResult result, string name) => result.Measurements!.Single(m => m.Name == name);

        private static void Near(double actual, double expected) => Require(double.IsFinite(actual) && Math.Abs(actual - expected) < 1e-5, $"Geometry truth {expected} != {actual}");

        private static void Require(bool condition, string description)
        {
            if(!condition)
            {
                throw new InvalidDataException("Pattern pipeline: " + description);
            }
        }

        private static void Reject(Action action)
        {
            try
            {
                action();
            }
            catch(ArgumentException)
            {
                return;
            }
            throw new InvalidDataException("Invalid pattern recipe accepted.");
        }
    }
}
