namespace VisionPro
{
    internal static class PatternLocationVerification
    {
        internal static void Run()
        {
            const int width     = 64, height = 48, stride = width + 4;
            const int rw        = 20, rh     = 18, rs     = rw    + 2;
            var       reference = new byte[rh     * rs];
            var       candidate = new byte[height * stride];
            var       pattern   = new Roi(3, 4, 11, 9);
            var       search    = new Roi(5, 5, 54, 39);
            var       random    = new Random(133);

            for(int y = 0; y < pattern.Height; y++)
                for(int x = 0; x < pattern.Width; x++)
                    reference[(pattern.Y + y) * rs + pattern.X + x] = (byte)random.Next(20, 230);

            void Paste(int left, int top)
            {
                for(int y = 0; y < pattern.Height; y++)
                    for(int x = 0; x < pattern.Width; x++)
                        candidate[(top + pattern.Width - 1 - x) * stride + left + y] = reference[(pattern.Y + y) * rs + pattern.X + x];
            }

            Paste(23, 14);
            using var golden = NativeInspector.FromSamples(reference, rw,    rh,     rs,     PixelFormatKind.Mono8);
            using var source = NativeInspector.FromSamples(candidate, width, height, stride, PixelFormatKind.Mono8);
            PatternLocation Locate(VisionImage image, Roi? region = null) => NativePatternLocation.Locate(image, golden, region ?? search, pattern, -90, 90, 90, 1, 1, 1, .95, .05);
            var found = Locate(source);
            Near(found.CenterX,      27);
            Near(found.CenterY,      19);
            Near(found.AngleDegrees, 90);
            Near(found.Scale,        1);
            Near(found.Score,        1);
            Near(found.M00,          0);
            Near(found.M01,          1);
            Near(found.M02,          19);
            Near(found.M10,          -1);
            Near(found.M11,          0);
            Near(found.M12,          27);
            var first = found.Transform(3, 4);
            Near(first.X, 23);
            Near(first.Y, 24);
            var last = found.Transform(13, 12);
            Near(last.X,             31);
            Near(last.Y,             14);
            Near(found.Corners[0].X, 22.5);
            Near(found.Corners[0].Y, 24.5);
            Near(found.Corners[2].X, 31.5);
            Near(found.Corners[2].Y, 13.5);

            if(found.RunnerUpScore is not double runner || found.Score - runner < .05)
            {
                throw new InvalidDataException("Pattern competitor gap incorrect.");
            }
            Paste(43, 27);
            using var duplicate = NativeInspector.FromSamples(candidate, width, height, stride, PixelFormatKind.Mono8);
            ExpectInvalid(() => Locate(duplicate));
            ExpectInvalid(() => Locate(source, new Roi(23, 14, 18, 19)));
            ExpectInvalid(() => NativePatternLocation.Locate(source, golden, search, pattern, -90, 90, 31, 1, 1, 1, .95, .05));
        }

        private static void Near(double actual, double expected)
        {
            if(!double.IsFinite(actual) || Math.Abs(actual - expected) > 1e-5)
            {
                throw new InvalidDataException($"Pattern truth mismatch: expected {expected}, got {actual}.");
            }
        }

        private static void ExpectInvalid(Action action)
        {
            try
            {
                action();
            }
            catch(InvalidDataException)
            {
                return;
            }
            throw new InvalidDataException("Invalid or ambiguous pattern was accepted.");
        }
    }
}
