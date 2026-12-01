using Microsoft.VisualBasic.FileIO;
using System.Globalization;

namespace VisionPro
{
    /// <summary>Actual ABI 2 runtime, ordered replay, durable frame metadata and failure-path regression.</summary>
    internal static class FrameRuntimeVerification
    {
        internal static void Run(string root) => Task.Run(() => RunAsync(root)).GetAwaiter().GetResult();

        private static async Task RunAsync(string root)
        {
            string work   = Path.Combine(root, "frame-runtime-" + Guid.NewGuid().ToString("N"));
            string folder = Path.Combine(work, "frames");
            Directory.CreateDirectory(folder);
            string good         = Path.Combine(folder, "01-good.pgm");
            string bad          = Path.Combine(folder, "02-corrupt.png");
            string defect       = Path.Combine(folder, "03-defect.ppm");
            string sixteen      = Path.Combine(folder, "04-mono16.pgm");
            byte[] goodBytes    = [.. "P5\n4 2\n255\n"u8, 0, 0, 0, 0, 0, 0, 0, 0];
            byte[] badBytes     = [0x41, 0x42, 0x43];
            byte[] defectBytes  = [.. "P6\n2 2\n255\n"u8, 255, 255, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0];
            byte[] sixteenBytes = [.. "P5\n2 2\n65535\n"u8, 0x04, 0, 0x04, 1, 0x04, 2, 0x04, 3];
            File.WriteAllBytes(good,    goodBytes);
            File.WriteAllBytes(bad,     badBytes);
            File.WriteAllBytes(defect,  defectBytes);
            File.WriteAllBytes(sixteen, sixteenBytes);
            var    tool       = new InspectionTool(Guid.NewGuid(), "亮區", ToolKind.Bright, true, null, 128, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var    recipes    = new RecipeRepository(Path.Combine(work, "recipes"));
            var    recipe     = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "Frame",   "F",   [tool]),                           null);
            var    recipe16   = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "Frame16", "F16", [tool with { Threshold = 1025 }]), null);
            string resultRoot = Path.Combine(work, "results");
            var    repository = new ResultRepository(resultRoot);
            var    runtime    = new Runtime(repository);
            var    replay     = new FolderReplayImageSource(folder, "frame-replay");
            var    records    = new List<InspectionRecord>();
            var    frames     = new HashSet<Guid>();

            async Task<InspectionRecord> Execute(IImageSource source, string label, InspectionStatus expected, PublishedRecipe? selected = null, CancellationToken cancellation = default(CancellationToken), TimeSpan? timeout = null)
            {
                Guid                   request = Guid.NewGuid(), trigger = Guid.NewGuid();
                using InspectionOutput output  = await runtime.InspectAsync(selected ?? recipe, source, label, label, "FRAME", timeout ?? TimeSpan.FromSeconds(10), cancellation, render: false, requestId: request, triggerId: trigger);
                InspectionRecord       record  = output.Record;
                Require(record.Status == expected && record.RequestId == request && record.TriggerId == trigger && record.CameraId == source.CameraId && runtime.State == RuntimeState.Ready, $"{label}: runtime status or correlation mismatch ({record.Status})");
                Require(output.Overlay is null,                                                                                                                                               label + ": stale overlay");
                InspectionRecord stored = repository.Query(new ResultRepository.Filter(RequestId: request)).Single();
                Require(stored.Frame == record.Frame && stored.TriggerId == trigger && stored.CameraId == source.CameraId && stored.Source == record.Source && stored.SourceHash == record.SourceHash && stored.Status == expected, label + ": persisted correlation mismatch");

                if(record.Frame is { } frame)
                {
                    Require(frame.RequestId == request && frame.TriggerId == trigger && frame.CameraId == source.CameraId && frames.Add(frame.FrameId), label + ": stale or unrelated frame");
                }
                records.Add(record);
                return record;
            }

            void CheckFrame(InspectionRecord record, string path, byte[] original, FramePixelFormat format, int width, int height, int stride)
            {
                FrameMetadata frame = record.Frame ?? throw new InvalidOperationException("Missing successful frame");
                Require(record.Source == path && record.SourceHash == ResultFileCodec.Hash(original) && repository.ReadSource(record.RequestId)!.SequenceEqual(original) && frame.PixelFormat == format && frame.Width == width && frame.Height == height && frame.Stride == stride && frame.Timestamp.Offset == TimeSpan.Zero && frame.Timestamp >= record.Timestamp, "Frame metadata/source snapshot mismatch: " + path);
            }

            InspectionRecord first = await Execute(replay, "first", InspectionStatus.OK);
            CheckFrame(first, good, goodBytes, FramePixelFormat.Mono8, 4, 2, 4);
            InspectionRecord corrupt = await Execute(replay, "corrupt", InspectionStatus.ERROR);
            Require(corrupt.Frame is null && corrupt.Source == bad && corrupt.SourceHash == ResultFileCodec.Hash(badBytes) && repository.ReadSource(corrupt.RequestId)!.SequenceEqual(badBytes), "corrupt original lost or stale metadata");
            InspectionRecord third = await Execute(replay, "third", InspectionStatus.NG);
            CheckFrame(third, defect, defectBytes, FramePixelFormat.Bgr24, 2, 2, 6);
            InspectionRecord fourth = await Execute(replay, "fourth", InspectionStatus.NG, recipe16);
            CheckFrame(fourth, sixteen, sixteenBytes, FramePixelFormat.Mono16, 2, 2, 4);
            Require(fourth.Tools.Single().Findings.Single().Area == 2, "16-bit samples lost in runtime");
            InspectionRecord eof = await Execute(replay, "eof", InspectionStatus.ERROR);
            Require(eof.Frame is null && eof.SourceHash == "" && repository.ReadSource(eof.RequestId) is null, "EOF reused the last frame");
            using CancellationTokenSource preCanceled = new();
            preCanceled.Cancel();
            FileImageSource  unstarted = new(good, "pre-cancel");
            InspectionRecord stopped   = await Execute(unstarted, "pre-cancel", InspectionStatus.NOT_INSPECTED, cancellation: preCanceled.Token);
            Require(stopped.Frame is null && repository.ReadSource(stopped.RequestId) is null, "pre-cancel acquired data");
            InspectionRecord fresh = await Execute(unstarted, "after-cancel", InspectionStatus.OK);
            CheckFrame(fresh, good, goodBytes, FramePixelFormat.Mono8, 4, 2, 4);

            // Adapter cancellation after acquisition has captured the original bytes but before producing a valid frame.
            using CancellationTokenSource active         = new();
            CapturedCancellationSource    canceledSource = new(good, goodBytes);
            Task<InspectionRecord>        pending        = Execute(canceledSource, "captured-cancel", InspectionStatus.NOT_INSPECTED, cancellation: active.Token);
            await canceledSource.Admitted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            active.Cancel();
            InspectionRecord canceled = await pending;
            Require(canceled.Frame is null && canceled.Source == good && repository.ReadSource(canceled.RequestId)!.SequenceEqual(goodBytes), "cancellation lost captured bytes");
            CapturedCancellationSource deadlineSource = new(bad, badBytes);
            InspectionRecord           timeout        = await Execute(deadlineSource, "deadline", InspectionStatus.TIMEOUT, timeout: TimeSpan.FromSeconds(1));
            Require(timeout.Frame is null && timeout.Source == bad && repository.ReadSource(timeout.RequestId)!.SequenceEqual(badBytes), "deadline lost captured bytes");

            // A source that returns only after the deadline must not cause an OK or leave background inspection running.
            DelayedFrameSource delayed = new(good, goodBytes);
            InspectionRecord   late    = await Execute(delayed, "late-return", InspectionStatus.TIMEOUT, timeout: TimeSpan.FromMilliseconds(100));
            Require(delayed.Completed && late.Frame is not null && repository.ReadSource(late.RequestId)!.SequenceEqual(goodBytes), "late frame not awaited or captured bytes lost");

            foreach(string mismatch in new[] { "request", "trigger", "camera", "frame", "geometry", "format", "stride" })
            {
                InspectionRecord invalid = await Execute(new MismatchedFrameSource(good, goodBytes, mismatch), mismatch, InspectionStatus.ERROR);
                Require(invalid.Frame is null && invalid.SourceHash == "" && repository.ReadSource(invalid.RequestId) is null, mismatch + ": unrelated or invalid frame persisted");
            }
            repository.CheckHealth();
            string csv = Path.Combine(work, "frames.csv");
            repository.ExportCsv(csv);

            using(TextFieldParser parser = new(csv))
            {
                parser.SetDelimiters(",");
                string[] headers = parser.ReadFields()!;
                int Column(string name) => Array.IndexOf(headers, name);
                int count = 0;

                while(!parser.EndOfData)
                {
                    string[]         row    = parser.ReadFields()!;
                    InspectionRecord record = records.Single(r => r.RequestId.ToString("N") == row[Column("RequestId")]);
                    Require(row[Column("CameraId")] == record.CameraId && row[Column("TriggerId")] == record.TriggerId!.Value.ToString("N") && row[Column("FrameId")] == (record.Frame?.FrameId.ToString("N") ?? "") && row[Column("FrameTimestamp")] == (record.Frame?.Timestamp.ToString("O", CultureInfo.InvariantCulture) ?? "") && row[Column("PixelFormat")] == (record.Frame?.PixelFormat.ToString() ?? "") && row[Column("Width")] == (record.Frame?.Width.ToString(CultureInfo.InvariantCulture) ?? "") && row[Column("Height")] == (record.Frame?.Height.ToString(CultureInfo.InvariantCulture) ?? "") && row[Column("Stride")] == (record.Frame?.Stride.ToString(CultureInfo.InvariantCulture) ?? ""), "CSV lost or mixed frame metadata");
                    count++;
                }
                Require(count == records.Count, "CSV record count mismatch");
            }
            ResultRepository reopened = new(resultRoot);
            reopened.CheckHealth();
            Require(reopened.Count(new ResultRepository.Filter()).Total == records.Count,                                           "runtime persistence count mismatch");
            Require(reopened.AnalyzeQuality(new ResultRepository.Filter(RequestId: first.RequestId), TimeZoneInfo.Utc) is not null, "RequestId quality filter failed");

            foreach(InspectionRecord record in records)
            {
                InspectionRecord restored = reopened.Query(new ResultRepository.Filter(RequestId: record.RequestId)).Single();
                Require(restored.Frame == record.Frame && restored.TriggerId == record.TriggerId, "reopen lost metadata");
            }
            Console.WriteLine($"PASS FrameRuntimeVerification: {records.Count} persisted ABI2 replay/cancel/deadline/correlation records, XML/CSV and reopen");
        }

        private static ImageFrame CreateFrame(string camera, ImageRequest request, EncodedImageCapture capture)
        {
            VisionImage image = capture.Decode();
            return new ImageFrame(Metadata(camera, request, image), capture, image);
        }

        private static FrameMetadata Metadata(string camera, ImageRequest request, VisionImage image) => new(camera, Guid.NewGuid(), request.TriggerId, request.RequestId, DateTimeOffset.UtcNow, FramePixelFormat.Mono8, image.Width, image.Height, image.Stride);

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException("Frame runtime verification: " + message);
            }
        }

        private sealed class CapturedCancellationSource(string path, byte[] bytes) : IImageSource
        {
            internal TaskCompletionSource Admitted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public   string               CameraId { get => "captured-cancellation"; }

            public async Task<ImageFrame> AcquireAsync(ImageRequest request, CancellationToken token)
            {
                EncodedImageCapture capture = new(path, bytes);
                Admitted.TrySetResult();

                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                catch(OperationCanceledException error)
                {
                    throw new ImageAcquisitionCanceledException(request, capture, error, token);
                }
                throw new InvalidOperationException("Expected cancellation");
            }
        }

        private sealed class DelayedFrameSource(string path, byte[] bytes) : IImageSource
        {
            internal bool   Completed { get; private set; }
            public   string CameraId  { get => "late-frame"; }

            public async Task<ImageFrame> AcquireAsync(ImageRequest request, CancellationToken token)
            {
                // Deliberately model an acquisition adapter that cannot interrupt a native operation.
                EncodedImageCapture capture = new(path, bytes);
                await Task.Delay(300, CancellationToken.None);
                ImageFrame frame = CreateFrame(CameraId, request, capture);
                Completed = true;
                return frame;
            }
        }

        private sealed class MismatchedFrameSource(string path, byte[] bytes, string mismatch) : IImageSource
        {
            public string CameraId { get => "mismatch"; }

            public Task<ImageFrame> AcquireAsync(ImageRequest request, CancellationToken token)
            {
                EncodedImageCapture capture  = new(path, bytes);
                VisionImage         image    = capture.Decode();
                FrameMetadata       metadata = Metadata(CameraId, request, image);

                metadata = mismatch switch
                           {
                               "request"  => metadata with { RequestId = Guid.NewGuid() },
                               "trigger"  => metadata with { TriggerId = Guid.NewGuid() },
                               "camera"   => metadata with { CameraId = "other" },
                               "frame"    => metadata with { FrameId = Guid.Empty },
                               "geometry" => metadata with { Width = metadata.Width + 1 },
                               "format"   => metadata with { PixelFormat = FramePixelFormat.Mono16 },
                               "stride"   => metadata with { Stride = metadata.Stride + 1 },
                               var _      => throw new ArgumentOutOfRangeException(nameof(mismatch)),
                           };
                return Task.FromResult(new ImageFrame(metadata, capture, image));
            }
        }
    }
}
