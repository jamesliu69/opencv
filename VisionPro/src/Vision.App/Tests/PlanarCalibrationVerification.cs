using System.Globalization;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>離線平面校正真值、獨立標準件、版本、範圍與失敗門檻。</summary>
    internal static class PlanarCalibrationVerification
    {
        internal static void Run(string root)
        {
            static PlanarPoint Truth(PlanarPoint p)
            {
                double d = 1 + .001 * p.X + .0005 * p.Y;
                return new PlanarPoint((2 + .12 * p.X + .03 * p.Y) / d, (-3 - .02 * p.X + .2 * p.Y) / d);
            }

            PlanarPoint[] pixels = [new(10, 10), new(100, 10), new(100, 80), new(10, 80), new(40, 30), new(70, 60)];
            var           pairs  = pixels.Select(p => new PlanarCorrespondence(p, Truth(p))).ToArray();
            var           model  = NativePlanarCalibration.Solve(120, 100, pairs);
            Near(model.RmsMm,          0);
            Near(model.MaximumErrorMm, 0);
            var independent = new PlanarPoint(57.234, 36.789);
            var measured    = model.Map(independent);
            var known       = Truth(independent);
            Near(measured.X, known.X);
            Near(measured.Y, known.Y);
            Check(model.Contains(new PlanarPoint(10,           10)) && !model.Contains(new PlanarPoint(5, 20)), "校正凸包語意錯誤。");
            Reject(() => model.Map(new PlanarPoint(5,          20)), "允許外插");
            Reject(() => model.Map(new PlanarPoint(double.NaN, 20)), "接受非有限座標");
            PlanarPoint start    = new(20, 20);
            PlanarPoint end      = new(80, 65);
            PlanarPoint a        = Truth(start);
            PlanarPoint b        = Truth(end);
            double      distance = double.Hypot(a.X - b.X, a.Y - b.Y);
            Near(model.Distance(start, end), distance);
            PlanarStandard standard = new("S-Independent-001", start, end, distance, .001);
            Check(model.Verify(standard).Passed,                                  "獨立標準件應通過。");
            Check(!model.Verify(standard with { KnownMm = distance + 1 }).Passed, "錯誤標準件應失敗。");
            Reject(() => model.Verify(standard with { StartPixel = pixels[0] }), "重用擬合點");
            Reject(() => model.Verify(standard with { ToleranceMm = 0 }),        "接受零允收差");

            // 非等比例仿射映射：10px x 20px 矩形映射成 2mm x 10mm。
            PlanarModel   affine    = NativePlanarCalibration.Solve(120, 100, pixels.Select(p => new PlanarCorrespondence(p, new PlanarPoint(.2 * p.X + 5, .5 * p.Y - 2))).ToArray());
            PlanarPoint[] rectangle = [new(20, 20), new(30, 20), new(30, 40), new(20, 40)];
            Near(affine.Area(rectangle),                      20);
            Near(affine.Area(rectangle.Reverse().ToArray()),  20);
            Near(affine.Distance(rectangle[0], rectangle[1]), 2);
            Near(affine.Distance(rectangle[0], rectangle[3]), 10);
            Reject(() => affine.Area([rectangle[0], rectangle[2], rectangle[1], rectangle[3]]), "接受自交多邊形");
            Reject(() => affine.Area([rectangle[0], rectangle[0], rectangle[2]]),               "接受重複頂點");
            Reject(() => affine.Area([new PlanarPoint(5, 20), rectangle[1], rectangle[2]]),     "接受外插面積");
            PlanarPoint[] collinear = new[] { new PlanarPoint(10, 10), new PlanarPoint(20, 20), new PlanarPoint(30, 30), new PlanarPoint(40, 40) };
            Reject(() => NativePlanarCalibration.Solve(120, 100, collinear.Select(p => new PlanarCorrespondence(p, Truth(p))).ToArray()), "接受共線點");
            Reject(() => NativePlanarCalibration.Solve(120, 100, [pairs[0], pairs[1], pairs[2], pairs[2]]),                               "接受重複對應點");
            PlanarCorrespondence[] perturbed = (PlanarCorrespondence[])pairs.Clone();
            perturbed[^1] = perturbed[^1] with { World = new PlanarPoint(perturbed[^1].World.X + .1, perturbed[^1].World.Y) };
            PlanarModel noisy = NativePlanarCalibration.Solve(120, 100, perturbed);
            Check(noisy.RmsMm > .0001 && noisy.MaximumErrorMm >= noisy.RmsMm, "未報告有雜訊的擬合殘差。");
            string                      path          = Path.Combine(root, "planar-calibration-" + Guid.NewGuid().ToString("N"));
            PlanarCalibrationRepository repository    = new(path);
            Guid                        id            = Guid.NewGuid();
            DateTimeOffset              now           = DateTimeOffset.UtcNow;
            const string                planeIdentity = "fixture-camera-v1";
            PlanarCalibrationVersion    first         = repository.Publish(id, "平面 A", "QA", now, now.AddDays(1), PlanarImagePlane.Raw, planeIdentity, model, .001, [standard]);
            PlanarCalibrationVersion    second        = repository.Publish(id, "平面 B", "QA", now, now.AddDays(2), PlanarImagePlane.Raw, planeIdentity, model, .001, [standard]);
            Check(first.Version == 1 && second.Version == 2 && first.Sha256 != second.Sha256 && repository.List().Count == 2, "平面校正版本或 SHA-256 不符。");
            PlanarCalibrationVersion loaded = repository.Load(id, 1);
            Check(loaded.Name == "平面 A" && loaded.Sha256 == first.Sha256, "校正版本被覆寫或往返錯誤。");
            Near(loaded.Distance(start, end), distance);
            XElement payload = PlanarCalibrationRepository.Payload(loaded);
            Check(PlanarCalibrationRepository.Parse(payload).Sha256 == loaded.Sha256, "嵌入式校正 snapshot 不一致。");
            double[] exposed = loaded.Model.Matrix;
            exposed[0] = 0;
            Near(loaded.Distance(start, end), distance);
            PlanarCorrespondence[] exposedPoints = loaded.Model.Points;
            exposedPoints[0] = default(PlanarCorrespondence);
            Near(loaded.Distance(start, end), distance);
            using VisionImage image     = NativeInspector.FromSamples(new byte[120 * 100], 120, 100, 120, PixelFormatKind.Mono8);
            using VisionImage wrongSize = NativeInspector.FromSamples(new byte[119 * 100], 119, 100, 119, PixelFormatKind.Mono8);
            loaded.RequireApplicable(image, now, PlanarImagePlane.Raw, planeIdentity);
            Reject(() => loaded.RequireApplicable(wrongSize, now,            PlanarImagePlane.Raw,         planeIdentity),                                                                  "接受錯誤尺寸");
            Reject(() => loaded.RequireApplicable(image,     now,            PlanarImagePlane.Undistorted, planeIdentity),                                                                  "接受錯誤影像平面");
            Reject(() => loaded.RequireApplicable(image,     now,            PlanarImagePlane.Raw,         "different"),                                                                    "接受錯誤光學配置");
            Reject(() => loaded.RequireApplicable(image,     now.AddDays(1), PlanarImagePlane.Raw,         planeIdentity),                                                                  "接受過期版本");
            Reject(() => repository.Publish(id, "平面 C", "QA", now, now.AddDays(1), PlanarImagePlane.Raw,         planeIdentity, model, .001,   [standard with { KnownMm = distance + 1 }]), "發布失敗標準件");
            Reject(() => repository.Publish(id, "平面 C", "QA", now, now.AddDays(1), PlanarImagePlane.Raw,         planeIdentity, noisy, .00001, [standard]),                                 "發布超限 RMS");
            Reject(() => repository.Publish(id, "平面 C", "QA", now, now.AddDays(1), PlanarImagePlane.Raw,         planeIdentity, model, .001,   []),                                         "發布沒有獨立標準件的校正");
            Reject(() => repository.Publish(id, "平面 C", "QA", now, now.AddDays(1), PlanarImagePlane.Undistorted, planeIdentity, model, .001,   [standard]),                                 "去畸變校正未綁定內參 SHA-256");
            Check(repository.List().Count == 2, "失敗校正不應建立新版本。");
            string                   intrinsicHash = new('A', 64);
            PlanarCalibrationVersion undistorted   = repository.Publish(Guid.NewGuid(), "去畸變平面", "QA", now, now.AddDays(1), PlanarImagePlane.Undistorted, intrinsicHash, model, .001, [standard]);
            undistorted.RequireApplicable(image, now, PlanarImagePlane.Undistorted, intrinsicHash);
            Reject(() => undistorted.RequireApplicable(image, now, PlanarImagePlane.Undistorted, new string('B', 64)), "接受不同內參版本");

            // SHA 篡改及以重算 SHA 方式竄改量測結果，都必須被拒絕。
            string   file     = Path.Combine(path, id.ToString("N"), "00000001.xml");
            string   original = File.ReadAllText(file);
            XElement document = XElement.Parse(original);
            document.Element("Payload")!.Element("Name")!.Value = "changed";
            File.WriteAllText(file, document.ToString(SaveOptions.DisableFormatting));
            Reject(() => repository.Load(id, 1), "接受 SHA 篡改");
            document = XElement.Parse(original);
            XElement data = document.Element("Payload")!;
            data.Element("Standards")!.Element("Standard")!.Element("MeasuredMm")!.Value = "999";
            document.SetAttributeValue("sha256", PlanarCalibrationRepository.Hash(data));
            File.WriteAllText(file, document.ToString(SaveOptions.DisableFormatting));
            Reject(() => repository.Load(id, 1), "接受標準件量測篡改及重算 SHA");
            File.WriteAllText(file, original);
            Check(repository.Load(id, 1).Sha256 == first.Sha256, "恢復原檔後往返失敗。");
        }

        private static void Near(double actual, double expected, double tolerance = 1e-7) => Check(double.IsFinite(actual) && Math.Abs(actual - expected) <= tolerance, $"平面量測真值 {expected.ToString("R", CultureInfo.InvariantCulture)}，實際 {actual.ToString("R", CultureInfo.InvariantCulture)}。");

        private static void Check(bool result, string message)
        {
            if(!result)
            {
                throw new InvalidDataException(message);
            }
        }

        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(InvalidDataException)
            {
                return;
            }
            catch(ArgumentException)
            {
                return;
            }
            catch(InvalidOperationException)
            {
                return;
            }
            throw new InvalidDataException("未拒絕：" + message);
        }
    }
}
