using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace VisionPro
{
    /// <summary>
    ///     Real synthetic standard-board images, independent analytic projection, native detection,
    ///     versioned Recipe/XSD and WinForms runtime smoke. No camera or hardware is used.
    /// </summary>
    internal static class CalibrationBoardsVerification
    {
        private const int    W      = 960, H  = 720;
        private const double Square = 25,  Fx = 950, Fy = 920, Cx = 478, Cy = 358;
        private static readonly (double X, double Y, double Z, double Tx, double Ty, double Tz)[] Poses =
        [
            (.22, -.28, .12, -75, -45, 650), (-.34, .19, -.15, 80, -35, 710),
            (.31, .27, .18, 15, 75, 790), (-.22, -.34, .22, -95, 75, 670),
            (.10, .39, -.23, 90, 40, 740), (-.39, -.13, -.10, 40, -100, 710),
            (.38, -.08, .30, -20, -50, 800), (-.16, .30, -.34, -85, 10, 690),
        ];
        private static readonly double[] Distortion = [.075, -.035, .001, -.0015, .005];
        private static readonly double[] Zero       = new double[5];

        // Canonical OpenCV 5.2 DICT_4X4_50, current (4.6+) 7x6 square layout,
        // sampled from CharucoBoard.generateImage. B = black square; 36 bits = marker
        // including black border. Projecting these cells is independent of the detector.
        private static readonly string[] CharucoTiles =
        [
            "B 111111101001110101111001111011111111 B 111111111111100001101101101011111111 B 111111111001111001111011100101111111 B",
            "111111101101101101110111110011111111 B 111111110101110111101101100011111111 B 111111110001101101100111100101111111 B 111111101101100011111011100011111111",
            "B 111111100111110111100001111011111111 B 111111100001100011100101101011111111 B 111111100111100001110101110011111111 B",
            "111111100001101101101101111101111111 B 111111111101111101101011110001111111 B 111111111111100011101001110001111111 B 111111111011101011111111100001111111",
            "B 111111111011110111101001111101111111 B 111111111011110011111001100011111111 B 111111110111110011110011110101111111 B",
            "111111110011110011111111111111111111 B 111111110011100111110101100011111111 B 111111110001110011101011100001111111 B 111111101111110011101111101001111111",
        ];
        private static readonly Board[] Boards =
        [
            new(CalibrationBoardKind.SymmetricCircles, 7, 6, 0, -1),
            new(CalibrationBoardKind.AsymmetricCircles, 5, 6, 0, -1),
            new(CalibrationBoardKind.Charuco, 6, 5, 17, 0),
        ];

        internal static void Run(string parent)
        {
            string root = Path.Combine(parent, "calibration-boards-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var repo       = new CalibrationRepository(Path.Combine(root, "Calibration"));
            var recipes    = new RecipeRepository(Path.Combine(root,      "Recipes"));
            var runtime    = new Runtime(new ResultRepository(Path.Combine(root, "Results")));
            var uiFixtures = new List<(Board Board, string[] Files)>();

            foreach(var b in Boards)
            {
                string[] files = Poses.Select((p, i) =>
                                      {
                                          string path = Path.Combine(root, $"{b.Kind}-{i}.png");
                                          Render(path, b, p);
                                          return path;
                                      })
                                      .ToArray();
                uiFixtures.Add((b, files));
                var exact = Poses.Select(p => Points(b, p, Distortion)).ToArray();
                var known = NativeCalibration.Solve(exact, b.Columns, b.Rows, W, H, Square, b.Kind, b.Marker, b.Dictionary);
                Truth(known, .5, .003);
                Require(Math.Abs(known.Distortion[0] - .075) < .005 && Math.Abs(known.Distortion[2] - .001) < .001 && Math.Abs(known.Distortion[3] + .0015) < .001, "distortion truth");
                Reject(() => NativeCalibration.Solve(Enumerable.Repeat(exact[0], 5).ToArray(), b.Columns, b.Rows, W, H, Square, b.Kind, b.Marker, b.Dictionary), "duplicate views");
                var fit = NativeCalibration.SolveFiles(files, b.Columns, b.Rows, Square, b.Kind, b.Marker, b.Dictionary);
                Truth(fit.Model, 25, 1);
                Require(fit.Model.BoardKind == b.Kind && fit.Model.MarkerMillimeters == b.Marker && fit.Model.Dictionary == b.Dictionary, "board metadata");

                for(int i = 0; i < files.Length; i++)
                {
                    var    expected = Points(b, Poses[i], Zero);
                    var    detected = fit.Captures[i].Corners;
                    double direct   = Error(detected, expected);
                    double reverse  = Error(detected, expected.Reverse().ToArray());
                    Require((b.Kind == CalibrationBoardKind.Charuco ? direct : Math.Min(direct, reverse)) < 1.5, $"{b.Kind} detected point truth view {i}: {direct:F4}/{reverse:F4}");
                }
                using var source   = NativeInspector.Open(File.ReadAllBytes(files[0]));
                using var drawn    = NativeCalibration.Draw(source, b.Columns, b.Rows, fit.Captures[0].Corners);
                using var original = NativeInspector.Preview(source);
                using var overlay  = NativeInspector.Preview(drawn);
                Require(drawn.Width == W && drawn.Height == H && fit.Captures[0].Corners.Any(p => original.GetPixel((int)p.X, (int)p.Y) != overlay.GetPixel((int)p.X, (int)p.Y)), "actual feature overlay");
                using var blank = NativeInspector.FromSamples(new byte[W * H], W, H, W, PixelFormatKind.Mono8);
                Require(NativeCalibration.Detect(blank, b.Columns, b.Rows, Square, b.Kind, b.Marker, b.Dictionary) is null, "blank board rejected");

                if(b.Kind == CalibrationBoardKind.Charuco)
                {
                    Reject(() => NativeCalibration.Detect(source, b.Columns, b.Rows, Square, b.Kind, Square, b.Dictionary), "invalid marker");
                }
                Reject(() => NativeCalibration.SolveFiles([files[0], files[0], files[1], files[2], files[3]], b.Columns, b.Rows, Square, b.Kind, b.Marker, b.Dictionary), "duplicate file");

                using(var cancellation = new CancellationTokenSource())
                {
                    cancellation.Cancel();

                    try
                    {
                        _ = NativeCalibration.SolveFiles(files, b.Columns, b.Rows, Square, b.Kind, b.Marker, b.Dictionary, cancellation.Token);
                        throw new InvalidDataException("Cancellation ignored.");
                    }
                    catch(OperationCanceledException)
                    {
                    }
                }
                var now     = DateTimeOffset.UtcNow;
                var version = repo.Publish(Guid.NewGuid(), b.Kind.ToString(), "QA", now, now.AddDays(1), fit.Model, fit.Samples);
                var read    = repo.Load(version.Id, version.Version);
                Require(read.Model.BoardKind == b.Kind && read.Model.MarkerMillimeters == b.Marker && read.Model.Dictionary == b.Dictionary && read.Model.Matrix.SequenceEqual(fit.Model.Matrix) && read.Model.Distortion.SequenceEqual(fit.Model.Distortion) && read.Samples.SequenceEqual(fit.Samples), "published calibration board roundtrip");
                using var corrected = read.Undistort(source, now);
                var       tool      = new InspectionTool(Guid.NewGuid(), "calibrated quality", ToolKind.ImageQuality, true, new Roi(100, 100, 200, 200), 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Quality = new QualityLimits(8, 0, 255, 0, 0) };
                var       recipe    = new Recipe(Guid.NewGuid(), 1, b.Kind.ToString(), "", [tool]) { Calibration                                                                                                             = read };
                var       published = recipes.Publish(recipe, null);
                var       snapshot  = recipes.LoadPublished(recipe.Id, published.Recipe.Version);
                Require(snapshot.Recipe.Calibration?.Model.BoardKind == b.Kind && snapshot.Recipe.Calibration.Model.Dictionary == b.Dictionary && snapshot.Recipe.Calibration.Model.MarkerMillimeters == b.Marker, "Recipe board snapshot");
                AdvancedPipelineVerification.ValidateSchema(Path.Combine(root, "Recipes", "published", recipe.Id.ToString("N"), $"{published.Recipe.Version:D8}.xml"));
                RecipeRepository.VerifySnapshot(snapshot, true);

                using(var output = runtime.InspectAsync(snapshot, files[0], "BOARD", "QA", TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult())
                    Require(output.Record.Status == InspectionStatus.OK && Math.Abs(output.Record.Tools[0].Measurements!.Single(m => m.Name == "平均亮度").Value - NativeQualityCodes.Measure(corrected, tool.Region).Mean) < 1e-9, "Runtime uses calibrated pixels");
                var tampered = CalibrationRepository.Payload(read);
                tampered.Element("Board")!.Element("Dictionary")!.Value = "999";
                Reject(() => CalibrationRepository.Validate(CalibrationRepository.Parse(tampered)), "invalid dictionary in snapshot");
                Console.WriteLine($"{b.Kind}: exact RMS {known.Rms:F6}, raster RMS {fit.Model.Rms:F6}, fx {fit.Model.Matrix[0]:F3}, fy {fit.Model.Matrix[4]:F3}");
            }
            VerifyUi(root, uiFixtures);
        }

        private static PointF[] Points(Board b, (double X, double Y, double Z, double Tx, double Ty, double Tz) p, double[] d)
        {
            var result = new List<PointF>();

            for(int y = 0; y < b.Rows; y++)
                for(int x = 0; x < b.Columns; x++)
                    result.Add(Project(b.Kind == CalibrationBoardKind.AsymmetricCircles ? 2 * x + y % 2 : x + (b.Kind == CalibrationBoardKind.Charuco ? 1 : 0), y + (b.Kind == CalibrationBoardKind.Charuco ? 1 : 0), p, d));
            return result.ToArray();
        }

        private static PointF Project(double column, double row, (double X, double Y, double Z, double Tx, double Ty, double Tz) p, double[] d)
        {
            double x  = column * Square,                       y = row * Square;
            double a  = x,                                     b = y   * Math.Cos(p.X), c = y * Math.Sin(p.X);
            double u  = a * Math.Cos(p.Y) + c * Math.Sin(p.Y), v = b,                   w = -a * Math.Sin(p.Y) + c * Math.Cos(p.Y);
            double z  = w                 + p.Tz;
            double nx = (u * Math.Cos(p.Z) - v * Math.Sin(p.Z) + p.Tx)                     / z;
            double ny = (u * Math.Sin(p.Z)                     + v * Math.Cos(p.Z) + p.Ty) / z;
            double r2 = nx * nx + ny * ny, radial = 1 + d[0] * r2 + d[1] * r2 * r2 + d[4] * r2 * r2 * r2;
            return new PointF((float)(Fx * (nx * radial + 2 * d[2] * nx * ny + d[3] * (r2 + 2 * nx * nx)) + Cx), (float)(Fy * (ny * radial + d[2] * (r2 + 2 * ny * ny) + 2 * d[3] * nx * ny) + Cy));
        }

        private static void Render(string path, Board b, (double X, double Y, double Z, double Tx, double Ty, double Tz) p)
        {
            using Bitmap bitmap = new(W, H, PixelFormat.Format24bppRgb);

            using(Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.White);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                void Rect(double x, double y, double w, double h) => graphics.FillPolygon(Brushes.Black, Project(x, y, p, Zero), Project(x + w, y, p, Zero), Project(x + w, y + h, p, Zero), Project(x, y + h, p, Zero));

                if(b.Kind == CalibrationBoardKind.Charuco)
                {
                    for(int y = 0; y < 6; y++)
                    {
                        string[] tiles = CharucoTiles[y].Split(' ');

                        for(int x = 0; x < 7; x++)
                        {
                            string tile = tiles[x];

                            if(tile == "B")
                            {
                                Rect(x, y, 1, 1);
                                continue;
                            }
                            const double side = .68 / 6, margin = .16;

                            for(int v = 0; v < 6; v++)
                            {
                                for(int u = 0; u < 6; u++)
                                {
                                    if(tile[v * 6 + u] == '1')
                                    {
                                        Rect(x + margin + u * side, y + margin + v * side, side, side);
                                    }
                                }
                            }
                        }
                    }
                }
                else
                {
                    for(int y = 0; y < b.Rows; y++)
                    {
                        for(int x = 0; x < b.Columns; x++)
                        {
                            double   cx   = b.Kind == CalibrationBoardKind.AsymmetricCircles ? 2 * x + y % 2 : x;
                            PointF[] ring = Enumerable.Range(0, 64).Select(i => Project(cx + .18 * Math.Cos(i * Math.Tau / 64), y + .18 * Math.Sin(i * Math.Tau / 64), p, Zero)).ToArray();
                            graphics.FillPolygon(Brushes.Black, ring);
                        }
                    }
                }
            }
            bitmap.Save(path, ImageFormat.Png);
        }

        private static void VerifyUi(string root, IReadOnlyList<(Board Board, string[] Files)> fixtures)
        {
            Exception? failure = null;

            Thread thread = new(() =>
            {
                try
                {
                    using CalibrationDialog dialog = new(Path.Combine(root, "ui"), "QA", () => true, true);
                    _ = dialog.Handle;
                    dialog.CreateControl();
                    dialog.PerformLayout();
                    Control C(string name) => dialog.Controls.Find(name, true).Single();
                    ComboBox      kind       = (ComboBox)C("_boardKind");
                    NumericUpDown marker     = (NumericUpDown)C("_marker");
                    ComboBox      dictionary = (ComboBox)C("_dictionary");
                    DataGridView  files      = (DataGridView)C("_files");
                    Require(kind.Items.Count == 4 && dictionary.Items.Count == 16 && !marker.Enabled && !dictionary.Enabled, "board selector initialization");

                    void Invoke(string name)
                    {
                        MethodInfo method = typeof(CalibrationDialog).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
                        Task       task   = (Task)method.Invoke(dialog, null)!;
                        Stopwatch  timer  = Stopwatch.StartNew();

                        while(!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(15))
                        {
                            Application.DoEvents();
                            Thread.Sleep(5);
                        }
                        Require(task.IsCompleted, "UI operation timeout");
                        task.GetAwaiter().GetResult();
                    }

                    foreach((Board Board, string[] Files) fixture in fixtures)
                    {
                        Board board = fixture.Board;
                        kind.SelectedIndex = (int)board.Kind;
                        Require(marker.Enabled == (board.Kind == CalibrationBoardKind.Charuco) && dictionary.Enabled == marker.Enabled, "ChArUco control enablement");
                        ((NumericUpDown)C("_columns")).Value = board.Columns;
                        ((NumericUpDown)C("_rows")).Value    = board.Rows;
                        ((NumericUpDown)C("_square")).Value  = (decimal)Square;

                        if(marker.Enabled)
                        {
                            marker.Value             = (decimal)board.Marker;
                            dictionary.SelectedIndex = board.Dictionary;
                        }
                        typeof(CalibrationDialog).GetField("_paths", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(dialog, fixture.Files);
                        Invoke("SolveAsync");
                        Require(C("_publish").Enabled && files.Rows.Count == fixture.Files.Length && C("_modelInfo").Text.Contains(board.Kind.ToString(), StringComparison.Ordinal), "UI solve or board description: " + C("_status").Text);
                        files.CurrentCell = files.Rows[0].Cells[0];
                        Invoke("PreviewCornersAsync");
                        Require(C("_status").Text.Contains("已顯示", StringComparison.Ordinal), "UI preview");
                        ((TextBox)C("_name")).Text = board.Kind.ToString();
                        Invoke("PublishAsync");
                        Require(C("_status").Text.Contains("已發布", StringComparison.Ordinal), "UI publish: " + C("_status").Text);
                        using Bitmap drawn = new(dialog.Width, dialog.Height);
                        dialog.DrawToBitmap(drawn, dialog.ClientRectangle);
                        ((NumericUpDown)C("_square")).Value++;
                        Require(!C("_publish").Enabled && C("_modelInfo").Text.Length == 0, "UI change invalidates fit");
                    }
                    Require(new CalibrationRepository(Path.Combine(root, "ui", "Calibration")).List().Count == 3, "UI published all boards");
                }
                catch(Exception ex)
                {
                    failure = ex;
                }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Require(thread.Join(TimeSpan.FromSeconds(60)), "UI STA timeout");

            if(failure is not null)
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }

        private static void Truth(CalibrationModel m, double tolerance, double rms)
        {
            Require(m.Rms < rms && m.ViewErrors.All(e => e < rms * 2) && Math.Abs(m.Matrix[0] - Fx) < tolerance && Math.Abs(m.Matrix[4] - Fy) < tolerance && Math.Abs(m.Matrix[2] - Cx) < tolerance && Math.Abs(m.Matrix[5] - Cy) < tolerance, $"intrinsics: {m.BoardKind} RMS {m.Rms}, matrix {string.Join(",", m.Matrix)}");
        }

        private static double Error(PointF[] a, PointF[] b) => Math.Sqrt(a.Select((p, i) => Math.Pow(p.X - b[i].X, 2) + Math.Pow(p.Y - b[i].Y, 2)).Average());

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException("Calibration boards: " + message);
            }
        }

        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or InvalidOperationException or IOException)
            {
                return;
            }
            throw new InvalidDataException("Calibration boards unexpectedly accepted: " + message);
        }

        private sealed record Board(CalibrationBoardKind Kind, int Columns, int Rows, double Marker, int Dictionary);
    }
}
