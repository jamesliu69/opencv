using System.Reflection;
using System.Text;
using System.Xml.Linq;

namespace VisionPro
{
    internal static class AiSpatialAnnotationVerification
    {
        internal static void Run(string parent)
        {
            string root = Path.Combine(parent, "annotation-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var    repository   = new AiModelRepository(Path.Combine(root, "models"));
            string detectorFile = Path.Combine(root, "detector.onnx");
            File.WriteAllBytes(detectorFile, AiVerification.DetectionModel());
            var    detector  = repository.Import(Guid.NewGuid(), "Detector", "QA", "Self-authored fixture", detectorFile, new AiModelSettings("pixels", "scores", 6, 4, 1, .1f, 0, AiOutputKind.Probabilities, "A\nB\nAbsent") { TaskKind = AiTaskKind.ObjectDetection });
            string detection = Path.Combine(root, "detect");
            string images    = Directory.CreateDirectory(Path.Combine(detection, "images")).FullName;
            string a         = Path.Combine(images, "a.pgm"), b = Path.Combine(images, "b.pgm");
            Image(a, "P5\n6 4\n255\n", [0, 0, 40, 30, 9, 0, 5, 0, 40, 30, 8, 0, 0, 0, 40, 30, 7, 10, 40, 20, 60, 40, 2, 0]);
            Image(b, "P5\n6 4\n255\n", [0, 0, 40, 30, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
            var session = new AiSpatialAnnotation(detection, detector.Settings);
            var first   = ReadImage(session, "a.pgm");
            var second  = ReadImage(session, "b.pgm");
            Require(first.Width == 6 && first.Height == 4, "Decoded original dimensions.");
            Reject<InvalidDataException>(() => session.Confirm(first, [],                                                                                     false));
            Reject<InvalidDataException>(() => session.Confirm(first, [new AnnotationBox(0, new Roi(5, 0, 2, 2))],                                            false));
            Reject<InvalidDataException>(() => session.Confirm(first, [new AnnotationBox(3, new Roi(0, 0, 1, 1))],                                            false));
            Reject<InvalidDataException>(() => session.Confirm(first, [new AnnotationBox(0, new Roi(0, 0, 1, 1)), new AnnotationBox(0, new Roi(0, 0, 1, 1))], false));
            session.Confirm(first, [new AnnotationBox(0, new Roi(0, 0, 4, 3)), new AnnotationBox(1, new Roi(4, 2, 2, 2))], false);
            string truth = Path.Combine(detection, "truth.xml");
            Reject<InvalidDataException>(() => session.Save(() => true));
            session.Confirm(second, [], true);
            session.Unconfirm("a.pgm");
            Reject<InvalidDataException>(() => session.Save(() => true));
            session.Confirm(first, [new AnnotationBox(0, new Roi(0, 0, 4, 3)), new AnnotationBox(1, new Roi(4, 2, 2, 2))], false);
            byte[] original = File.ReadAllBytes(a);
            byte[] changed  = original.ToArray();
            changed[^1] ^= 1;
            File.WriteAllBytes(a, changed);
            Reject<InvalidDataException>(() => session.Save(() => true));
            File.WriteAllBytes(a, original);
            Reject<UnauthorizedAccessException>(() => session.Save(() => false));
            int gates = 0;
            Reject<UnauthorizedAccessException>(() => session.Save(() => ++gates == 1));

            using(CancellationTokenSource cancel = new())
            {
                cancel.Cancel();
                Reject<OperationCanceledException>(() => session.Save(() => true, cancel.Token));
            }
            Require(!File.Exists(truth) && !Directory.EnumerateFiles(detection, "*.pending").Any(), "Failed saves publish nothing.");
            File.WriteAllText(truth, "existing truth");
            Reject<IOException>(() => session.Save(() => true));
            Reject<IOException>(() => _ = new AiSpatialAnnotation(detection, detector.Settings));
            Require(File.ReadAllText(truth) == "existing truth", "Existing truth remains intact.");
            File.Delete(truth); // Synthetic fixture only.
            session.Save(() => true);
            byte[]   published = File.ReadAllBytes(truth);
            XElement xml       = XElement.Load(truth);
            Require(xml.Name == "SpatialTruth" && xml.Elements().Count() == 2 && xml.Elements().Last().IsEmpty && xml.Elements().First().Elements("Box").Count() == 2, "Real evaluator manifest and explicit negative sample.");
            SpatialEvaluationReport report = AiSpatialEvaluation.Evaluate(repository, detector, detection, true, .5, .45);
            Require(report.Samples.Length == 2 && report.Classes[0].Truth == 1 && report.Classes[1].Truth == 1, "Actual detector evaluator consumes authored truth.");
            Reject<IOException>(() => session.Save(() => true));
            Require(File.ReadAllBytes(truth).SequenceEqual(published) && File.ReadAllBytes(a).SequenceEqual(original), "No truth overwrite or original mutation.");
            string segmenterFile = Path.Combine(root, "segmenter.onnx");
            File.WriteAllBytes(segmenterFile, AiVerification.SegmentationModel());
            AiModelVersion segmenter     = repository.Import(Guid.NewGuid(), "Segmenter", "QA", "Self-authored fixture", segmenterFile, new AiModelSettings("pixels", "scores", 2, 2, 3, 1f / 255, 0, AiOutputKind.Probabilities, "Red\nGreen\nBlue") { TaskKind = AiTaskKind.SemanticSegmentation });
            AiModelShape   shape         = AiClassifier.InspectModel(repository.ReadVerifiedModel(segmenter));
            string         segmentation  = Path.Combine(root, "segment");
            string         segmentImages = Directory.CreateDirectory(Path.Combine(segmentation, "images")).FullName;
            string         masks         = Directory.CreateDirectory(Path.Combine(segmentation, "masks")).FullName;
            Image(Path.Combine(segmentImages, "color.ppm"), "P6\n2 2\n255\n", [255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 0, 0]);
            string mask = Path.Combine(masks, "color.csv");
            File.WriteAllText(mask, "0,3\n2,1\n");
            AiSpatialAnnotation segmentSession = new(segmentation, segmenter.Settings, shape.OutputWidth, shape.OutputHeight);
            Reject<InvalidDataException>(() => segmentSession.OpenMask("color.csv"));
            File.WriteAllText(mask, "0,1\n2,1\n0,0\n");
            Reject<InvalidDataException>(() => segmentSession.OpenMask("color.csv"));
            File.WriteAllText(mask, "0,1\n2,1\n");
            AnnotationImage segmentImage   = ReadImage(segmentSession, "color.ppm");
            AnnotationMask  annotationMask = segmentSession.OpenMask("color.csv");
            Require(annotationMask.Classes.SequenceEqual(new[] { 0, 1, 2, 1 }), "CSV imports exact integer grid.");
            Reject<InvalidDataException>(() => segmentSession.Confirm(segmentImage, [], false));
            segmentSession.Confirm(segmentImage, [], false, annotationMask);
            File.WriteAllText(mask, "0,1\n2,0\n");
            Reject<InvalidDataException>(() => segmentSession.Save(() => true));
            File.WriteAllText(mask, "0,1\n2,1\n");
            segmentSession.Save(() => true);
            SpatialEvaluationReport segmented = AiSpatialEvaluation.Evaluate(repository, segmenter, segmentation, true, .5, null);
            Require(segmented.PixelAccuracy == .75 && File.ReadAllText(mask) == "0,1\n2,1\n", "Actual segmentation evaluator consumes imported CSV unchanged.");
        }

        internal static void VerifyUi(string parent)
        {
            AiModelSettings                 settings = new("pixels", "scores", 6, 4, 1, .1f, 0, AiOutputKind.Probabilities, "A\nB") { TaskKind = AiTaskKind.ObjectDetection };
            AiModelVersion                  model    = new(Guid.NewGuid(), 1, "UI fixture", "QA", DateTimeOffset.UtcNow, "Self-authored fixture", "", "", settings);
            using AiSpatialAnnotationDialog form     = new(new AiModelRepository(parent), model, () => true);
            Require(form.Text == "AI 人工真值標註" && form.Controls.Count == 1, "Fixed Designer and resource loaded.");
            using AiAnnotationCanvas canvas = new() { Size = new Size(200, 100), DrawingEnabled = true };
            canvas.SetImage(new Bitmap(100, 100));
            canvas.CreateControl();
            Roi? actual = null;
            canvas.BoxDrawn += box => actual = box;
            Mouse(canvas, "OnMouseDown", 60,  10);
            Mouse(canvas, "OnMouseMove", 140, 90);
            Mouse(canvas, "OnMouseUp",   140, 90);
            Require(actual == new Roi(10, 10, 80, 80), "Letterbox drag maps to original pixel edges.");
            canvas.SetBoxes([new AnnotationBox(1, actual!)], 0);
            canvas.SetMask(new AnnotationMask("test.csv", "", 0, [0, 1, 1, 0]), 2, 2);
            using Bitmap screenshot = new(200, 100);
            canvas.DrawToBitmap(screenshot, new Rectangle(0, 0, 200, 100));
        }

        private static void Mouse(AiAnnotationCanvas canvas, string method, int x, int y) => typeof(AiAnnotationCanvas).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, x, y, 0)]);

        private static AnnotationImage ReadImage(AiSpatialAnnotation session, string file)
        {
            (AnnotationImage info, Bitmap preview) = session.OpenImage(file);
            preview.Dispose();
            return info;
        }

        private static void Image(string path, string header, byte[] pixels) => File.WriteAllBytes(path, [.. Encoding.ASCII.GetBytes(header), .. pixels]);

        private static void Require(bool success, string message)
        {
            if(!success)
            {
                throw new Exception(message);
            }
        }

        private static void Reject<T>(Action action) where T : Exception
        {
            try
            {
                action();
            }
            catch(T)
            {
                return;
            }
            throw new Exception("Expected rejection: " + typeof(T).Name);
        }
    }
}
