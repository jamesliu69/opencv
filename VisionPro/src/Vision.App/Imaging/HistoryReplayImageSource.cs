namespace VisionPro
{
    /// <summary>
    ///     A single-use, immutable in-memory snapshot of a historical source image.
    ///     The replay has its own acquisition identity, never opens a file or physical camera,
    ///     and reports the actual decoded native metadata rather than copying historical dimensions.
    /// </summary>
    internal sealed class HistoryReplayImageSource : IImageSource
    {
        private readonly EncodedImageCapture _capture;
        private          int                 _consumed;

        internal HistoryReplayImageSource(InspectionRecord original, byte[] encoded)
        {
            ArgumentNullException.ThrowIfNull(original);
            ArgumentNullException.ThrowIfNull(encoded);

            if(original.RequestId == Guid.Empty || encoded.Length is <= 0 or > RecipeRepository.MaxEncodedBytes)
            {
                throw new InvalidDataException("歷史影像識別或大小無效。");
            }
            OriginalRequestId = original.RequestId;
            Source            = "history-replay:" + OriginalRequestId.ToString("N");
            _capture          = new EncodedImageCapture(Source, (byte[])encoded.Clone());

            if(!string.Equals(_capture.SourceHash, original.SourceHash, StringComparison.Ordinal))
            {
                throw new InvalidDataException("歷史原圖 SHA-256 與原始檢測紀錄不符。");
            }
            OriginalFrame    = original.Frame;
            OriginalCameraId = original.CameraId;
        }

        internal Guid           OriginalRequestId { get; }
        internal string?        OriginalCameraId  { get; }
        internal FrameMetadata? OriginalFrame     { get; }
        internal string         Source            { get; }

        public string CameraId { get => "history-replay"; }

        public async Task<ImageFrame> AcquireAsync(ImageRequest request, CancellationToken token)
        {
            if(request.RequestId == Guid.Empty || request.TriggerId == Guid.Empty || request.RequestId == OriginalRequestId || request.TriggerId == OriginalRequestId || request.TriggerId == OriginalFrame?.TriggerId)
            {
                throw new ArgumentException("歷史重檢必須使用獨立的 Request ID 與 Trigger ID。");
            }
            token.ThrowIfCancellationRequested();

            if(Interlocked.Exchange(ref _consumed, 1) != 0)
            {
                throw new InvalidOperationException("歷史影像來源只能擷取一次。");
            }
            VisionImage? image = null;

            try
            {
                token.ThrowIfCancellationRequested();
                image = await Task.Run(_capture.Decode).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                FramePixelFormat format = (image.Channels, image.BitDepth) switch
                                          {
                                              (1, 8)  => FramePixelFormat.Mono8,
                                              (1, 16) => FramePixelFormat.Mono16,
                                              (3, 8)  => FramePixelFormat.Bgr24,
                                              (3, 16) => FramePixelFormat.Bgr48,
                                              var _   => throw new InvalidDataException("歷史原圖原生像素格式無效。"),
                                          };

                if(OriginalFrame is { } historical && (historical.PixelFormat != format || historical.Width != image.Width || historical.Height != image.Height || historical.Stride != image.Stride))
                {
                    throw new InvalidDataException("歷史原圖解碼結果與原始影格 metadata 不符。");
                }
                var metadata = new FrameMetadata(CameraId, Guid.NewGuid(), request.TriggerId, request.RequestId, DateTimeOffset.UtcNow, format, image.Width, image.Height, image.Stride);
                var frame    = new ImageFrame(metadata, _capture, image);
                token.ThrowIfCancellationRequested();
                image = null;
                return frame;
            }
            catch(OperationCanceledException error)
            {
                throw new ImageAcquisitionCanceledException(request, _capture, error, token);
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                if(token.IsCancellationRequested)
                {
                    throw new ImageAcquisitionCanceledException(request, _capture, new OperationCanceledException(token), token);
                }
                throw new ImageAcquisitionException(request, _capture, error);
            }
            finally
            {
                image?.Dispose();
            }
        }
    }
}
