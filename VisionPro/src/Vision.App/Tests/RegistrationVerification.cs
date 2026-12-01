using System.Buffers.Binary;

namespace VisionPro
{
    internal static class RegistrationVerification
    {
        private const int Width = 192, Height = 160;

        internal static void Run()
        {
            var random = new Random(20261129);
            var noise  = new double[Height, Width];

            for(int y = 0; y < Height; y++)
                for(int x = 0; x < Width; x++)
                    noise[y, x] = random.Next(1000, 5000);
            var source = new double[Height, Width];

            for(int y = 0; y < Height; y++)
                for(int x = 0; x < Width; x++)
                    source[y, x] = 25000 + .6 * noise[y, x] + .1 * (noise[y, Math.Max(0, x - 1)] + noise[y, Math.Min(Width - 1, x + 1)] + noise[Math.Max(0, y - 1), x] + noise[Math.Min(Height - 1, y + 1), x]);
            using var reference = Image((x, y) => source[y, x]);
            using var shifted   = Warp(source, 1, 0, 5, 0, 1, -4);
            var       region    = new Roi(20, 16, 150, 128);
            var       phase     = NativeRegistration.Register(shifted, reference, region, RegistrationMode.PhaseCorrelation, 12);
            Near(phase.M02,           5,  .5);
            Near(phase.M12,           -4, .5);
            Near(phase.CenterOffsetX, 5,  .5);
            Near(phase.CenterOffsetY, -4, .5);
            Near(phase.M00,           1,  0);
            Near(phase.M11,           1,  0);
            Confidence(phase);
            using var fractional  = Warp(source, 1, 0, -3.375, 0, 1, 2.625);
            var       translation = NativeRegistration.Register(fractional, reference, region, RegistrationMode.EccTranslation, 12);
            Near(translation.M02, -3.375, .3);
            Near(translation.M12, 2.625,  .3);
            Confidence(translation);
            using var affine = Warp(source, 1.004, .008, 2, -.006, 1.005, -2);
            var       pose   = NativeRegistration.Register(affine, reference, region, RegistrationMode.EccAffine, 12);
            Near(pose.M00, 1.004, .004);
            Near(pose.M01, .008,  .004);
            Near(pose.M10, -.006, .004);
            Near(pose.M11, 1.005, .004);
            Near(pose.M02, 2,     .6);
            Near(pose.M12, -2,    .6);
            Confidence(pose);
            using var periodic = Image((x, y) => source[y % 8, x % 8]);

            foreach(RegistrationMode mode in Enum.GetValues<RegistrationMode>())
                Reject(() => NativeRegistration.Register(periodic, periodic, region, mode, 12));
            using var flat = Image((x, y) => 30000);
            Reject(() => NativeRegistration.Register(flat, flat, region, RegistrationMode.PhaseCorrelation, 12));
            using var far = Warp(source, 1, 0, 20, 0, 1, 0);
            Reject(() => NativeRegistration.Register(far,     reference, region,                   RegistrationMode.EccTranslation,   12));
            Reject(() => NativeRegistration.Register(shifted, reference, region,                   RegistrationMode.PhaseCorrelation, 12, double.NaN));
            Reject(() => NativeRegistration.Register(shifted, reference, new Roi(190, 0, 10, 100), RegistrationMode.PhaseCorrelation, 12));
            Console.WriteLine("PASS registration P/Invoke: Mono16 padded stride, phase, subpixel ECC, affine global ROI and fail-closed validation");
        }

        private static VisionImage Warp(double[,] source, double a, double b, double tx, double c, double d, double ty)
        {
            double det = a * d - b * c;

            return Image((x, y) =>
            {
                double sx = Math.Clamp((d  * (x - tx) - b * (y - ty)) / det, 0, Width  - 1);
                double sy = Math.Clamp((-c * (x - tx) + a * (y - ty)) / det, 0, Height - 1);
                int    x0 = (int)sx,                     y0 = (int)sy;
                int    x1 = Math.Min(x0 + 1, Width - 1), y1 = Math.Min(y0 + 1, Height - 1);
                double fx = sx - x0,                     fy = sy  - y0;
                return (1      - fy) * ((1 - fx) * source[y0, x0] + fx * source[y0, x1]) + fy * ((1 - fx) * source[y1, x0] + fx * source[y1, x1]);
            });
        }

        private static VisionImage Image(Func<int, int, double> sample)
        {
            const int stride = Width * 2 + 10;
            var       data   = new byte[stride * Height];

            for(int y = 0; y < Height; y++)
                for(int x = 0; x < Width; x++)
                    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(y * stride + 2 * x, 2), (ushort)Math.Round(sample(x, y)));
            return NativeInspector.FromSamples(data, Width, Height, stride, PixelFormatKind.Mono16);
        }

        private static void Near(double actual, double expected, double tolerance)
        {
            if(!double.IsFinite(actual) || Math.Abs(actual - expected) > tolerance)
            {
                throw new InvalidDataException($"Registration truth mismatch: {actual} expected {expected} ± {tolerance}");
            }
        }

        private static void Confidence(RegistrationResult result)
        {
            if(!(result.Correlation >= .8 && result.PeakGap >= .04 && result.PhaseResponse >= .3))
            {
                throw new InvalidDataException("Registration confidence below requested threshold.");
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
            throw new InvalidDataException("Invalid or ambiguous registration was accepted.");
        }
    }
}
