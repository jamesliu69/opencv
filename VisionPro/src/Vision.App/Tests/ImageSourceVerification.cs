using System.Drawing.Imaging;
using System.Security.Cryptography;

namespace VisionPro
{
    /// <summary>Real native-decoder verification against isolated image fixtures; no devices are accessed.</summary>
    internal static class ImageSourceVerification
    {
        internal static int Run() => Task.Run(RunAsync).GetAwaiter().GetResult();

        private static async Task<int> RunAsync()
        {
            string root = Path.Combine(Path.GetTempPath(), "VisionPro-ImageSources-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);

            try
            {
                string png    = Path.Combine(root, "01-color.png");
                string bad    = Path.Combine(root, "02-bad.png");
                string bmp    = Path.Combine(root, "03-color.BMP");
                string mono16 = Path.Combine(root, "04-mono16.png");
                string jpg    = Path.Combine(root, "05-color.jpg");
                string pgm    = Path.Combine(root, "06-mono16.pgm");
                string ppm    = Path.Combine(root, "07-color.ppm");
                string ppm16  = Path.Combine(root, "08-color16.ppm");

                using(var bitmap = new Bitmap(3, 2, PixelFormat.Format24bppRgb))
                {
                    bitmap.SetPixel(0, 0, Color.Red);
                    bitmap.Save(png, ImageFormat.Png);
                    bitmap.SetPixel(0, 0, Color.Blue);
                    bitmap.Save(bmp, ImageFormat.Bmp);
                    bitmap.Save(jpg, ImageFormat.Jpeg);
                }

                // Real 2x2 grayscale PNG, unsigned 16-bit samples 1024,1025,1026,1027.
                File.WriteAllBytes(mono16, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACEAAAAAAHTY67AAAAEklEQVR4nGNgYWBhZGBhYmEGAABxABcQcMBKAAAAAElFTkSuQmCC"));
                File.WriteAllBytes(bad,    [0x41, 0x42, 0x43]);
                File.WriteAllBytes(pgm,    [.. "P5\n2 1\n65535\n"u8, 0x04, 0x00, 0x04, 0x03]);
                File.WriteAllBytes(ppm,    [.. "P6\n2 1\n255\n"u8, 255, 0, 0, 0, 0, 255]);

                File.WriteAllBytes(ppm16, [
                    .. "P6\n2 1\n65535\n"u8,
                    0xff, 0xff, 0, 0, 0, 0, 0, 0, 0, 0, 0xff, 0xff,
                ]);
                File.WriteAllText(Path.Combine(root, "00-not-an-image.txt"), "ignored");
                string nested = Path.Combine(root,   "nested");
                Directory.CreateDirectory(nested);
                File.Copy(png, Path.Combine(nested, "00-nested.png"));
                IImageSource replay = new FolderReplayImageSource(root, "fixture-replay");

                // The replay manifest is fixed at construction, even if a later file appears.
                string added = Path.Combine(root, "00-later.png");
                File.Copy(png, added);
                using var cancelled = new CancellationTokenSource();
                cancelled.Cancel();
                await Throws<OperationCanceledException>(() => replay.AcquireAsync(NewRequest(), cancelled.Token));
                ImageRequest first = NewRequest();
                Guid         firstFrame;

                using(ImageFrame frame = await replay.AcquireAsync(first, CancellationToken.None))
                {
                    VerifyFrame(frame, first, png, "fixture-replay", FramePixelFormat.Bgr24, 3, 2, 9);
                    firstFrame = frame.Metadata.FrameId;
                    using var preview = NativeInspector.Preview(frame.Image);
                    Check(preview.GetPixel(0, 0).R == 255, "PNG decoded pixels");
                    byte[] copy = frame.CopyEncodedBytes();
                    copy[0] = 0;
                    Check(frame.CopyEncodedBytes().SequenceEqual(File.ReadAllBytes(png)), "encoded bytes isolated");
                }
                await Throws<InvalidOperationException>(() => replay.AcquireAsync(first,                                     CancellationToken.None));
                await Throws<InvalidOperationException>(() => replay.AcquireAsync(first with { TriggerId = Guid.NewGuid() }, CancellationToken.None));
                await Throws<InvalidOperationException>(() => replay.AcquireAsync(first with { RequestId = Guid.NewGuid() }, CancellationToken.None));
                await Throws<ArgumentException>(() => replay.AcquireAsync(new ImageRequest(Guid.Empty,     Guid.NewGuid()),  CancellationToken.None));
                await Throws<ArgumentException>(() => replay.AcquireAsync(new ImageRequest(Guid.NewGuid(), Guid.Empty),      CancellationToken.None));
                ImageRequest corruptRequest = NewRequest();
                var          corrupt        = await Throws<ImageAcquisitionException>(() => replay.AcquireAsync(corruptRequest, CancellationToken.None));
                Check(corrupt.Request == corruptRequest && corrupt.SourcePath == bad && corrupt.CopyEncodedBytes().SequenceEqual(File.ReadAllBytes(bad)) && corrupt.SourceHash == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(bad))), "failed decode retains exact original bytes and request ID");
                await Throws<InvalidOperationException>(() => replay.AcquireAsync(corruptRequest, CancellationToken.None));
                ImageRequest third = NewRequest();

                using(ImageFrame frame = await replay.AcquireAsync(third, CancellationToken.None))
                {
                    VerifyFrame(frame, third, bmp, "fixture-replay", FramePixelFormat.Bgr24, 3, 2, 9);
                    Check(frame.Metadata.FrameId != firstFrame, "no stale frame after corrupt file");
                    using var preview = NativeInspector.Preview(frame.Image);
                    Check(preview.GetPixel(0, 0).B == 255, "BMP decoded pixels and padded source rows");
                }
                ImageRequest fourth = NewRequest();

                using(ImageFrame frame = await replay.AcquireAsync(fourth, CancellationToken.None))
                {
                    VerifyFrame(frame, fourth, mono16, "fixture-replay", FramePixelFormat.Mono16, 2, 2, 4);
                    Check(frame.Image.BitDepth == 16, "native 16-bit depth preserved");
                    var tool   = new InspectionTool(Guid.NewGuid(), "16-bit threshold", ToolKind.Bright, true, null, 1025, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
                    var result = NativeInspector.Inspect(frame.Image, null, tool, false);
                    Check(!result.Passed && result.Findings.Length == 1 && result.Findings[0].Area == 2, "16-bit original samples remain above threshold");
                }

                foreach((string path, FramePixelFormat format, int width, int height, int stride) in new[] { (jpg, FramePixelFormat.Bgr24, 3, 2, 9), (pgm, FramePixelFormat.Mono16, 2, 1, 4), (ppm, FramePixelFormat.Bgr24, 2, 1, 6), (ppm16, FramePixelFormat.Bgr48, 2, 1, 12) })
                {
                    ImageRequest     request = NewRequest();
                    using ImageFrame frame   = await replay.AcquireAsync(request, CancellationToken.None);
                    VerifyFrame(frame, request, path, "fixture-replay", format, width, height, stride);

                    if(path == ppm || path == ppm16)
                    {
                        using Bitmap preview = NativeInspector.Preview(frame.Image);
                        Check(preview.GetPixel(0, 0).R == 255 && preview.GetPixel(1, 0).B == 255, "PPM native RGB to BGR conversion");
                    }
                }
                ImageRequest eof = NewRequest();
                await Throws<EndOfStreamException>(() => replay.AcquireAsync(eof,          CancellationToken.None));
                await Throws<EndOfStreamException>(() => replay.AcquireAsync(eof,          CancellationToken.None));
                await Throws<InvalidOperationException>(() => replay.AcquireAsync(first,   CancellationToken.None));
                await Throws<EndOfStreamException>(() => replay.AcquireAsync(NewRequest(), CancellationToken.None));
                string empty = Path.Combine(root, "empty");
                Directory.CreateDirectory(empty);
                await Throws<EndOfStreamException>(() => new FolderReplayImageSource(empty).AcquireAsync(NewRequest(), CancellationToken.None));

                // A file source is single-use. A new workpiece uses a new source instance.
                string current = Path.Combine(root, "current.png");
                File.Copy(png, current);
                IImageSource file        = new FileImageSource(current);
                ImageRequest fileRequest = NewRequest();

                using(ImageFrame old = await file.AcquireAsync(fileRequest, CancellationToken.None))
                {
                    VerifyFrame(old, fileRequest, current, "offline-file", FramePixelFormat.Bgr24, 3, 2, 9);
                    File.Copy(mono16, current, overwrite: true);
                    ImageRequest next = NewRequest();
                    await Throws<EndOfStreamException>(() => file.AcquireAsync(next, CancellationToken.None));
                    using ImageFrame fresh = await new FileImageSource(current).AcquireAsync(next, CancellationToken.None);
                    VerifyFrame(fresh, next, current, "offline-file", FramePixelFormat.Mono16, 2, 2, 4);
                    Check(old.Metadata.FrameId != fresh.Metadata.FrameId && old.SourceHash != fresh.SourceHash && old.Image.BitDepth == 8, "fresh file content and independent frame lifetime");
                }
                File.Delete(current);
                await Throws<FileNotFoundException>(() => new FileImageSource(current).AcquireAsync(NewRequest(), CancellationToken.None));
                await Throws<InvalidOperationException>(() => file.AcquireAsync(fileRequest, CancellationToken.None));

                // A syntactically recognizable but truncated PNG must also fail the native decoder.
                string truncated = Path.Combine(root, "truncated.png");
                File.WriteAllBytes(truncated, File.ReadAllBytes(mono16)[..33]);
                await Throws<ImageAcquisitionException>(() => new FileImageSource(truncated).AcquireAsync(NewRequest(), CancellationToken.None));

                // Deterministically exercise cancellation after admission, not just pre-cancellation.
                using CancellationTokenSource activeCancellation = new();
                ControlledSource              cancellingSource   = new(png, activeCancellation.Cancel);
                ImageRequest                  cancelledRequest   = NewRequest();
                await Throws<OperationCanceledException>(() => cancellingSource.AcquireAsync(cancelledRequest, activeCancellation.Token));
                await Throws<InvalidOperationException>(() => cancellingSource.AcquireAsync(cancelledRequest,  CancellationToken.None));

                // Hold the first admission while a second request arrives; no wait queue or frame reuse.
                using ManualResetEventSlim entered = new();
                using ManualResetEventSlim release = new();

                ControlledSource blockingSource = new(png, () =>
                {
                    entered.Set();

                    if(!release.Wait(TimeSpan.FromSeconds(10)))
                    {
                        throw new TimeoutException("fixture admission");
                    }
                });
                ImageRequest     running  = NewRequest();
                ImageRequest     rejected = NewRequest();
                Task<ImageFrame> inFlight = Task.Run(() => blockingSource.AcquireAsync(running, CancellationToken.None));

                try
                {
                    Check(entered.Wait(TimeSpan.FromSeconds(10)), "first request admitted");
                    await Throws<InvalidOperationException>(() => blockingSource.AcquireAsync(rejected, CancellationToken.None));
                }
                finally
                {
                    release.Set();
                }

                using(ImageFrame frame = await inFlight)
                {
                    VerifyFrame(frame, running, png, "fixture-controlled", FramePixelFormat.Bgr24, 3, 2, 9);
                }

                using(ImageFrame frame = await blockingSource.AcquireAsync(rejected, CancellationToken.None))
                {
                    VerifyFrame(frame, rejected, png, "fixture-controlled", FramePixelFormat.Bgr24, 3, 2, 9);
                }
                Console.WriteLine("PASS ImageSourceVerification: ABI 2 PNG/BMP/JPEG/PGM/PPM, native metadata, 16-bit, IDs, replay, original on bad decode, cancellation, EOF, duplicate and busy rejection");
                return 0;
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        private static ImageRequest NewRequest() => new(Guid.NewGuid(), Guid.NewGuid());

        private static void VerifyFrame(ImageFrame frame, ImageRequest request, string path, string cameraId, FramePixelFormat format, int width, int height, int stride)
        {
            FrameMetadata m = frame.Metadata;
            Check(m.CameraId == cameraId && m.RequestId == request.RequestId && m.TriggerId == request.TriggerId && m.FrameId != Guid.Empty && m.Timestamp.Offset == TimeSpan.Zero && m.Timestamp <= DateTimeOffset.UtcNow && m.PixelFormat == format && m.Width == width && m.Height == height && m.Stride == stride && frame.Image.Width == width && frame.Image.Height == height && frame.Image.Stride == stride && frame.Image.Channels == (format is FramePixelFormat.Mono8 or FramePixelFormat.Mono16 ? 1 : 3) && frame.Image.BitDepth == (format is FramePixelFormat.Mono16 or FramePixelFormat.Bgr48 ? 16 : 8), "native metadata and request/trigger correlation");
            byte[] original = File.ReadAllBytes(path);
            Check(frame.Source == Path.GetFullPath(path) && frame.CopyEncodedBytes().SequenceEqual(original) && frame.SourceHash == Convert.ToHexString(SHA256.HashData(original)), "exact original file and hash");
        }

        private static void Check(bool condition, string name)
        {
            if(!condition)
            {
                throw new InvalidOperationException("Image source verification failed: " + name);
            }
        }

        private static async Task<T> Throws<T>(Func<Task<ImageFrame>> action) where T : Exception
        {
            try
            {
                using ImageFrame unexpected = await action();
            }
            catch(T error)
            {
                return error;
            }
            throw new InvalidOperationException("Expected exception: " + typeof(T).Name);
        }

        private sealed class ControlledSource(string path, Action onAdmission) : OfflineImageSource("fixture-controlled", 2)
        {
            protected override string NextPath()
            {
                onAdmission();
                return path;
            }
        }
    }
}
