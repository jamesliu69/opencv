using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace VisionPro
{
    /// <summary>
    ///     Deterministic pinhole projections and actual raster chessboard detection.
    ///     This is synthetic optical verification, not a traceable physical standard.
    /// </summary>
    internal static class CalibrationVerification
    {
        private const int    Width  = 960, Height = 720, Columns = 9,   Rows = 6;
        private const double Square = 25,  Fx     = 950, Fy      = 920, Cx   = 478, Cy = 358;
        private static readonly (double X, double Y, double Z, double Tx, double Ty, double Tz)[] Poses =
        [
            (.22, -.28, .12, -75, -45, 650),
            (-.34, .19, -.15, 80, -35, 710),
            (.31, .27, .18, 15, 75, 790),
            (-.22, -.34, .22, -95, 75, 670),
            (.10, .39, -.23, 90, 40, 740),
            (-.39, -.13, -.10, 40, -100, 710),
            (.38, -.08, .30, -20, -50, 800),
            (-.16, .30, -.34, -85, 10, 690),
        ];
        private static readonly double[] Distortion = [.075, -.035, .001, -.0015, .005];

        internal static void Run(string root)
        {
            string directory = Path.Combine(root, "calibration-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var exact = Poses.Select(pose => Corners(pose, Distortion)).ToArray();
            var model = NativeCalibration.Solve(exact, Columns, Rows, Width, Height, Square);
            Require(model.Rms                                     < .003 && model.ViewErrors.All(e => e < .003),                                                                                                               "known-model reprojection RMS");
            Require(Math.Abs(model.Matrix[0]     - Fx)            < .5   && Math.Abs(model.Matrix[4]     - Fy)            < .5   && Math.Abs(model.Matrix[2]     - Cx)            < .5 && Math.Abs(model.Matrix[5] - Cy) < .5, "known intrinsic recovery");
            Require(Math.Abs(model.Distortion[0] - Distortion[0]) < .005 && Math.Abs(model.Distortion[2] - Distortion[2]) < .001 && Math.Abs(model.Distortion[3] - Distortion[3]) < .001,                                      "known distortion recovery");
            Reject(() => NativeCalibration.Solve(exact[..4],                               Columns, Rows, Width, Height, Square), "fewer than five views");
            Reject(() => NativeCalibration.Solve(Enumerable.Repeat(exact[0], 5).ToArray(), Columns, Rows, Width, Height, Square), "duplicate corners");
            var degenerate = Enumerable.Range(0, 6).Select(i => Corners((0, 0, i * .03, i * 15, -30, 650 + i * 35), new double[5])).ToArray();
            Reject(() => NativeCalibration.Solve(degenerate, Columns, Rows, Width, Height, Square), "degenerate views");

            // Real encoded PNG input with projected square polygons, not precomputed detections.
            string[] files = Poses.Select((pose, i) =>
                                  {
                                      string path = Path.Combine(directory, $"board-{i:D2}.png");
                                      RenderBoard(path, pose);
                                      return path;
                                  })
                                  .ToArray();
            var fit = NativeCalibration.SolveFiles(files, Columns, Rows, Square);
            Require(fit.Captures.Length == files.Length && fit.Model.Rms < 1.0 && fit.Model.ViewErrors.All(e => e < 1.0), "raster chessboard detection and solve");

            for(int view = 0; view < files.Length; view++)
            {
                var    detected = fit.Captures[view].Corners;
                var    expected = Corners(Poses[view], new double[5]);
                double direct   = Error(detected, expected), reversed = Error(detected, expected.Reverse().ToArray());
                Require(Math.Min(direct, reversed) < 2, "detected corner coordinates match projected board");
            }
            using var original        = NativeInspector.Open(File.ReadAllBytes(files[0]));
            using var drawn           = NativeCalibration.Draw(original, Columns, Rows, fit.Captures[0].Corners);
            using var drawnPreview    = NativeInspector.Preview(drawn);
            using var originalPreview = NativeInspector.Preview(original);
            Require(drawn.Width == Width && drawn.Height == Height && SampleDifference(originalPreview, drawnPreview) > 0, "actual drawn corner overlay");
            Reject(() => NativeCalibration.SolveFiles([files[0], files[0], files[1], files[2], files[3]], Columns, Rows, Square), "duplicate file contents");
            string blank = Path.Combine(directory, "blank.png");

            using(var image = new Bitmap(Width, Height, PixelFormat.Format24bppRgb))
                image.Save(blank, ImageFormat.Png);
            Reject(() => NativeCalibration.SolveFiles([blank, files[0], files[1], files[2], files[3]], Columns, Rows, Square), "missing chessboard");
            string otherSize = Path.Combine(directory, "wrong-size.png");

            using(var image = new Bitmap(100, 100))
                image.Save(otherSize, ImageFormat.Png);
            Reject(() => NativeCalibration.SolveFiles([files[0], otherSize, files[1], files[2], files[3]], Columns, Rows, Square), "different image size");

            using(var sixteen = NativeInspector.FromSamples(new byte[32 * 32 * 2], 32, 32, 64, PixelFormatKind.Mono16))
                Reject(() => NativeCalibration.Detect(sixteen, Columns, Rows), "16-bit calibration input");

            using(var canceled = new CancellationTokenSource())
            {
                canceled.Cancel();

                try
                {
                    _ = NativeCalibration.SolveFiles(files, Columns, Rows, Square, canceled.Token);
                    throw new Exception("Calibration verification failed: cancellation.");
                }
                catch(OperationCanceledException)
                {
                }
            }

            // A known nonzero radial distortion must change a spatial gradient while retaining dimensions.
            byte[] gradient = new byte[Width * Height];

            for(int y = 0; y < Height; y++)
                for(int x = 0; x < Width; x++)
                    gradient[y * Width + x] = (byte)(x / 4);
            using var gradientImage   = NativeInspector.FromSamples(gradient, Width, Height, Width, PixelFormatKind.Mono8);
            var       known           = model with { Matrix = [Fx, 0, Cx, 0, Fy, Cy, 0, 0, 1], Distortion = new double[5] };
            using var identity        = NativeCalibration.Undistort(gradientImage, known);
            using var identityPreview = NativeInspector.Preview(identity);
            Require(identityPreview.GetPixel(100, 100).R == 25 && identityPreview.GetPixel(800, 600).R == 200, "zero-distortion identity");
            using var corrected        = NativeCalibration.Undistort(gradientImage, known with { Distortion = [.2, 0, 0, 0, 0] });
            using var correctedPreview = NativeInspector.Preview(corrected);
            const int px               = 830,            py = 580;
            double    nx               = (px - Cx) / Fx, ny = (py - Cy) / Fy;
            double    radial           = 1 + .2 * (nx * nx + ny * ny);
            double    expectedGray     = (Fx * nx * radial + Cx) / 4;
            Require(corrected.Width == Width && corrected.Height == Height && Math.Abs(correctedPreview.GetPixel(px, py).R - expectedGray) < 2 && Math.Abs(correctedPreview.GetPixel(px, py).R - identityPreview.GetPixel(px, py).R) > 2, "nonzero distortion remap matches known radial model");
            string         store        = Path.Combine(directory, "Calibration");
            var            repository   = new CalibrationRepository(store);
            Guid           id           = Guid.NewGuid();
            DateTimeOffset now          = DateTimeOffset.UtcNow;
            var            v1           = repository.Publish(id, "測試校正 & XML", "test", now, now.AddDays(1), fit.Model, fit.Samples);
            string         version1Path = Path.Combine(store, id.ToString("N"), "00000001.xml");
            byte[]         v1Bytes      = File.ReadAllBytes(version1Path);
            var            v2           = repository.Publish(id, v1.Name, "test", now, now.AddDays(2), fit.Model, fit.Samples);
            Require(v1.Version == 1 && v2.Version == 2 && repository.List().Count == 2 && File.ReadAllBytes(version1Path).SequenceEqual(v1Bytes), "immutable versioned publication");
            var restored = repository.Load(id, 1);
            Require(restored.Model.Matrix.SequenceEqual(fit.Model.Matrix) && restored.Model.Distortion.SequenceEqual(fit.Model.Distortion) && restored.Model.ViewErrors.SequenceEqual(fit.Model.ViewErrors) && restored.Samples.SequenceEqual(fit.Samples), "XML SHA-256 roundtrip");
            using var preview = restored.Undistort(original, now);
            Require(preview.Width == Width && preview.Height == Height, "versioned undistortion");
            Reject(() => restored.RequireApplicable(original, now.AddDays(1)),     "expired calibration");
            Reject(() => restored.RequireApplicable(original, now.AddSeconds(-1)), "not-yet-valid calibration");
            using var small = NativeInspector.FromSamples(new byte[100], 10, 10, 10, PixelFormatKind.Mono8);
            Reject(() => restored.RequireApplicable(small, now), "wrong resolution calibration application");
            var duplicates = fit.Samples.ToArray();
            duplicates[1] = duplicates[1] with { Sha256 = duplicates[0].Sha256 };
            Reject(() => repository.Publish(id, v1.Name, "test", now, now.AddDays(1), fit.Model, duplicates), "duplicate sample manifest");
            File.WriteAllText(version1Path, File.ReadAllText(version1Path).Replace("測試校正", "篡改校正"));
            Reject(() => repository.Load(id, 1), "SHA-256 tamper rejection");
            File.WriteAllBytes(version1Path, v1Bytes);
            Require(repository.Load(id, 1).Model.Rms == fit.Model.Rms, "restored verified original");

            // 正式 Recipe 持有完整校正快照；匯出、匯入與 Runtime 不依賴當前最新校正版。
            var    quality    = new InspectionTool(Guid.NewGuid(), "calibrated quality", ToolKind.ImageQuality, true, new Roi(100, 100, 200, 200), 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Quality = new QualityLimits(8, 0, 255, 0, 0) };
            var    recipe     = new Recipe(Guid.NewGuid(), 1, "calibrated", "", [quality]) { Calibration                                                                                                               = restored };
            string recipeRoot = Path.Combine(directory, "Recipes");
            var    recipes    = new RecipeRepository(recipeRoot);
            var    published  = recipes.Publish(recipe, null);
            var    loaded     = recipes.LoadPublished(recipe.Id, 1);
            Require(loaded.Recipe.Calibration is { } calibration && calibration.Id == id && calibration.Version == 1 && calibration.Model.Matrix.SequenceEqual(restored.Model.Matrix), "Recipe pinned calibration snapshot");
            AdvancedPipelineVerification.ValidateSchema(Path.Combine(recipeRoot, "published", recipe.Id.ToString("N"), "00000001.xml"));
            string exported = Path.Combine(directory,                            "calibrated.vrecipe");
            var    package  = new RecipePackage(recipes, new AiModelRepository(Path.Combine(directory, "AI")));
            package.ExportPublished(recipe.Id, 1, exported, "QA", _ => "Self-authored calibration fixture; commercial use and redistribution permitted.");
            Require(package.ImportDraft(exported, "test", _ => true).Recipe.Calibration?.Version == 1, "portable calibration snapshot");
            var expectedQuality = NativeQualityCodes.Measure(preview, quality.Region);
            var results         = new ResultRepository(Path.Combine(directory, "Results"));
            var runtime         = new Runtime(results);
            InspectionOutput Inspect(PublishedRecipe snapshot, string path, bool persist = true) => runtime.InspectAsync(snapshot, path, "calibration-test", "", TimeSpan.FromSeconds(30), CancellationToken.None, persist: persist).GetAwaiter().GetResult();

            using(var output = Inspect(published, files[0]))
            {
                Require(output.Record.Status == InspectionStatus.OK && Math.Abs(output.Record.Tools[0].Measurements!.Single(x => x.Name == "平均亮度").Value - expectedQuality.Mean) < 1e-9, "runtime must measure corrected pixels");
                Require(results.ReadSource(output.Record.RequestId)!.SequenceEqual(File.ReadAllBytes(files[0])),                                                                         "original encoded image must remain unchanged");
            }

            using(var badSize = Inspect(published, otherSize))
                Require(badSize.Record.Status == InspectionStatus.ERROR && badSize.Record.Tools[0].Status == InspectionStatus.NOT_INSPECTED, "runtime calibration size gate");
            var expired       = restored with { CreatedUtc = now.AddDays(-2), ExpiresUtc = now.AddDays(-1) };
            var expiredRecipe = recipe with { Calibration = expired };
            Reject(() => recipes.Publish(expiredRecipe, null), "expired calibration publication");

            using(var expiredResult = Inspect(RecipeRepository.CreatePreview(expiredRecipe, null), files[0], false))
                Require(expiredResult.Record.Status == InspectionStatus.ERROR, "runtime expired calibration gate");
            loaded.Recipe.Calibration!.Model.Matrix[0] += 1;
            Reject(() => RecipeRepository.VerifySnapshot(loaded, true), "calibration snapshot tamper");
        }

        private static PointF[] Corners((double X, double Y, double Z, double Tx, double Ty, double Tz) pose, double[] distortion)
        {
            var corners = new List<PointF>();

            for(int y = 0; y < Rows; y++)
                for(int x = 0; x < Columns; x++)
                    corners.Add(Project(x, y, pose, distortion));
            return corners.ToArray();
        }

        private static PointF Project(double column, double row, (double X, double Y, double Z, double Tx, double Ty, double Tz) p, double[] d)
        {
            // Rz * Ry * Rx, planar z=0; same five-coefficient pinhole model as projectPoints.
            double x      = (column - (Columns - 1) / 2.0) * Square;
            double y      = (row    - (Rows    - 1) / 2.0) * Square;
            double a      = x, b = y                       * Math.Cos(p.X), c = y * Math.Sin(p.X);
            double u      = a         * Math.Cos(p.Y) + c * Math.Sin(p.Y);
            double v      = b, w = -a * Math.Sin(p.Y) + c * Math.Cos(p.Y);
            double z      = w                         + p.Tz;
            double nx     = (u * Math.Cos(p.Z) - v * Math.Sin(p.Z) + p.Tx)                     / z;
            double ny     = (u * Math.Sin(p.Z)                     + v * Math.Cos(p.Z) + p.Ty) / z;
            double r2     = nx * nx + ny   * ny;
            double radial = 1       + d[0] * r2     + d[1] * r2   * r2 + d[4] * r2        * r2 * r2;
            double dx     = nx             * radial + 2    * d[2] * nx        * ny + d[3] * (r2 + 2 * nx * nx);
            double dy     = ny             * radial + d[2] * (r2                                + 2 * ny * ny) + 2 * d[3] * nx * ny;
            return new PointF((float)(Fx * dx + Cx), (float)(Fy * dy + Cy));
        }

        private static void RenderBoard(string path, (double X, double Y, double Z, double Tx, double Ty, double Tz) pose)
        {
            using var bitmap = new Bitmap(Width, Height, PixelFormat.Format24bppRgb);

            using(var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Gray);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var zero = new double[5];

                PointF[] Quad(int x, int y, int w, int h) =>
                [
                    Project(x, y, pose, zero), Project(x + w, y,     pose, zero),
                    Project(x                            + w, y + h, pose, zero), Project(x, y + h, pose, zero),
                ];

                graphics.FillPolygon(Brushes.White, Quad(-2, -2, Columns + 3, Rows + 3));

                for(int y = -1; y < Rows; y++)
                    for(int x = -1; x < Columns; x++)
                        if(((x + y) & 1) == 0)
                        {
                            graphics.FillPolygon(Brushes.Black, Quad(x, y, 1, 1));
                        }
            }
            bitmap.Save(path, ImageFormat.Png);
        }

        private static double Error(PointF[] first, PointF[] second) => Math.Sqrt(first.Select((p, i) => Math.Pow(p.X - second[i].X, 2) + Math.Pow(p.Y - second[i].Y, 2)).Average());

        private static int SampleDifference(Bitmap first, Bitmap second)
        {
            int difference = 0;

            for(int y = 0; y < first.Height; y += 3)
                for(int x = 0; x < first.Width; x += 3)
                    if(first.GetPixel(x, y) != second.GetPixel(x, y))
                    {
                        difference++;
                    }
            return difference;
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException("Calibration verification failed: " + message);
            }
        }

        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or InvalidDataException or IOException)
            {
                return;
            }
            throw new InvalidDataException("Calibration verification unexpectedly accepted: " + message);
        }
    }
}
