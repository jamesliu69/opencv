using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace VisionPro
{
    /// <summary>Windows Media Foundation continuous-stream preview; not an industrial hardware-trigger adapter.</summary>
    internal sealed class MfCameraSession : ICameraSession
    {
        private const    uint           FirstVideoStream = 0xFFFFFFFC, AllStreams = 0xFFFFFFFE;
        private readonly MfReadCallback _callback        = new();
        private readonly string         _cameraId, _source;
        private          long?          _lastTimestamp;
        private          IntPtr         _mediaSource, _reader;
        private          bool           _started,     _disposed;

        private MfCameraSession(string cameraId, string source) => (_cameraId, _source) = (cameraId, source);

        public async Task<ImageFrame> CaptureAsync(ImageRequest request, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            while(true)
            {
                token.ThrowIfCancellationRequested();
                Task<MfReadCallback.Sample> pending      = _callback.Arm();
                using var                   registration = token.Register(() => _callback.Cancel(token));

                try
                {
                    using var apartment = new MfNative.Apartment();
                    MfNative.ReadSample(_reader, FirstVideoStream);
                }
                catch(Exception error)
                {
                    _callback.Fail(error);
                }
                using var sample = await pending.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                MfNative.Check(sample.Status);

                if((sample.Flags & 1) != 0)
                {
                    throw new InvalidDataException("Media Foundation 影像串流錯誤。");
                }

                if((sample.Flags & 2) != 0)
                {
                    throw new EndOfStreamException("影像串流已結束。");
                }

                if(sample.Pointer == IntPtr.Zero)
                {
                    continue;
                }

                // Never reuse a timestamp within a connected stream. The timestamp is MF stream time,
                // not a physical trigger timestamp, so the device is intentionally preview-only.
                if(_lastTimestamp.HasValue && sample.Timestamp <= _lastTimestamp.Value)
                {
                    throw new InvalidDataException("相機影像時間戳未前進，拒絕舊影格。");
                }
                _lastTimestamp = sample.Timestamp;
                using var com = new MfNative.Apartment();
                (int width, int height, int stride) = ReadFormat();
                byte[]              bmp     = MfNative.CopyRgb32AsBmp(sample.Pointer, width, height, stride);
                EncodedImageCapture capture = new(_source, bmp);
                VisionImage?        image   = null;

                try
                {
                    token.ThrowIfCancellationRequested();
                    image = capture.Decode();
                    token.ThrowIfCancellationRequested();

                    if(image.Width != width || image.Height != height || image.Channels != 3 || image.BitDepth != 8)
                    {
                        throw new InvalidDataException("Media Foundation 轉換影像格式不符。");
                    }
                    FrameMetadata metadata = new(_cameraId, Guid.NewGuid(), request.TriggerId, request.RequestId, sample.AcquiredUtc, FramePixelFormat.Bgr24, image.Width, image.Height, image.Stride);
                    ImageFrame    frame    = new(metadata, capture, image);
                    image = null;
                    return frame;
                }
                finally
                {
                    image?.Dispose();
                }
            }
        }

        public void Dispose()
        {
            if(_disposed)
            {
                return;
            }
            _disposed = true;
            _callback.Close();
            using MfNative.Apartment apartment = new();

            // Shut the device source down before releasing the reader; pending callbacks are
            // discarded by Close and do not publish images after cancellation.
            if(_mediaSource != IntPtr.Zero)
            {
                MfNative.ShutdownSource(_mediaSource);
            }
            MfNative.Release(_reader);
            MfNative.Release(_mediaSource);
            _reader = _mediaSource = IntPtr.Zero;

            if(_started)
            {
                _started = false;
                MfNative.Check(MfNative.MFShutdown());
            }
        }

        // Device activation is deliberately separate from discovery. Never invoked by offline verification.
        internal static MfCameraSession OpenDevice(string cameraId, string symbolicLink) => Open(cameraId, symbolicLink, device: true);

        // The same native reader, callback, buffer and encoder path can be exercised on a local video.
        internal static MfCameraSession OpenVideoFile(string cameraId, string path) => Open(cameraId, Path.GetFullPath(path), device: false);

        internal static WindowsCameraInfo[] Discover()
        {
            using MfNative.Apartment apartment = new();
            MfNative.Check(MfNative.MFStartup(MfNative.Version, 0));
            IntPtr attributes = IntPtr.Zero, devices = IntPtr.Zero;
            uint   count      = 0;

            try
            {
                attributes = MfNative.CreateAttributes();
                MfNative.SetGuid(attributes, MfNative.DeviceSourceType, MfNative.VideoCapture);
                MfNative.Check(MfNative.MFEnumDeviceSources(attributes, out devices, out count));

                if(count > 1024)
                {
                    throw new InvalidDataException("相機清單超過上限。");
                }
                List<WindowsCameraInfo> results = new();

                for(int i = 0; i < count; i++)
                {
                    IntPtr activation = Marshal.ReadIntPtr(devices, i * IntPtr.Size);
                    string name       = MfNative.GetString(activation, MfNative.FriendlyName);
                    string link       = MfNative.GetString(activation, MfNative.SymbolicLink);

                    if(!string.IsNullOrWhiteSpace(link))
                    {
                        results.Add(new WindowsCameraInfo(name, link));
                    }
                }
                return results.ToArray();
            }
            finally
            {
                if(devices != IntPtr.Zero)
                {
                    for(int i = 0; i < count; i++)
                    {
                        MfNative.Release(Marshal.ReadIntPtr(devices, i * IntPtr.Size));
                    }
                    Marshal.FreeCoTaskMem(devices);
                }
                MfNative.Release(attributes);
                MfNative.Check(MfNative.MFShutdown());
            }
        }

        private static MfCameraSession Open(string cameraId, string source, bool device)
        {
            MfCameraSession          session          = new(cameraId, device ? "windows-preview:" + source : source);
            using MfNative.Apartment apartment        = new();
            IntPtr                   sourceAttributes = IntPtr.Zero, readerAttributes = IntPtr.Zero, callbackPtr = IntPtr.Zero, type = IntPtr.Zero;

            try
            {
                MfNative.Check(MfNative.MFStartup(MfNative.Version, 0));
                session._started = true;
                readerAttributes = MfNative.CreateAttributes();
                callbackPtr      = Marshal.GetComInterfaceForObject(session._callback, typeof(IMfReadCallback));
                MfNative.SetUnknown(readerAttributes, MfNative.AsyncCallback, callbackPtr);
                MfNative.SetUInt32(readerAttributes, MfNative.EnableVideoProcessing, 1);

                if(device)
                {
                    sourceAttributes = MfNative.CreateAttributes();
                    MfNative.SetGuid(sourceAttributes, MfNative.DeviceSourceType, MfNative.VideoCapture);
                    MfNative.SetString(sourceAttributes, MfNative.SymbolicLink, source);
                    MfNative.Check(MfNative.MFCreateDeviceSource(sourceAttributes, out session._mediaSource));
                    MfNative.Check(MfNative.MFCreateSourceReaderFromMediaSource(session._mediaSource, readerAttributes, out session._reader));
                }
                else
                {
                    MfNative.Check(MfNative.MFCreateSourceReaderFromURL(source, readerAttributes, out session._reader));
                }
                MfNative.SelectStream(session._reader, AllStreams,       false);
                MfNative.SelectStream(session._reader, FirstVideoStream, true);
                MfNative.Check(MfNative.MFCreateMediaType(out type));
                MfNative.SetGuid(type, MfNative.MajorType, MfNative.Video);
                MfNative.SetGuid(type, MfNative.Subtype,   MfNative.Rgb32);
                MfNative.SetMediaType(session._reader, FirstVideoStream, type);
                _ = session.ReadFormat();
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
            finally
            {
                MfNative.Release(type);
                MfNative.Release(callbackPtr);
                MfNative.Release(readerAttributes);
                MfNative.Release(sourceAttributes);
            }
        }

        private (int Width, int Height, int Stride) ReadFormat()
        {
            IntPtr type = MfNative.GetMediaType(_reader, FirstVideoStream);

            try
            {
                if(MfNative.GetGuid(type, MfNative.Subtype) != MfNative.Rgb32)
                {
                    throw new InvalidDataException("相機未提供可用 RGB32 預覽格式。");
                }
                ulong size  = MfNative.GetUInt64(type, MfNative.FrameSize);
                int   width = checked((int)(size >> 32)), height = checked((int)(size & uint.MaxValue));

                if(width is <= 0 or > 16384 || height is <= 0 or > 16384 || (long)width * height > 40_000_000)
                {
                    throw new InvalidDataException("相機影像尺寸超過限制。");
                }
                int stride;

                if(!MfNative.TryGetStride(type, out stride))
                {
                    MfNative.Check(MfNative.MFGetStrideForBitmapInfoHeader(22, (uint)width, out stride));
                }

                if(Math.Abs((long)stride) < width * 4L)
                {
                    throw new InvalidDataException("相機影像列距無效。");
                }
                return (width, height, stride);
            }
            finally
            {
                MfNative.Release(type);
            }
        }
    }

    [ComVisible(true), Guid("deec8d99-fa1d-4d82-84c2-2c8969944867"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMfReadCallback
    {
        [PreserveSig]
        int OnReadSample(int status, uint streamIndex, uint flags, long timestamp, IntPtr sample);

        [PreserveSig]
        int OnFlush(uint streamIndex);

        [PreserveSig]
        int OnEvent(uint streamIndex, IntPtr mediaEvent);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    internal sealed class MfReadCallback : IMfReadCallback
    {
        private readonly object                        _gate = new();
        private          bool                          _closed;
        private          TaskCompletionSource<Sample>? _pending;

        public int OnReadSample(int status, uint streamIndex, uint flags, long timestamp, IntPtr sample)
        {
            lock(_gate)
            {
                TaskCompletionSource<Sample>? pending = _pending;
                _pending = null;

                if(pending is not null)
                {
                    if(sample != IntPtr.Zero)
                    {
                        Marshal.AddRef(sample);
                    }
                    pending.SetResult(new Sample(status, flags, timestamp, sample));
                }
            }
            return 0;
        }

        public int OnFlush(uint streamIndex)
        {
            Fail(new IOException("相機影格讀取被清除。"));
            return 0;
        }

        public int OnEvent(uint streamIndex, IntPtr mediaEvent) => 0;

        internal Task<Sample> Arm()
        {
            lock(_gate)
            {
                ObjectDisposedException.ThrowIf(_closed, this);

                if(_pending is not null)
                {
                    throw new InvalidOperationException("Media Foundation 已有等待中的影格。");
                }
                _pending = new TaskCompletionSource<Sample>(TaskCreationOptions.RunContinuationsAsynchronously);
                return _pending.Task;
            }
        }

        internal void Cancel(CancellationToken token)
        {
            lock(_gate)
            {
                _pending?.TrySetCanceled(token);
                _pending = null;
            }
        }

        internal void Fail(Exception error)
        {
            lock(_gate)
            {
                _pending?.TrySetException(error);
                _pending = null;
            }
        }

        internal void Close()
        {
            lock(_gate)
            {
                _closed = true;
                _pending?.TrySetException(new ObjectDisposedException(nameof(MfReadCallback)));
                _pending = null;
            }
        }

        internal sealed class Sample(int status, uint flags, long timestamp, IntPtr pointer) : IDisposable
        {
            private  IntPtr         _pointer = pointer;
            internal IntPtr         Pointer     { get => _pointer; }
            internal int            Status      { get => status; }
            internal uint           Flags       { get => flags; }
            internal long           Timestamp   { get => timestamp; }
            internal DateTimeOffset AcquiredUtc { get; } = DateTimeOffset.UtcNow;
            public   void           Dispose()   => MfNative.Release(Interlocked.Exchange(ref _pointer, IntPtr.Zero));
        }
    }

    /// <summary>Thin, x64 Windows SDK ABI binding. Slot numbers match mfobjects.h, mfidl.h and mfreadwrite.h.</summary>
    internal static unsafe class MfNative
    {
        internal const           uint Version               = 0x00020070;
        internal static readonly Guid DeviceSourceType      = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
        internal static readonly Guid VideoCapture          = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
        internal static readonly Guid SymbolicLink          = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");
        internal static readonly Guid FriendlyName          = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
        internal static readonly Guid AsyncCallback         = new("1e3dbeac-bb43-4c35-b507-cd644464c965");
        internal static readonly Guid EnableVideoProcessing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
        internal static readonly Guid MajorType             = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        internal static readonly Guid Subtype               = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        internal static readonly Guid Video                 = new("73646976-0000-0010-8000-00aa00389b71");
        internal static readonly Guid Rgb32                 = new("00000016-0000-0010-8000-00aa00389b71");
        internal static readonly Guid FrameSize             = new("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly  Guid DefaultStride         = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static readonly  Guid Buffer2D              = new("33ae5ea6-4316-436f-8ddd-d73d22f829ec");

        internal static void Check(int hr)
        {
            if(hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }
        }

        internal static void Release(IntPtr ptr)
        {
            if(ptr != IntPtr.Zero)
            {
                Marshal.Release(ptr);
            }
        }

        private static void* Slot(IntPtr p, int index) => (*(void***)p)[index];

        internal static IntPtr CreateAttributes()
        {
            Check(MFCreateAttributes(out IntPtr attributes, 4));
            return attributes;
        }

        internal static void SetGuid(IntPtr p, Guid key, Guid value) => Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(p, 24))(p, &key, &value));

        internal static void SetUInt32(IntPtr p, Guid key, uint value) => Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Slot(p, 21))(p, &key, value));

        internal static void SetString(IntPtr p, Guid key, string value)
        {
            fixed(char* chars = value)
            {
                Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, char*, int>)Slot(p, 25))(p, &key, chars));
            }
        }

        internal static void SetUnknown(IntPtr p, Guid key, IntPtr value) => Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr, int>)Slot(p, 27))(p, &key, value));

        internal static string GetString(IntPtr p, Guid key)
        {
            IntPtr result = IntPtr.Zero;
            uint   length;

            try
            {
                Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, uint*, int>)Slot(p, 13))(p, &key, &result, &length));

                if(length > 8192)
                {
                    throw new InvalidDataException("相機識別名稱過長。");
                }
                return Marshal.PtrToStringUni(result, checked((int)length)) ?? "";
            }
            finally
            {
                Marshal.FreeCoTaskMem(result);
            }
        }

        internal static Guid GetGuid(IntPtr p, Guid key)
        {
            Guid value;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(p, 10))(p, &key, &value));
            return value;
        }

        internal static ulong GetUInt64(IntPtr p, Guid key)
        {
            ulong value;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Slot(p, 8))(p, &key, &value));
            return value;
        }

        internal static bool TryGetStride(IntPtr p, out int stride)
        {
            Guid key = DefaultStride;
            uint value;
            int  hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Slot(p, 7))(p, &key, &value);
            stride = hr >= 0 ? unchecked((int)value) : 0;
            return hr >= 0;
        }

        internal static void SelectStream(IntPtr reader, uint stream, bool selected) => Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Slot(reader, 4))(reader, stream, selected ? 1 : 0));

        internal static void SetMediaType(IntPtr reader, uint stream, IntPtr type) => Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Slot(reader, 7))(reader, stream, IntPtr.Zero, type));

        internal static IntPtr GetMediaType(IntPtr reader, uint stream)
        {
            IntPtr type;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(reader, 6))(reader, stream, &type));
            return type;
        }

        internal static void ReadSample(IntPtr reader, uint stream) => Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr, IntPtr, IntPtr, IntPtr, int>)Slot(reader, 9))(reader, stream, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));

        internal static void ShutdownSource(IntPtr source) => _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(source, 12))(source);

        internal static byte[] CopyRgb32AsBmp(IntPtr sample, int width, int height, int defaultStride)
        {
            IntPtr buffer = IntPtr.Zero, twoD = IntPtr.Zero;

            try
            {
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(sample, 41))(sample, &buffer));
                Guid iid = Buffer2D;

                if(Marshal.QueryInterface(buffer, in iid, out twoD) >= 0)
                {
                    byte* scan0;
                    byte* start;
                    int   pitch;
                    uint  length;

                    // MF2DBuffer_LockFlags_Read = 1.
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, byte**, int*, byte**, uint*, int>)Slot(twoD, 10))(twoD, 1, &scan0, &pitch, &start, &length));

                    try
                    {
                        return EncodeBmp(start, length, scan0, pitch, width, height);
                    }
                    finally
                    {
                        Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(twoD, 4))(twoD));
                    }
                }
                byte* memory;
                uint  maxLength, currentLength;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &memory, &maxLength, &currentLength));

                try
                {
                    if(currentLength > maxLength)
                    {
                        throw new InvalidDataException("Media Foundation buffer 長度無效。");
                    }
                    long offset = defaultStride < 0 ? checked(-(long)defaultStride * (height - 1)) : 0;

                    if(offset > currentLength)
                    {
                        throw new InvalidDataException("Media Foundation buffer 列距無效。");
                    }
                    return EncodeBmp(memory, currentLength, memory + offset, defaultStride, width, height);
                }
                finally
                {
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(buffer, 4))(buffer));
                }
            }
            finally
            {
                Release(twoD);
                Release(buffer);
            }
        }

        // Encode the actual RGB32 B,G,R bytes as lossless top-down BGR24 BMP. Never reinterpret RGB32 as 16-bit.
        internal static byte[] EncodeBmp(byte* start, uint length, byte* scan0, int pitch, int width, int height)
        {
            if(start == null || scan0 == null || width is <= 0 or > 16384 || height is <= 0 or > 16384 || (long)width * height > 40_000_000 || Math.Abs((long)pitch) < width * 4L)
            {
                throw new InvalidDataException("相機 buffer geometry 無效。");
            }
            long first = scan0 - start, last = first + (long)pitch * (height - 1);

            if(Math.Min(first, last) < 0 || Math.Max(first, last) + width * 4L > length)
            {
                throw new InvalidDataException("相機 buffer 不完整。");
            }
            int row  = checked((width * 3 + 3) & ~3);
            int size = checked(54 + row * height);

            if(size > RecipeRepository.MaxEncodedBytes)
            {
                throw new InvalidDataException("相機影像超過儲存上限。");
            }
            byte[] bytes = new byte[size];
            bytes[0] = (byte)'B';
            bytes[1] = (byte)'M';
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(2),  size);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(10), 54);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(14), 40);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), width);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), -height);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(26), 1);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(28), 24);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(34), row * height);

            for(int y = 0; y < height; y++)
            {
                byte* line   = scan0 + (long)y * pitch;
                int   target = 54    + row     * y;

                for(int x = 0; x < width; x++)
                {
                    bytes[target++] = line[x * 4];
                    bytes[target++] = line[x * 4 + 1];
                    bytes[target++] = line[x * 4 + 2];
                }
            }
            return bytes;
        }

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoInitializeEx(IntPtr reserved, uint flags);

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern void CoUninitialize();

        [DllImport("mfplat.dll", ExactSpelling = true)]
        internal static extern int MFStartup(uint version, uint flags);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        internal static extern int MFShutdown();

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFCreateAttributes(out IntPtr attributes, uint capacity);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        internal static extern int MFCreateMediaType(out IntPtr type);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        internal static extern int MFGetStrideForBitmapInfoHeader(uint format, uint width, out int stride);

        [DllImport("mf.dll", ExactSpelling = true)]
        internal static extern int MFEnumDeviceSources(IntPtr attributes, out IntPtr devices, out uint count);

        [DllImport("mf.dll", ExactSpelling = true)]
        internal static extern int MFCreateDeviceSource(IntPtr attributes, out IntPtr source);

        [DllImport("mfreadwrite.dll", ExactSpelling = true)]
        internal static extern int MFCreateSourceReaderFromMediaSource(IntPtr source, IntPtr attributes, out IntPtr reader);

        [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        internal static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr reader);

        internal sealed class Apartment : IDisposable
        {
            internal Apartment() => Check(CoInitializeEx(IntPtr.Zero, 0));
            public void Dispose() => CoUninitialize();
        }
    }
}
