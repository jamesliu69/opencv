using System.Runtime.InteropServices;

namespace VisionPro
{
    internal enum RoiShapeKind
    {
        Rectangle,
        RotatedRectangle,
        Circle,
        Ellipse,
        Polygon,
        Line,
        Point,
        Annulus,
    }

    internal sealed record RoiVertex(double X, double Y);

    /// <summary>
    ///     Image coordinates: integer pixel centers, full geometry inside outer edges [-.5, width-.5].
    ///     Rectangle/ellipse X,Y are center; width/height are full sizes. Positive angle is CCW.
    ///     Circle width is diameter, height zero; annulus width/height are outer/inner diameters.
    ///     Line uses two points and full stroke width with round caps; polygon uses vertices.
    ///     Point uses integer X,Y. Unused numeric fields must be zero. All boundaries are inclusive.
    /// </summary>
    internal sealed record RoiShape(RoiShapeKind Kind, bool Exclude, double X, double Y, double Width, double Height, double AngleDegrees, RoiVertex[]? Points = null)
    {
        internal bool Locked { get; init; }
    }

    internal static class NativeRoiMask
    {
        internal const int MaximumShapes           = 64;
        internal const int MaximumVerticesPerShape = 256;
        internal const int MaximumVertices         = 4096;

        private const string Library = "VisionPro.Native.dll";

        /// <summary>
        ///     Validate shape structure without actual frame dimensions. Rasterize still checks
        ///     actual image bounds, pixel coverage, final nonempty union-minus-exclusions and work budget.
        /// </summary>
        internal static void ValidateShapes(IReadOnlyList<RoiShape> shapes)
        {
            (Shape[] native, Vertex[] points) = Pack(shapes);
            _                                 = NativeInspector.AbiVersion;

            try
            {
                NativeMethods.Check(ValidateNative(native, native.Length, points, points.Length));
            }
            catch(InvalidDataException error)
            {
                throw new ArgumentException(error.Message, nameof(shapes), error);
            }
        }

        /// <summary>Independent Mono8 image; 255 is included, 0 is excluded. No image pixels are changed.</summary>
        internal static VisionImage Rasterize(int width, int height, IReadOnlyList<RoiShape> shapes)
        {
            (Shape[] native, Vertex[] points) = Pack(shapes);
            _                                 = NativeInspector.AbiVersion;
            int status = RasterizeNative(width, height, native, native.Length, points, points.Length, out ImageHandle handle);

            try
            {
                NativeMethods.Check(status);

                if(handle.IsInvalid)
                {
                    throw new InvalidDataException("原生 ROI 遮罩無效。");
                }
                return new VisionImage(handle);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        /// <summary>
        ///     Only Bright/Dark/Fixed GoldenDifference support the geometric mask.
        ///     All morphology steps stay within valid domain; no implicit fixture transform or rectangle fallback.
        /// </summary>
        internal static NativeToolResult Inspect(VisionImage candidate, VisionImage? reference, InspectionTool tool, IReadOnlyList<RoiShape> shapes, bool render)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            ArgumentNullException.ThrowIfNull(tool);

            if(tool.Kind is not (ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference) || tool.Region is not null || tool.Alignment != AlignmentMode.Fixed || tool.UseFixture)
            {
                throw new InvalidDataException("幾何 ROI 僅支援固定座標亮／暗／基準差異，不可與矩形 ROI 或 Fixture 並用。");
            }
            using VisionImage     mask    = Rasterize(candidate.Width, candidate.Height, shapes);
            NativeMethods.Options options = new() { Kind = (int)tool.Kind, Threshold = tool.Threshold, MinArea = tool.MinArea, MinCount = tool.MinCount, MaxCount = tool.MaxCount, MaxItemArea = tool.MaxItemArea, Alignment = (int)tool.Alignment, Morphology = (int)tool.Morphology, KernelSize = tool.KernelSize };
            int                   status;
            ResultHandle          result;

            if(reference is null)
            {
                status = InspectWithoutReference(candidate.Handle, IntPtr.Zero, in options, mask.Handle, render ? 1 : 0, out result);
            }
            else
            {
                status = InspectNative(candidate.Handle, reference.Handle, in options, mask.Handle, render ? 1 : 0, out result);
            }

            using(result)
            {
                NativeMethods.Check(status);

                if(result.IsInvalid)
                {
                    throw new InvalidDataException("原生遮罩檢測結果無效。");
                }
                NativeMethods.Check(NativeMethods.ResultInfo(result, out int passed, out int count));

                if(count < 0)
                {
                    throw new InvalidDataException("原生遮罩檢測缺陷數無效。");
                }
                string               note  = Marshal.PtrToStringUTF8(NativeMethods.ResultNote(result)) ?? string.Empty;
                NativeMethods.Item[] items = new NativeMethods.Item[count];
                NativeMethods.Check(NativeMethods.ResultFindings(result, items, count));
                Finding[] findings = new Finding[count];

                for(int i = 0; i < count; i++)
                {
                    findings[i] = new Finding(items[i].X, items[i].Y, items[i].Width, items[i].Height, items[i].Area);
                }
                Bitmap? overlay = null;

                if(render)
                {
                    int overlayStatus = NativeMethods.ResultOverlay(result, out ImageHandle imageHandle);

                    try
                    {
                        NativeMethods.Check(overlayStatus);

                        if(imageHandle.IsInvalid)
                        {
                            throw new InvalidDataException("原生遮罩疊圖無效。");
                        }
                        using VisionImage image = new(imageHandle);
                        overlay = NativeInspector.Preview(image);
                    }
                    catch
                    {
                        imageHandle.Dispose();
                        throw;
                    }
                }
                return new NativeToolResult(passed != 0, note, findings, overlay);
            }
        }

        private static (Shape[] Shapes, Vertex[] Points) Pack(IReadOnlyList<RoiShape> shapes)
        {
            ArgumentNullException.ThrowIfNull(shapes);

            if(shapes.Count is < 1 or > MaximumShapes)
            {
                throw new ArgumentException("ROI 形狀數量必須為 1–64。", nameof(shapes));
            }
            Shape[]      native = new Shape[shapes.Count];
            List<Vertex> points = new();

            for(int i = 0; i < native.Length; i++)
            {
                RoiShape shape = shapes[i]            ?? throw new ArgumentException("ROI 形狀不可為空。", nameof(shapes));
                int      count = shape.Points?.Length ?? 0;

                if(count > MaximumVerticesPerShape || points.Count + count > MaximumVertices)
                {
                    throw new ArgumentException("ROI 頂點數量超出上限。", nameof(shapes));
                }
                native[i] = new Shape { Kind = (int)shape.Kind, Exclude = shape.Exclude ? 1 : 0, PointOffset = points.Count, PointCount = count, X = shape.X, Y = shape.Y, Width = shape.Width, Height = shape.Height, AngleDegrees = shape.AngleDegrees };

                if(shape.Points is not null)
                {
                    foreach(var p in shape.Points)
                    {
                        if(p is null)
                        {
                            throw new ArgumentException("ROI 頂點不可為空。", nameof(shapes));
                        }
                        points.Add(new Vertex { X = p.X, Y = p.Y });
                    }
                }
            }
            return (native, points.ToArray());
        }

        [DllImport(Library, EntryPoint = "vp_roi_validate", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int ValidateNative([In] Shape[] shapes, int shapeCount, [In] Vertex[] points, int pointCount);

        [DllImport(Library, EntryPoint = "vp_roi_rasterize", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int RasterizeNative(int width, int height, [In] Shape[] shapes, int shapeCount, [In] Vertex[] points, int pointCount, out ImageHandle output);

        [DllImport(Library, EntryPoint = "vp_inspect_masked", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int InspectNative(ImageHandle candidate, ImageHandle reference, in NativeMethods.Options options, ImageHandle mask, int render, out ResultHandle output);

        [DllImport(Library, EntryPoint = "vp_inspect_masked", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int InspectWithoutReference(ImageHandle candidate, IntPtr reference, in NativeMethods.Options options, ImageHandle mask, int render, out ResultHandle output);

        [StructLayout(LayoutKind.Sequential)]
        private struct Vertex
        {
            public double X, Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Shape
        {
            public int    Kind, Exclude, PointOffset, PointCount;
            public double X,    Y,       Width,       Height, AngleDegrees;
        }
    }
}
