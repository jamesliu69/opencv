using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace VisionPro
{
    internal sealed record AiModelShape(string InputName, string OutputName, int Width, int Height, int Channels, int Classes)
    {
        internal AiTaskKind TaskKind       { get; init; } = AiTaskKind.Classification;
        internal int        OutputWidth    { get; init; }
        internal int        OutputHeight   { get; init; }
        internal int        CandidateCount { get; init; }
    }

    internal sealed record AiClassification(int ClassIndex, string Label, double Confidence, double ElapsedMs);

    /// <summary>CPU-only fixed NCHW float32 inference. No network, training or custom operators.</summary>
    internal static partial class AiClassifier
    {
        internal static AiModelShape Inspect(string path) => InspectModel(AiModelRepository.ReadModel(path));

        internal static AiModelShape InspectModel(byte[] bytes)
        {
            using var options = Options();
            using var session = new InferenceSession(bytes, options);
            return ReadShape(session);
        }

        internal static void ValidateModel(byte[] bytes, AiModelSettings settings)
        {
            using var options = Options();
            using var session = new InferenceSession(bytes, options);
            RequireShape(ReadShape(session), settings);
        }

        private static SessionOptions Options() => new() { ExecutionMode = ExecutionMode.ORT_SEQUENTIAL, IntraOpNumThreads = 1, InterOpNumThreads = 1 };

        private static AiModelShape ReadShape(InferenceSession session)
        {
            if(session.InputMetadata.Count != 1 || session.OutputMetadata.Count != 1)
            {
                throw new InvalidDataException("模型必須只有一個輸入與一個輸出。");
            }
            var   input       = session.InputMetadata.Single();
            var   output      = session.OutputMetadata.Single();
            int[] shape       = input.Value.Dimensions;
            int[] resultShape = output.Value.Dimensions;

            if(!input.Value.IsTensor || input.Value.ElementType != typeof(float) || shape.Length != 4 || shape[0] != 1 || shape[1] is not (1 or 3) || shape[2] is < 1 or > 2048 || shape[3] is < 1 or > 2048 || !output.Value.IsTensor || output.Value.ElementType != typeof(float))
            {
                throw new InvalidDataException("僅支援固定 [1,1|3,H,W] float32 輸入與 float32 tensor 輸出。");
            }
            AiModelShape Create(int classes) => new(input.Key, output.Key, shape[3], shape[2], shape[1], classes);

            if(resultShape.Length == 2 && resultShape[0] == 1 && resultShape[1] == 1)
            {
                return Create(0) with { TaskKind = AiTaskKind.AnomalyDetection };
            }

            if(resultShape.Length == 2 && resultShape[0] == 1 && resultShape[1] is >= 2 and <= 4096)
            {
                return Create(resultShape[1]);
            }

            if(resultShape.Length == 3 && resultShape[0] == 1 && resultShape[1] is >= 1 and <= 4096 && resultShape[2] == 6)
            {
                return Create(0) with { TaskKind = AiTaskKind.ObjectDetection, CandidateCount = resultShape[1] };
            }

            if(resultShape.Length == 4 && resultShape[0] == 1 && resultShape[1] is >= 2 and <= 4096 && resultShape[2] is >= 1 and <= 2048 && resultShape[3] is >= 1 and <= 2048 && (long)resultShape[1] * resultShape[2] * resultShape[3] <= 16_777_216)
            {
                return Create(resultShape[1]) with { TaskKind = AiTaskKind.SemanticSegmentation, OutputHeight = resultShape[2], OutputWidth = resultShape[3] };
            }
            throw new InvalidDataException("不支援的固定輸出：分類 [1,C]、偵測 [1,N,6]、語意分割 [1,C,H,W]、異常分數 [1,1]。");
        }

        private static void RequireShape(AiModelShape shape, AiModelSettings settings)
        {
            settings.Validate();

            if(shape.InputName != settings.InputName || shape.OutputName != settings.OutputName || shape.Width != settings.Width || shape.Height != settings.Height || shape.Channels != settings.Channels || shape.TaskKind != settings.TaskKind || (shape.TaskKind is AiTaskKind.Classification or AiTaskKind.SemanticSegmentation && shape.Classes != settings.Labels.Length))
            {
                throw new InvalidDataException("ONNX 實際 tensor metadata 與模型設定不符。");
            }
        }

        internal static AiClassification Predict(AiModelRepository repository, AiModelVersion model, VisionImage candidate, CancellationToken token, Roi? region = null)
        {
            token.ThrowIfCancellationRequested();

            if(candidate.BitDepth != 8)
            {
                throw new InvalidDataException("AI 分類目前僅支援 8-bit 影像，禁止隱含降位元。");
            }

            if(region is not null && !region.Fits(candidate.Width, candidate.Height))
            {
                throw new InvalidDataException("AI ROI 超出影像邊界。");
            }
            using Bitmap preview = NativeInspector.Preview(candidate);
            return Predict(repository, model, preview, token, region is null ? null : new Rectangle(region.X, region.Y, region.Width, region.Height));
        }

        internal static AiClassification Predict(AiModelRepository repository, AiModelVersion model, Bitmap candidate, CancellationToken token, Rectangle? region = null)
        {
            if(model.Settings.TaskKind != AiTaskKind.Classification)
            {
                throw new InvalidDataException("模型任務不是分類。");
            }
            var watch = Stopwatch.StartNew();
            (float[] scores, AiModelShape _) = RunTensor(repository, model, candidate, token, region);
            (int index, double confidence)   = Interpret(scores, model.Settings.OutputKind);
            return new AiClassification(index, model.Settings.Labels[index], confidence, watch.Elapsed.TotalMilliseconds);
        }

        private static (float[] Values, AiModelShape Shape) RunTensor(AiModelRepository repository, AiModelVersion model, Bitmap candidate, CancellationToken token, Rectangle? region)
        {
            token.ThrowIfCancellationRequested();
            byte[] bytes = repository.ReadVerifiedModel(model);
            token.ThrowIfCancellationRequested();
            using SessionOptions   options = Options();
            using InferenceSession session = new(bytes, options);
            AiModelShape           shape   = ReadShape(session);
            RequireShape(shape, model.Settings);
            DenseTensor<float> input = Prepare(candidate, model.Settings, region, token);
            token.ThrowIfCancellationRequested();
            using RunOptions                    run          = new();
            using CancellationTokenRegistration registration = token.Register(() => run.Terminate = true);
            float[]                             scores;

            try
            {
                using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results = session.Run([NamedOnnxValue.CreateFromTensor(model.Settings.InputName, input)], [model.Settings.OutputName], run);
                Tensor<float>                                                 tensor  = results.Single().AsTensor<float>();

                int[] expected = shape.TaskKind switch
                                 {
                                     AiTaskKind.Classification       => [1, shape.Classes],
                                     AiTaskKind.ObjectDetection      => [1, shape.CandidateCount, 6],
                                     AiTaskKind.SemanticSegmentation => [1, shape.Classes, shape.OutputHeight, shape.OutputWidth],
                                     AiTaskKind.AnomalyDetection     => [1, 1],
                                     var _                           => throw new InvalidDataException("未知 AI 任務。"),
                                 };

                if(!tensor.Dimensions.SequenceEqual(expected))
                {
                    throw new InvalidDataException("ONNX 實際輸出形狀不符。");
                }
                scores = tensor.ToArray();
            }
            catch(OnnxRuntimeException) when(token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
            token.ThrowIfCancellationRequested();
            return (scores, shape);
        }

        // Explicit nearest-neighbour resize, no automatic letterboxing or channel normalization.
        // RGB planes (or BT.601 grayscale), each value = DN * Scale + Offset.
        internal static DenseTensor<float> Prepare(Bitmap source, AiModelSettings settings, Rectangle? region, CancellationToken token)
        {
            settings.Validate();
            Rectangle bounds = new(0, 0, source.Width, source.Height);
            Rectangle crop   = region ?? bounds;

            if(crop.Width <= 0 || crop.Height <= 0 || !bounds.Contains(crop))
            {
                throw new InvalidDataException("AI ROI 超出影像邊界。");
            }
            using Bitmap       image  = source.Clone(crop, PixelFormat.Format24bppRgb);
            DenseTensor<float> tensor = new([1, settings.Channels, settings.Height, settings.Width]);
            int                plane  = checked(settings.Width * settings.Height);
            Span<float>        buffer = tensor.Buffer.Span;
            BitmapData         data   = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);

            try
            {
                byte[] row = new byte[checked(image.Width * 3)];

                for(int y = 0; y < settings.Height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    int sy = (int)((long)y * image.Height / settings.Height);
                    Marshal.Copy(IntPtr.Add(data.Scan0, checked(sy * data.Stride)), row, 0, row.Length);

                    for(int x = 0; x < settings.Width; x++)
                    {
                        int sx = (int)((long)x * image.Width / settings.Width) * 3;
                        int i  = y * settings.Width + x;

                        if(settings.Channels == 1)
                        {
                            buffer[i] = (0.299f * row[sx + 2] + 0.587f * row[sx + 1] + 0.114f * row[sx]) * settings.Scale + settings.Offset;
                        }
                        else
                        {
                            buffer[i]             = row[sx + 2] * settings.Scale + settings.Offset;
                            buffer[plane     + i] = row[sx + 1] * settings.Scale + settings.Offset;
                            buffer[2 * plane + i] = row[sx]     * settings.Scale + settings.Offset;
                        }
                    }
                }
            }
            finally
            {
                image.UnlockBits(data);
            }
            return tensor;
        }

        internal static (int Index, double Confidence) Interpret(float[] scores, AiOutputKind kind)
        {
            if(scores.Length < 2 || scores.Any(s => !float.IsFinite(s)))
            {
                throw new InvalidDataException("AI 分數含非有限值或分類數不足。");
            }
            int index = 0;

            for(int i = 1; i < scores.Length; i++)
            {
                if(scores[i] > scores[index])
                {
                    index = i;
                }
            }

            if(kind == AiOutputKind.Logits)
            {
                double max = scores[index];
                double sum = scores.Sum(s => Math.Exp(s - max));
                return (index, 1.0 / sum);
            }

            if(kind != AiOutputKind.Probabilities || scores.Any(s => s < 0 || s > 1) || Math.Abs(scores.Sum(s => (double)s) - 1) > 0.001)
            {
                throw new InvalidDataException("AI 機率輸出須為 [0,1] 且總和接近 1。");
            }
            return (index, scores[index]);
        }
    }
}
