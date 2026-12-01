using System.Text;

namespace VisionPro
{
    internal static class CompositePipelineVerification
    {
        internal static void Run(string parent)
        {
            var root = Path.Combine(parent, "composite-pipeline-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var    repository = new RecipeRepository(Path.Combine(root, "Recipes"));
            var    results    = new ResultRepository(Path.Combine(root, "Results"));
            var    runtime    = new Runtime(results);
            string source     = Path.Combine(root, "source.pgm");
            var    ring       = Tool(ToolKind.RingMeasurement, new Roi(8, 5, 64, 60), AdvancedMetric.CenterOffset, 5, 4.5, 5.5) with { Composite = new CompositeSettings(false, 1, null) };
            WriteImage(80, 70, (x, y) => (x - 38) * (x - 38) + (y - 35) * (y - 35) <= 625 && (x - 41) * (x - 41) + (y - 31) * (y - 31) > 100);
            ImageMeasurement ringResult = Check(ring, InspectionStatus.OK);
            Require(Math.Abs(ringResult.Value - 5) < .2 && ringResult.Unit == "px", "環形中心偏差");
            Check(ring with { Advanced = new AdvancedLimits(AdvancedMetric.OuterDiameter, false, 20, 19, 21) }, InspectionStatus.NG);
            InspectionTool edge = Tool(ToolKind.EdgePairMeasurement, new Roi(10, 5, 20, 30), AdvancedMetric.MinimumDistance, 20, 19.9, 20.1) with { Composite = new CompositeSettings(false, .01, new EdgePairSettings(new Roi(30, 5, 20, 30), CaliperAxis.Horizontal, EdgePolarity.Rising, CaliperAxis.Horizontal, EdgePolarity.Falling, 20, 6)) };
            WriteImage(64, 48, (x, y) => x >= 20 && x < 40);
            ImageMeasurement distance = Check(edge, InspectionStatus.OK);
            Require(Math.Abs(distance.Value - 20) < 1e-6 && distance.Unit == "px", "有限線段真值");
            ImageMeasurement? noIntersection = Check(edge with { Advanced = new AdvancedLimits(AdvancedMetric.IntersectionX, false, 0, 0, 0) }, InspectionStatus.NG, expectMeasurement: false);
            Require(noIntersection is null, "缺少交點不應產生零值");
            PlanarCalibrationVersion calibration   = Calibration(64, 48);
            InspectionTool           worldEdge     = edge with { Advanced = new AdvancedLimits(AdvancedMetric.MinimumDistance, false, 4, 3.99, 4.01), Composite = edge.Composite! with { World = true } };
            ImageMeasurement         worldDistance = Check(worldEdge, InspectionStatus.OK, calibration);
            Require(Math.Abs(worldDistance.Value - 4) < 1e-6 && worldDistance.Unit == "mm", "世界線段量測真值");
            Reject(() => repository.Publish(new Recipe(Guid.NewGuid(), 1, "缺校正",     "", [worldEdge]),                       null));
            Reject(() => repository.Publish(new Recipe(Guid.NewGuid(), 1, "Fixture", "", [edge with { UseFixture = true }]), null));
            WriteImage(40, 35, (x, y) => x >= 10 && x <= 29 && y >= 10 && y <= 24 && !(x >= 16 && x <= 20 && y >= 15 && y <= 19));
            InspectionTool   contour = Tool(ToolKind.ContourArea, new Roi(5, 5, 30, 25), AdvancedMetric.ContourArea, 232, 231.99, 232.01) with { Composite = new CompositeSettings(false, 0, null) };
            ImageMeasurement area    = Check(contour, InspectionStatus.OK);
            Require(Math.Abs(area.Value - 232) < 1e-6 && area.Unit == "px²", "原圖輪廓面積真值");
            InspectionTool   worldContour = contour with { Advanced = new AdvancedLimits(AdvancedMetric.ContourArea, false, 23.2, 23.19, 23.21), Composite = new CompositeSettings(true, 0, null) };
            ImageMeasurement worldArea    = Check(worldContour, InspectionStatus.OK, Calibration(40, 35));
            Require(Math.Abs(worldArea.Value - 23.2) < 1e-6 && worldArea.Unit == "mm²", "世界輪廓面積真值");
            Require(results.Count(new ResultRepository.Filter()).Total == 7,            "正式結果總數");

            ImageMeasurement Check(InspectionTool tool, InspectionStatus expected, PlanarCalibrationVersion? planar = null, bool expectMeasurement = true)
            {
                Recipe          recipe    = new(Guid.NewGuid(), 1, "Composite", "", [tool]) { PlanarCalibration = planar };
                PublishedRecipe published = repository.Publish(recipe, null);
                PublishedRecipe loaded    = repository.LoadPublished(recipe.Id, 1);
                Require(loaded.Recipe.Tools.Single() == tool, "配方 XML 往返");
                AdvancedPipelineVerification.ValidateSchema(Path.Combine(root, "Recipes", "published", recipe.Id.ToString("N"), "00000001.xml"));
                using InspectionOutput outcome = runtime.InspectAsync(loaded, source, Guid.NewGuid().ToString("N"), "QA", TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();
                Require(outcome.Record.Status == expected && outcome.Overlay is not null, outcome.Record.Detail);
                InspectionRecord  record   = results.Query(new ResultRepository.Filter(RequestId: outcome.Record.RequestId)).Single();
                ImageMeasurement? selected = record.Tools.Single().Measurements!.SingleOrDefault(m => m.Result is not null);
                Require(selected is not null == expectMeasurement, "允收結果應與實際有效量測一致");

                if(selected is not null)
                {
                    Require(selected.Nominal == tool.Advanced!.Nominal && selected.LowerLimit == tool.Advanced.Minimum && selected.UpperLimit == tool.Advanced.Maximum && selected.Result == expected, "保存量測允收");
                }
                return selected!;
            }

            void WriteImage(int w, int h, Func<int, int, bool> bright)
            {
                byte[] pixels = new byte[w * h];

                for(int y = 0; y < h; y++)
                {
                    for(int x = 0; x < w; x++)
                    {
                        pixels[y * w + x] = bright(x, y) ? (byte)255 : (byte)0;
                    }
                }
                File.WriteAllBytes(source, Encoding.ASCII.GetBytes(FormattableString.Invariant($"P5\n{w} {h}\n255\n")).Concat(pixels).ToArray());
            }

            PlanarCalibrationVersion Calibration(int w, int h)
            {
                PlanarPoint[]               points = [new(0, 0), new(w - 1, 0), new(w - 1, h - 1), new(0, h - 1)];
                PlanarModel                 model  = NativePlanarCalibration.Solve(w, h, points.Select(p => new PlanarCorrespondence(p, new PlanarPoint(.2 * p.X + 5, .5 * p.Y - 2))).ToArray());
                DateTimeOffset              now    = DateTimeOffset.UtcNow;
                PlanarCalibrationRepository repo   = new(Path.Combine(root, "PlanarCalibration"));
                return repo.Publish(Guid.NewGuid(), "QA affine", "QA", now, now.AddDays(1), PlanarImagePlane.Raw, "QA optical fixture", model, .001, [new PlanarStandard("INDEPENDENT", new PlanarPoint(5, 5), new PlanarPoint(15, 5), 2, .001)]);
            }
        }

        private static InspectionTool Tool(ToolKind kind, Roi roi, AdvancedMetric metric, double nominal, double minimum, double maximum) => new(Guid.NewGuid(), kind.ToString(), kind, true, roi, 128, 10, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Advanced = new AdvancedLimits(metric, false, nominal, minimum, maximum) };

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException("複合量測流程：" + message);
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
            throw new InvalidDataException("不合法複合量測配方未拒絕。");
        }
    }
}
