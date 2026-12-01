using System.Text;
using System.Xml.Linq;

namespace VisionPro
{
    internal static class AiSpatialEvaluationVerification
    {
        internal static void Run(string parent)
        {
            string root = Path.Combine(parent, "spatial-evaluation-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var    repository     = new AiModelRepository(Path.Combine(root, "models"));
            string detectionModel = Path.Combine(root, "detect.onnx");
            File.WriteAllBytes(detectionModel, AiVerification.DetectionModel());
            var    detector   = repository.Import(Guid.NewGuid(), "Detector", "QA", "Self-authored fixture", detectionModel, new AiModelSettings("pixels", "scores", 6, 4, 1, .1f, 0, AiOutputKind.Probabilities, "A\nB\nAbsent") { TaskKind = AiTaskKind.ObjectDetection });
            string detectRoot = Path.Combine(root, "detection"), images = Path.Combine(detectRoot, "images");
            Directory.CreateDirectory(images);
            Image(Path.Combine(images, "a.pgm"), "P5\n6 4\n255\n", [0, 0, 40, 30, 9, 0, 5, 0, 40, 30, 8, 0, 0, 0, 40, 30, 7, 10, 40, 20, 60, 40, 2, 0]);
            Image(Path.Combine(images, "b.pgm"), "P5\n6 4\n255\n", [0, 0, 40, 30, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
            var    manifest = new XElement("SpatialTruth", new XAttribute("version", 1), new XAttribute("task", "ObjectDetection"), Sample("a.pgm", 6, 4, Box(0, 0, 0, 4, 3), Box(1, 4, 2, 2, 2)), Sample("b.pgm", 6, 4));
            string xml      = Path.Combine(detectRoot, "truth.xml");
            manifest.Save(xml);
            var d = AiSpatialEvaluation.Evaluate(repository, detector, detectRoot, true, .5, .45);
            Require(d.Samples.Length                == 2  && d.Classes[0] is { Truth: 1, Predicted: 2, TruePositive: 1, FalsePositive: 1, FalseNegative: 0 } && d.Classes[1] is { Truth: 1, Predicted: 1, TruePositive: 0, FalsePositive: 1, FalseNegative: 1 }, "Detection operating point counts.");
            Require(d.Classes[0].AveragePrecision50 == .5 && d.Classes[1].AveragePrecision50 == 0                                                            && d.Classes[2].AveragePrecision50 is null && d.Map50 == .25,                                       "AP50 global confidence order/absent class truth.");
            var all = AiSpatialEvaluation.Evaluate(repository, detector, detectRoot, true, 0, .45);
            Require(all.Classes[0].Predicted == 3                                            && all.Map50           == d.Map50,                                                                                                  "AP threshold independence and low confidence FP.");
            Require(d.TruthSha256            == ResultFileCodec.Hash(File.ReadAllBytes(xml)) && d.Samples[0].Sha256 == ResultFileCodec.Hash(File.ReadAllBytes(Path.Combine(images, "a.pgm"))) && d.Describe().Contains("mAP50"), "Evaluation provenance/report.");
            var bad = new XElement(manifest);
            bad.Elements().First().SetAttributeValue("width", 7);
            bad.Save(xml);
            Reject(() => AiSpatialEvaluation.Evaluate(repository, detector, detectRoot, true, .5, .45));
            bad = new XElement(manifest);
            bad.Elements().First().Add(Box(0, 5, 0, 2, 3));
            bad.Save(xml);
            Reject(() => AiSpatialEvaluation.Evaluate(repository, detector, detectRoot, true, .5, .45));
            manifest.Save(xml);
            File.Copy(Path.Combine(images, "a.pgm"), Path.Combine(images, "extra.pgm"));
            Reject(() => AiSpatialEvaluation.Evaluate(repository, detector, detectRoot, true, .5, .45));
            File.Delete(Path.Combine(images, "extra.pgm"));
            File.Copy(Path.Combine(images,   "a.pgm"), Path.Combine(images, "b.pgm"), true);
            Reject(() => AiSpatialEvaluation.Evaluate(repository, detector, detectRoot, true, .5, .45));
            string segmentationModel = Path.Combine(root, "segment.onnx");
            File.WriteAllBytes(segmentationModel, AiVerification.SegmentationModel());
            var    settings    = new AiModelSettings("pixels", "scores", 2, 2, 3, 1f / 255, 0, AiOutputKind.Probabilities, "Red\nGreen\nBlue") { TaskKind = AiTaskKind.SemanticSegmentation };
            var    segmenter   = repository.Import(Guid.NewGuid(), "Segmenter", "QA", "Self-authored fixture", segmentationModel, settings);
            var    logits      = repository.Import(segmenter.Id,   "Segmenter", "QA", "Self-authored fixture", segmentationModel, settings with { OutputKind = AiOutputKind.Logits });
            string segmentRoot = Path.Combine(root,             "segmentation");
            Directory.CreateDirectory(Path.Combine(segmentRoot, "images"));
            Directory.CreateDirectory(Path.Combine(segmentRoot, "masks"));
            Image(Path.Combine(segmentRoot,                     "images", "color.ppm"), "P6\n2 2\n255\n", [255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 0, 0]);
            string mask = Path.Combine(segmentRoot,             "masks",  "color.csv");
            File.WriteAllText(mask, "0,1\n2,1\n");
            new XElement("SpatialTruth", new XAttribute("version", 1), new XAttribute("task", "SemanticSegmentation"), Sample("color.ppm", 2, 2, new XElement("Mask", new XAttribute("file", "color.csv")))).Save(Path.Combine(segmentRoot, "truth.xml"));
            var s = AiSpatialEvaluation.Evaluate(repository, segmenter, segmentRoot, true, .5, null);
            Require(s.PixelAccuracy         == .75                                           && Math.Abs(s.MeanIoU!.Value - 2d / 3) < 1e-12 && s.Classes.Select(c => c.IoU).SequenceEqual(new double?[] { .5, .5, 1 }), "Segmentation exact pixel truth.");
            Require(s.Samples[0].MaskSha256 == ResultFileCodec.Hash(File.ReadAllBytes(mask)) && s.Describe().Contains("mIoU"),                                                                                          "Segmentation report provenance.");
            var unknown = AiSpatialEvaluation.Evaluate(repository, logits, segmentRoot, true, .9, null);
            Require(unknown.PixelAccuracy == 0 && unknown.MeanIoU == 0 && unknown.Samples[0].Unknown == 4 && unknown.Classes.Sum(c => c.FalseNegative) == 4, "Unknown pixels must count as errors.");
            File.WriteAllText(mask, "0,1\n2,1\n0,0\n");
            Reject(() => AiSpatialEvaluation.Evaluate(repository, segmenter, segmentRoot, true, .5, null));
            File.WriteAllText(mask, "0,3\n2,1\n");
            Reject(() => AiSpatialEvaluation.Evaluate(repository, segmenter, segmentRoot, true, .5, null));
            File.WriteAllText(mask, "0,1\n2,1\n");

            try
            {
                _ = AiSpatialEvaluation.Evaluate(repository, segmenter, segmentRoot, false, .5, null);
            }
            catch(InvalidOperationException)
            {
                goto Confirmed;
            }
            throw new Exception("Independent truth confirmation bypassed.");
        Confirmed:
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();

            try
            {
                _ = AiSpatialEvaluation.Evaluate(repository, segmenter, segmentRoot, true, .5, null, cancelled.Token);
            }
            catch(OperationCanceledException)
            {
                return;
            }
            throw new Exception("Evaluation ignored cancellation.");
        }

        private static XElement Sample(string file, int width, int height, params XElement[] labels) => new("Sample", new XAttribute("file", file), new XAttribute("width", width), new XAttribute("height", height), labels);

        private static XElement Box(int cls, int x, int y, int width, int height) => new("Box", new XAttribute("class", cls), new XAttribute("x", x), new XAttribute("y", y), new XAttribute("width", width), new XAttribute("height", height));

        private static void Image(string path, string header, byte[] pixels) => File.WriteAllBytes(path, [.. Encoding.ASCII.GetBytes(header), .. pixels]);

        private static void Require(bool success, string message)
        {
            if(!success)
            {
                throw new Exception(message);
            }
        }

        private static void Reject(Action action)
        {
            try
            {
                action();
            }
            catch(InvalidDataException)
            {
                return;
            }
            throw new Exception("Invalid evaluation dataset accepted.");
        }
    }
}
