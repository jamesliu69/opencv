using System.Buffers.Binary;

namespace VisionPro
{
    internal static class RoiMaskNativeVerification
    {
        internal static void Run()
        {
            const int  w         = 12, h = 12;
            RoiShape   circle    = new(RoiShapeKind.Circle, false, 6, 6, 4, 0, 0);
            RoiShape   exclusion = new(RoiShapeKind.Point, true, 6, 6, 0, 0, 0);
            RoiShape   point     = new(RoiShapeKind.Point, false, 1, 1, 0, 0, 0) { Locked = true };
            RoiShape[] shapes    = [exclusion, circle, point];
            NativeRoiMask.ValidateShapes(shapes);
            using var mask = NativeRoiMask.Rasterize(w, h, shapes);
            Check(mask.Width == w && mask.Height == h && mask.BitDepth == 8 && mask.Channels == 1, "Mask metadata");
            using var bitmap   = NativeInspector.Preview(mask);
            int       included = 0;

            for(int y = 0; y < h; y++)
                for(int x = 0; x < w; x++)
                {
                    bool expected = ((x - 6) * (x - 6) + (y - 6) * (y - 6) <= 4 && (x != 6 || y != 6)) || (x == 1 && y == 1);
                    var  pixel    = bitmap.GetPixel(x, y);
                    Check(pixel.R == (expected ? 255 : 0) && pixel.G == pixel.R && pixel.B == pixel.R, "Pixel-center truth");

                    if(expected)
                    {
                        included++;
                    }
                }
            Check(included == 13, "Union and exclusion area");

            // Padded Mono16 stride and tiny raw DN difference: no down-conversion during inspection.
            int    stride         = w          * 2 + 4;
            byte[] candidateBytes = new byte[h * stride], goldenBytes = new byte[h * stride];

            for(int y = 0; y < h; y++)
                for(int x = 0; x < w; x++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(candidateBytes.AsSpan(y * stride + x * 2, 2), 50001);
                    BinaryPrimitives.WriteUInt16LittleEndian(goldenBytes.AsSpan(y    * stride + x * 2, 2), 50000);
                }
            using var candidate = NativeInspector.FromSamples(candidateBytes, w, h, stride, PixelFormatKind.Mono16);
            using var golden    = NativeInspector.FromSamples(goldenBytes,    w, h, stride, PixelFormatKind.Mono16);
            var       tool      = new InspectionTool(Guid.NewGuid(), "masked", ToolKind.Bright, true, null, 50000, 1, 2, 2, 12, AlignmentMode.Fixed, Morphology.None, 3);
            var       bright    = NativeRoiMask.Inspect(candidate, null, tool, shapes, true);

            using(bright.Overlay)
            {
                Check(bright.Passed              && bright.Overlay is not null && bright.Findings.Select(f => f.Area).SequenceEqual([1, 12]), "Bright native masked areas");
                Check(bright.Overlay!.Width == w && bright.Overlay.Height == h,                                                               "Overlay dimensions");
            }
            var dark = NativeRoiMask.Inspect(golden, null, tool with { Kind = ToolKind.Dark }, shapes, false);
            Check(dark.Passed && dark.Findings.Select(f => f.Area).SequenceEqual([1, 12]), "Dark masked areas");
            var difference = NativeRoiMask.Inspect(candidate, golden, tool with { Kind = ToolKind.GoldenDifference, Threshold = 0 }, shapes, false);
            Check(difference.Passed && difference.Findings.Select(f => f.Area).SequenceEqual([1, 12]), "Golden masked Mono16 areas");

            // Re-read source through native raw-DN quality inspection, proving no image mutation.
            Check(NativeQualityCodes.Measure(candidate).Mean == 50001 && NativeQualityCodes.Measure(golden).Mean == 50000, "Original images changed");
            RoiShape polygon = new(RoiShapeKind.Polygon, false, 0, 0, 0, 0, 0, [new RoiVertex(2, 2), new RoiVertex(6, 6), new RoiVertex(6, 2), new RoiVertex(2, 6)]);
            ExpectArgument(() => NativeRoiMask.ValidateShapes([polygon]));
            ExpectArgument(() => NativeRoiMask.ValidateShapes([circle with { X = double.NaN }]));
            ExpectArgument(() => NativeRoiMask.ValidateShapes([exclusion]));
            ExpectInvalid(() => NativeRoiMask.Rasterize(w, h, [circle with { X = 0 }]).Dispose());
            ExpectInvalid(() => NativeRoiMask.Rasterize(w, h, [point, point with { Exclude = true }]).Dispose());
            ExpectInvalid(() => NativeRoiMask.Inspect(candidate, golden, tool with { Kind = ToolKind.GoldenDifference, Alignment = AlignmentMode.Translation }, shapes, false));
            ExpectInvalid(() => NativeRoiMask.Inspect(candidate, null,   tool with { UseFixture = true },                                                       shapes, false));
            ExpectInvalid(() => NativeRoiMask.Inspect(candidate, null,   tool with { Region = new Roi(0, 0, 4, 4) },                                            shapes, false));
            ExpectInvalid(() => NativeRoiMask.Inspect(candidate, null,   tool with { Kind = ToolKind.Caliper },                                                 shapes, false));
        }

        private static void Check(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException("ROI mask verification: " + message);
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
            throw new InvalidDataException("Invalid ROI mask accepted.");
        }

        private static void ExpectArgument(Action action)
        {
            try
            {
                action();
            }
            catch(ArgumentException)
            {
                return;
            }
            throw new InvalidDataException("Invalid ROI structure accepted.");
        }
    }
}
