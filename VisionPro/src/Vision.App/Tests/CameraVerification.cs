using System.Drawing.Imaging;
using System.Xml;

namespace VisionPro
{
    /// <summary>All verification is offline; no device enumeration, activation or hardware trigger.</summary>
    internal static class CameraVerification
    {
        private const   string VideoFixture = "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";
        internal static int    Run() => Task.Run(RunAsync).GetAwaiter().GetResult();

        private static async Task<int> RunAsync()
        {
            string root = Path.Combine(Path.GetTempPath(), "VisionPro-Camera-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);

            try
            {
                string images = Path.Combine(root, "images");
                Directory.CreateDirectory(images);

                using(var bitmap = new Bitmap(3, 2))
                {
                    bitmap.SetPixel(0, 0, Color.Red);
                    bitmap.Save(Path.Combine(images, "01.png"), ImageFormat.Png);
                    bitmap.SetPixel(0, 0, Color.Blue);
                    bitmap.Save(Path.Combine(images, "02.bmp"), ImageFormat.Bmp);
                }
                var settings = new CameraSettings("fixture", CameraMode.SimulatorFolder, images, 5000);
                var store    = new CameraSettingsStore(root);
                Require(store.Load() is null, "no default settings");
                store.Save(settings);
                Require(store.Load() == settings, "XML settings roundtrip");
                store.Save(settings with { TimeoutMilliseconds = 2000 });
                Require(store.Load()!.TimeoutMilliseconds == 2000, "atomic XML replace");
                Throws<ArgumentException>(() => store.Save(settings with { TimeoutMilliseconds = 0 }));
                string xml      = Path.Combine(root, "Camera", "Settings.xml");
                string validXml = File.ReadAllText(xml);
                File.WriteAllText(xml, "<!DOCTYPE CameraSettings [<!ENTITY x 'bad'>]><CameraSettings>&x;</CameraSettings>");
                Throws<XmlException>(() => store.Load());
                File.WriteAllText(xml, validXml.Replace("</CameraSettings>", "<Mode>SimulatorFile</Mode></CameraSettings>"));
                Throws<InvalidDataException>(() => store.Load());
                File.WriteAllText(xml, validXml);

                await using(var device = new SimulatorCameraDevice(settings))
                {
                    await ThrowsAsync<InvalidOperationException>(() => device.CaptureAsync(Request()));
                    await device.ConnectAsync();
                    Require(device.State == CameraDeviceState.Connected, "connected");
                    var       request = Request();
                    using var first   = await ((IImageSource)device).AcquireAsync(request, CancellationToken.None);
                    Verify(first, request, settings.CameraId, 3, 2);
                    var       next   = Request();
                    using var second = await device.CaptureAsync(next);
                    Verify(second, next, settings.CameraId, 3, 2);
                    Require(first.SourceHash != second.SourceHash && first.Metadata.FrameId != second.Metadata.FrameId, "new frame per request");

                    using(var preview = NativeInspector.Preview(first.Image))
                        Require(preview.GetPixel(0, 0).R == 255, "first frame remains owned by caller");
                    await ThrowsAsync<EndOfStreamException>(() => device.CaptureAsync(Request()));
                    await device.DisconnectAsync();
                    Require(device.State == CameraDeviceState.Disconnected, "disconnect");
                    await device.ConnectAsync();
                    using var reopened = await device.CaptureAsync(Request());
                    Require(reopened.Metadata.FrameId != first.Metadata.FrameId, "fresh frame after explicit replay restart");
                }
                var slowSettings = settings with { TimeoutMilliseconds = 100 };
                var slow         = new SlowSession();

                await using(var device = new CameraDevice(slowSettings, () => slow))
                {
                    await device.ConnectAsync();
                    var pending = device.CaptureAsync(Request());
                    await slow.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
                    await ThrowsAsync<InvalidOperationException>(() => device.CaptureAsync(Request()));
                    await ThrowsAsync<TimeoutException>(() => pending);
                    Require(device.State == CameraDeviceState.Faulted && slow.Returned, "timeout drains backend");
                    await device.DisconnectAsync();
                    Require(slow.Disposed, "timeout session disposed");
                }
                var drain = new SlowSession();

                await using(var device = new CameraDevice(settings, () => drain))
                {
                    await device.ConnectAsync();
                    var pending = device.CaptureAsync(Request());
                    await drain.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
                    await device.DisconnectAsync();
                    await ThrowsAsync<OperationCanceledException>(() => pending);
                    Require(drain.Returned && drain.Disposed && device.State == CameraDeviceState.Disconnected, "disconnect cancels and drains");
                }
                VerifyBmp();

                // Generated 128x96 H.264 MP4 (synthetic red frames, no device).
                string video = Path.Combine(root, "fixture.mp4");
                File.WriteAllBytes(video, Convert.FromBase64String(VideoFixture));
                var mediaSettings = new CameraSettings("mf-file-fixture", CameraMode.WindowsPreview, video, 10000);

                await using(var device = new CameraDevice(mediaSettings, () => MfCameraSession.OpenVideoFile(mediaSettings.CameraId, video)))
                {
                    await device.ConnectAsync();
                    var       a     = Request();
                    using var first = await device.CaptureAsync(a);
                    Verify(first, a, mediaSettings.CameraId, 128, 96);
                    var       b      = Request();
                    using var second = await device.CaptureAsync(b);
                    Verify(second, b, mediaSettings.CameraId, 128, 96);
                    Require(first.Metadata.FrameId     != second.Metadata.FrameId && second.Metadata.Timestamp >= first.Metadata.Timestamp, "MF fresh samples");
                    Require(first.Metadata.PixelFormat == FramePixelFormat.Bgr24  && first.Metadata.Stride     == first.Image.Stride,       "MF decoded native pixel layout");
                    Require(first.CopyEncodedBytes().AsSpan().StartsWith("BM"u8),                                                           "lossless BMP snapshot");
                    await device.DisconnectAsync();
                    using var preview = NativeInspector.Preview(first.Image);
                    Require(preview.Width == 128 && preview.GetPixel(0, 0).R > 200 && preview.GetPixel(0, 0).B < 40 && preview.GetPixel(0, 0).G < 40, "frame ownership independent of device lifetime and RGB conversion");
                }
                Console.WriteLine("PASS CameraVerification: XML, simulator ownership/metadata/EOF, timeout/drain, signed stride, native Media Foundation file preview; hardware not exercised");
                return 0;
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        private static unsafe void VerifyBmp()
        {
            byte[] data = [255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 255, 0, 0, 0, 0, 0];

            fixed(byte* p = data)
            {
                using var image   = NativeInspector.Open(MfNative.EncodeBmp(p, (uint)data.Length, p + 8, -8, 1, 2));
                using var preview = NativeInspector.Preview(image);
                Require(preview.GetPixel(0, 0).R == 255 && preview.GetPixel(0, 1).B == 255, "negative stride and row orientation");

                try
                {
                    _ = MfNative.EncodeBmp(p, 4, p, 8, 1, 2);
                }
                catch(InvalidDataException)
                {
                    return;
                }
                throw new Exception("Truncated buffer accepted.");
            }
        }

        private static ImageRequest Request() => new(Guid.NewGuid(), Guid.NewGuid());

        private static void Verify(ImageFrame frame, ImageRequest request, string cameraId, int width, int height)
        {
            var m = frame.Metadata;
            Require(m.CameraId == cameraId && m.RequestId == request.RequestId && m.TriggerId == request.TriggerId && m.FrameId != Guid.Empty && m.Width == width && m.Height == height && m.Stride == frame.Image.Stride && m.Timestamp.Offset == TimeSpan.Zero, "frame metadata");
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void Throws<T>(Action action) where T : Exception
        {
            try
            {
                action();
            }
            catch(T)
            {
                return;
            }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }

        private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
        {
            try
            {
                await action();
            }
            catch(T)
            {
                return;
            }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }

        private sealed class SlowSession : ICameraSession
        {
            internal bool                 Returned, Disposed;
            internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public async Task<ImageFrame> CaptureAsync(ImageRequest request, CancellationToken token)
            {
                Entered.SetResult();

                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    throw new InvalidOperationException();
                }
                finally
                {
                    Returned = true;
                }
            }

            public void Dispose()
            {
                Require(Returned, "dispose before operation drained");
                Disposed = true;
            }
        }
    }
}
