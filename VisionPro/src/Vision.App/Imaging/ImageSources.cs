using System.Security.Cryptography;

namespace VisionPro
{
    internal enum FramePixelFormat
    {
        Mono8,
        Mono16,
        Bgr24,
        Bgr48,
    }

    internal readonly record struct ImageRequest(Guid RequestId, Guid TriggerId);

    /// <summary>Pixel format and stride describe the actual native decoded image (after alpha removal).</summary>
    internal sealed record FrameMetadata(string CameraId, Guid FrameId, Guid TriggerId, Guid RequestId, DateTimeOffset Timestamp, FramePixelFormat PixelFormat, int Width, int Height, int Stride);

    /// <summary>Exact immutable encoded file snapshot, including when native decoding subsequently fails.</summary>
    internal sealed class EncodedImageCapture
    {
        private readonly byte[] _encoded;

        internal EncodedImageCapture(string source, byte[] encoded)
        {
            Source     = source;
            _encoded   = encoded;
            SourceHash = Convert.ToHexString(SHA256.HashData(encoded));
        }

        internal string Source     { get; }
        internal string SourceHash { get; }

        internal byte[]      CopyEncodedBytes() => (byte[])_encoded.Clone();
        internal VisionImage Decode()           => NativeInspector.Open(_encoded);
    }

    /// <summary>Owns the native decoded image and the exact encoded source bytes used for inspection.</summary>
    internal sealed class ImageFrame : IDisposable
    {
        private readonly EncodedImageCapture _capture;

        internal ImageFrame(FrameMetadata metadata, EncodedImageCapture capture, VisionImage image)
        {
            Metadata = metadata;
            _capture = capture;
            Image    = image;
        }

        internal FrameMetadata Metadata   { get; }
        internal string        Source     { get => _capture.Source; }
        internal string        SourceHash { get => _capture.SourceHash; }
        internal VisionImage   Image      { get; }
        public   void          Dispose()  => Image.Dispose();

        internal byte[] CopyEncodedBytes() => _capture.CopyEncodedBytes();
    }

    internal sealed class ImageAcquisitionException : IOException
    {
        internal ImageAcquisitionException(ImageRequest request, EncodedImageCapture capture, Exception inner) : base("影像解碼或驗證失敗：" + inner.Message, inner) => (Request, Capture) = (request, capture);

        internal ImageRequest        Request            { get; }
        internal EncodedImageCapture Capture            { get; }
        internal string              SourcePath         { get => Capture.Source; }
        internal string              SourceHash         { get => Capture.SourceHash; }
        internal byte[]              CopyEncodedBytes() => Capture.CopyEncodedBytes();
    }

    internal sealed class ImageAcquisitionCanceledException : OperationCanceledException
    {
        internal ImageAcquisitionCanceledException(ImageRequest request, EncodedImageCapture capture, OperationCanceledException inner, CancellationToken token) : base("取像已取消。", inner, token) => (Request, Capture) = (request, capture);

        internal ImageRequest        Request            { get; }
        internal EncodedImageCapture Capture            { get; }
        internal string              SourcePath         { get => Capture.Source; }
        internal string              SourceHash         { get => Capture.SourceHash; }
        internal byte[]              CopyEncodedBytes() => Capture.CopyEncodedBytes();
    }

    internal interface IImageSource
    {
        string CameraId { get; }

        /// <summary>Returns a newly acquired frame or throws; never returns a cached/previous frame.</summary>
        Task<ImageFrame> AcquireAsync(ImageRequest request, CancellationToken token);
    }

    /// <summary>
    ///     One in-flight acquisition per source and a finite admission budget.
    ///     An admitted request consumes its position even on acquisition failure or cancellation.
    ///     The production journal must enforce durable request uniqueness across source instances.
    /// </summary>
    internal abstract class OfflineImageSource : IImageSource
    {
        private readonly int           _capacity;
        private readonly object        _gate     = new();
        private readonly HashSet<Guid> _requests = new();
        private readonly HashSet<Guid> _triggers = new();
        private          bool          _busy;

        protected OfflineImageSource(string cameraId, int capacity)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);
            ArgumentOutOfRangeException.ThrowIfNegative(capacity);
            CameraId  = cameraId;
            _capacity = capacity;
        }

        public string CameraId { get; }

        public async Task<ImageFrame> AcquireAsync(ImageRequest request, CancellationToken token)
        {
            if(request.RequestId == Guid.Empty || request.TriggerId == Guid.Empty)
            {
                throw new ArgumentException("RequestId 及 TriggerId 不可為空。", nameof(request));
            }

            lock(_gate)
            {
                token.ThrowIfCancellationRequested();

                if(_requests.Contains(request.RequestId) || _triggers.Contains(request.TriggerId))
                {
                    throw new InvalidOperationException("RequestId 或 TriggerId 已使用，不得重複取像。");
                }

                if(_busy)
                {
                    throw new InvalidOperationException("影像來源忙碌，不接受另一個工件。");
                }

                if(_requests.Count >= _capacity)
                {
                    throw new EndOfStreamException("離線影像已播放完畢。");
                }
                _requests.Add(request.RequestId);
                _triggers.Add(request.TriggerId);
                _busy = true;
            }

            try
            {
                string path = NextPath();
                token.ThrowIfCancellationRequested();
                byte[]         bytes     = await ReadAsync(path, token).ConfigureAwait(false);
                DateTimeOffset timestamp = DateTimeOffset.UtcNow;
                var            capture   = new EncodedImageCapture(path, bytes);
                VisionImage?   image     = null;

                try
                {
                    token.ThrowIfCancellationRequested();

                    // The native call is not interruptible; await completion even during cancellation.
                    image = await Task.Run(capture.Decode).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();

                    FramePixelFormat format = (image.Channels, image.BitDepth) switch
                                              {
                                                  (1, 8)  => FramePixelFormat.Mono8,
                                                  (1, 16) => FramePixelFormat.Mono16,
                                                  (3, 8)  => FramePixelFormat.Bgr24,
                                                  (3, 16) => FramePixelFormat.Bgr48,
                                                  var _   => throw new InvalidDataException("原生影像像素格式無效。"),
                                              };
                    var metadata = new FrameMetadata(CameraId, Guid.NewGuid(), request.TriggerId, request.RequestId, timestamp, format, image.Width, image.Height, image.Stride);
                    var frame    = new ImageFrame(metadata, capture, image);
                    token.ThrowIfCancellationRequested();
                    image = null; // ownership transferred only on success
                    return frame;
                }
                catch(OperationCanceledException error)
                {
                    throw new ImageAcquisitionCanceledException(request, capture, error, token);
                }
                catch(Exception error) when(error is not OutOfMemoryException)
                {
                    if(token.IsCancellationRequested)
                    {
                        throw new ImageAcquisitionCanceledException(request, capture, new OperationCanceledException(token), token);
                    }
                    throw new ImageAcquisitionException(request, capture, error);
                }
                finally
                {
                    image?.Dispose();
                }
            }
            finally
            {
                lock(_gate)
                    _busy = false;
            }
        }

        protected abstract string NextPath();

        private static async Task<byte[]> ReadAsync(string path, CancellationToken token)
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

            if(stream.Length is <= 0 or > RecipeRepository.MaxEncodedBytes)
            {
                throw new InvalidDataException("影像檔案不可為空或超過 128 MiB。");
            }
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            return bytes;
        }
    }

    /// <summary>Single selected file, one admitted request. Construct a new instance for a new workpiece.</summary>
    internal sealed class FileImageSource : OfflineImageSource
    {
        private readonly string _path;

        internal FileImageSource(string path, string cameraId = "offline-file") : base(cameraId, 1)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            _path = Path.GetFullPath(path);
        }

        protected override string NextPath() => _path;
    }

    /// <summary>Non-recursive folder snapshot, ordinal filename order, finite replay without wraparound.</summary>
    internal sealed class FolderReplayImageSource : OfflineImageSource
    {
        private readonly string[] _paths;
        private          int      _next;

        internal FolderReplayImageSource(string folder, string cameraId = "offline-replay") : this(Snapshot(folder), cameraId)
        {
        }

        private FolderReplayImageSource(string[] paths, string cameraId) : base(cameraId, paths.Length)
        {
            _paths = paths;
            Paths  = Array.AsReadOnly(paths);
        }

        internal IReadOnlyList<string> Paths { get; }

        private static string[] Snapshot(string folder)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(folder);
            return Directory.EnumerateFiles(Path.GetFullPath(folder)).Where(IsReplayCandidate).OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).ThenBy(p => Path.GetFileName(p), StringComparer.Ordinal).ToArray();
        }

        // File extension only selects candidates. The native decoder decides actual codec support.
        private static bool IsReplayCandidate(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".bmp" or ".jpg" or ".jpeg" or ".pgm" or ".ppm" or ".pbm" or ".pnm" or ".tif" or ".tiff";

        protected override string NextPath() => _paths[_next++];
    }
}
