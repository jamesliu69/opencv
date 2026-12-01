using System.Reflection;
using System.Text;

namespace VisionPro
{
    internal static class ImageCanvasVerification
    {
        internal static void Run()
        {
            Require(NativeInspector.AbiVersion == 2, "Unexpected native ABI.");
            byte[]    samples = [0x34, 0x12, 0xFF, 0xFF, 0xCC, 0x01, 0x00, 0x80, 0x00, 0xEE];
            using var mono    = NativeInspector.FromSamples(samples, 2, 2, 5, PixelFormatKind.Mono16);
            Require(NativePixelAccess.Read(mono, 0, 0).MonoDn == 0x1234 && NativePixelAccess.Read(mono, 1, 0).MonoDn == 65535 && NativePixelAccess.Read(mono, 0, 1).MonoDn == 1 && NativePixelAccess.Read(mono, 1, 1).MonoDn == 128, "Mono16 raw DN / padded odd stride.");
            using var rgb   = NativeInspector.FromSamples([10, 20, 30, 200, 100, 50, 99], 2, 1, 7, PixelFormatKind.Rgb24);
            var       color = NativePixelAccess.Read(rgb, 1, 0);
            Require(color is { BitDepth: 8, Channels: 3, Red: 200, Green: 100, Blue: 50 } && Math.Abs(color.BrightnessDn - 124.2) < 1e-8, "RGB channel order or luma.");
            using var mono8 = NativeInspector.FromSamples([17, 238], 2, 1, 2, PixelFormatKind.Mono8);
            Require(NativePixelAccess.Read(mono8, 1, 0).MonoDn == 238, "Mono8 DN.");

            // Real encoded 16-bit RGB image. PPM samples are big endian; OpenCV decodes to BGR.
            byte[] encoded =
            [
                .. Encoding.ASCII.GetBytes("P6\n2 1\n65535\n"), 0x12, 0x34, 0xAB, 0xCD, 0xFE, 0xDC,
                0, 1, 0, 2, 0, 3,
            ];
            using var rgb16     = NativeInspector.Open(encoded);
            var       highColor = NativePixelAccess.Read(rgb16, 0, 0);
            Require(highColor is { BitDepth: 16, Channels: 3, Red: 0x1234, Green: 0xABCD, Blue: 0xFEDC }, "Encoded RGB16 DN.");
            Reject(() => NativePixelAccess.Read(mono, -1, 0), "Negative coordinate.");
            Reject(() => NativePixelAccess.Read(mono, 2,  0), "Right edge.");
            var       owner    = NativeInspector.FromSamples([123], 1, 1, 1, PixelFormatKind.Mono8);
            using var retained = NativePixelAccess.Retain(owner);
            owner.Dispose();
            Require(NativePixelAccess.Read(retained, 0, 0).MonoDn == 123, "Retained lifetime.");
            Console.WriteLine("PASS native pixel access: Mono8/16, RGB8/16, stride, bounds and independent lifetime.");
        }

        internal static void VerifyUi()
        {
            using var canvas = new ImageCanvas { Size = new Size(320, 240) };
            canvas.CreateControl();

            using(var original = NativeInspector.FromSamples([0x34, 0x12, 0xFF, 0xFF, 0, 0, 0, 0x80], 2, 2, 4, PixelFormatKind.Mono16))
                using(var overlay = new Bitmap(2, 2))
                {
                    using(var graphics = Graphics.FromImage(overlay))
                        graphics.Clear(Color.Red);
                    canvas.SetNativeImage(original, overlay);
                }

            // Fit: 120 px per pixel, horizontally letterboxed by 40 px.
            Require(canvas.TryImageToClient(new PointF(0, 0), out var center) && center       == new PointF(100, 60),                            "Fit center.");
            Require(canvas.TryProbe(center, out var probe)                    && probe!.Pixel == Point.Empty && probe.Sample?.MonoDn == 0x1234,  "Overlay replaced raw sample or retained reference disposed.");
            Require(!canvas.TryProbe(new PointF(39, 60), out var _)           && !canvas.TryProbe(new PointF(280, 60), out var _),               "Letterbox or outer edge incorrectly accepted.");
            Require(canvas.TryClientToImage(new PointF(130, 90), out var sub) && Math.Abs(sub.X - .25f) < 1e-5 && Math.Abs(sub.Y - .25f) < 1e-5, "Subpixel conversion.");
            var changed = false;
            canvas.PixelChanged += value => changed |= value?.Sample?.MonoDn == 0x1234;
            Mouse(canvas, "OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, 100, 60, 0));
            Require(changed, "Cursor event did not publish native DN.");

            using(Bitmap render = new(canvas.Width, canvas.Height))
            {
                canvas.DrawToBitmap(render, canvas.ClientRectangle);
                Require(render.GetPixel(100, 60).G > 150, "Crosshair not rendered.");
                Color magnified = render.GetPixel(167, 127);
                Require(magnified.R == magnified.G && magnified.G == magnified.B && magnified.R is >= 16 and <= 20, "Magnifier did not use the unmarked image preview.");
            }

            // Zoom anchored at cursor; right button pans without touching image coordinates.
            Mouse(canvas, "OnMouseWheel", new MouseEventArgs(MouseButtons.None, 0, 100, 60, -120));
            Require(canvas.TryImageToClient(PointF.Empty,     out PointF zoomed)   && zoomed                     == center, "Zoom anchor drift.");
            Require(canvas.TryImageToClient(new PointF(1, 0), out PointF adjacent) && Math.Abs(adjacent.X - 196) < 1e-4,    "Zoom did not change scale.");
            Mouse(canvas, "OnMouseDown", new MouseEventArgs(MouseButtons.Right, 1, 100, 60, 0));
            Mouse(canvas, "OnMouseMove", new MouseEventArgs(MouseButtons.Right, 0, 120, 70, 0));
            Mouse(canvas, "OnMouseUp",   new MouseEventArgs(MouseButtons.Right, 1, 120, 70, 0));
            Require(canvas.TryImageToClient(PointF.Empty, out PointF moved) && moved == new PointF(120, 70), "Pan conversion.");
            canvas.ActualSize();
            Require(canvas.TryImageToClient(PointF.Empty, out PointF actual) && actual == new PointF(159.5f, 119.5f), "1:1 center.");
            bool cleared = false;
            canvas.PixelChanged += value => cleared |= value is null;
            canvas.SetImage(new Bitmap(2, 2));
            Require(cleared,                                                                                         "Image switch did not clear the pixel event.");
            Require(canvas.TryProbe(center, out ImageCanvas.PixelProbe? previewOnly) && previewOnly!.Sample is null, "Display bitmap presented as native DN.");
            using VisionImage image  = NativeInspector.FromSamples(new byte[120 * 100], 120, 100, 120, PixelFormatKind.Mono8);
            PlanarPoint[]     pixels = [new(10, 10), new(100, 10), new(100, 80), new(10, 80)];
            PlanarPoint Truth(PlanarPoint p) => new(p.X * .2 + 5, p.Y * .5 - 2);
            PlanarModel              model       = NativePlanarCalibration.Solve(120, 100, pixels.Select(p => new PlanarCorrespondence(p, Truth(p))).ToArray());
            DateTimeOffset           now         = DateTimeOffset.UtcNow;
            PlanarCalibrationVersion calibration = new(Guid.NewGuid(), 1, "test", "QA", now.AddDays(-1), now.AddDays(1), PlanarImagePlane.Raw, "fixture-optics", model, .01, []);
            canvas.SetNativeImage(image, calibration: calibration, planeIdentity: "fixture-optics");
            Require(canvas.TryImageToWorld(new PlanarPoint(20, 20), out PlanarPoint world, out string _) && Math.Abs(world.X - 9) < 1e-6 && Math.Abs(world.Y - 8) < 1e-6, "Valid world coordinates.");
            Require(!canvas.TryImageToWorld(new PlanarPoint(5, 20), out PlanarPoint _,     out string _),                                                                 "Extrapolation allowed.");
            canvas.SetNativeImage(image, calibration: calibration, planeIdentity: "wrong");
            Require(!canvas.TryImageToWorld(new PlanarPoint(20, 20), out PlanarPoint _, out string _), "Wrong identity accepted.");
            canvas.SetNativeImage(image, calibration: calibration, planeIdentity: "fixture-optics", plane: PlanarImagePlane.Undistorted);
            Require(!canvas.TryImageToWorld(new PlanarPoint(20, 20), out PlanarPoint _, out string _), "Wrong plane accepted.");
            canvas.SetNativeImage(image, calibration: calibration, planeIdentity: "fixture-optics", asOf: now.AddDays(2));
            Require(!canvas.TryImageToWorld(new PlanarPoint(20, 20), out PlanarPoint _, out string _), "Expired calibration accepted.");
            canvas.SetNativeImage(image, calibration: calibration, planeIdentity: "fixture-optics", asOf: now);

            canvas.SetRoiShapes([
                new RoiShape(RoiShapeKind.Rectangle,        false, 20, 20, 10, 8, 0) { Locked = true },
                new RoiShape(RoiShapeKind.RotatedRectangle, false, 40, 20, 10, 8, 30),
                new RoiShape(RoiShapeKind.Circle,           false, 60, 20, 12, 0, 0),
                new RoiShape(RoiShapeKind.Ellipse,          false, 80, 20, 15, 9, 20),
                new RoiShape(RoiShapeKind.Polygon,          false, 0,  0,  0,  0, 0, [new RoiVertex(10, 50), new RoiVertex(30, 45), new RoiVertex(25, 65)]),
                new RoiShape(RoiShapeKind.Line,             false, 0,  0,  4,  0, 0, [new RoiVertex(40, 50), new RoiVertex(55, 65)]),
                new RoiShape(RoiShapeKind.Point,            false, 70, 50, 0,  0, 0),
                new RoiShape(RoiShapeKind.Annulus,          false, 90, 50, 16, 8, 0),
                new RoiShape(RoiShapeKind.Circle,           true,  20, 20, 4,  0, 0),
            ]);

            using(Bitmap render = new(canvas.Width, canvas.Height))
            {
                canvas.DrawToBitmap(render, canvas.ClientRectangle);
            }
            Require(NativePixelAccess.Read(image, 20, 20).MonoDn == 0, "ROI painting modified actual image.");
            canvas.SetNativeImage(image);
            FieldInfo field = typeof(ImageCanvas).GetField("_roiShapes", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Require(((RoiShape[])field.GetValue(canvas)!).Length == 0, "Stale ROI after image switch.");
            canvas.SetImage(null);
            Require(!canvas.TryProbe(center, out ImageCanvas.PixelProbe? _), "Stale DN after clear.");
            Console.WriteLine("PASS ImageCanvas STA: fit/zoom/pan/1:1, overlay separation, DN, crosshair, world gates, 8 ROI shapes.");
        }

        private static void Mouse(ImageCanvas canvas, string method, MouseEventArgs args) => typeof(ImageCanvas).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(canvas, [args]);

        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(ArgumentOutOfRangeException)
            {
                return;
            }
            throw new InvalidOperationException(message);
        }

        private static void Require(bool value, string message)
        {
            if(!value)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}
