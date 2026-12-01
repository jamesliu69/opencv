namespace VisionPro
{
    /// <summary>Native 前處理參數契約；實際位元深度與 ROI 仍由原生程式嚴格驗證。</summary>
    internal static class PreprocessingRules
    {
        /// <summary>限制單一量測工具的前處理步數。</summary>
        internal const int MaximumSteps = 16;

        private static readonly int[]     Odd       = Enumerable.Range(1, 49).Select(i => i * 2 + 1).ToArray();
        private static readonly int[]     SmallOdd  = Odd.Where(i => i <= 31).ToArray();
        private static readonly int[]     Gradient  = [1, 3, 5, 7];
        private static readonly Parameter Inverse   = new("反相 (0=否, 1=是)", 0, 1, 0, 0);
        private static readonly Parameter Threshold = new("門檻 (原始 DN)", 0, 65535, 128);
        private static readonly Parameter AdaptiveC = new("C (原始 DN)", -65535, 65535, 5);
        private static readonly Parameter Sigma     = new("Sigma (px)", 0, 100, 0);

        internal static Definition Describe(PreprocessingKind kind) => kind switch
                                                                       {
                                                                           PreprocessingKind.Gray               => new Definition("灰階"),
                                                                           PreprocessingKind.Blue               => new Definition("藍色通道"),
                                                                           PreprocessingKind.Green              => new Definition("綠色通道"),
                                                                           PreprocessingKind.Red                => new Definition("紅色通道"),
                                                                           PreprocessingKind.BrightnessContrast => new Definition("亮度／對比",            new Parameter("增益",      0,     100,   1), new Parameter("偏移 DN", -65535, 65535, 0)),
                                                                           PreprocessingKind.Gamma              => new Definition("Gamma",            new Parameter("指數",      .001m, 100,   1)),
                                                                           PreprocessingKind.Normalize          => new Definition("正規化",              new Parameter("輸出下限 DN", 0,     65535, 0), new Parameter("輸出上限 DN", 0, 65535, 255)),
                                                                           PreprocessingKind.GaussianBlur       => new Definition("Gaussian 模糊",      Sigma,                                     Kernels: Odd),
                                                                           PreprocessingKind.MedianBlur         => new Definition("中值濾波",             Kernels: [3, 5]),
                                                                           PreprocessingKind.BilateralFilter    => new Definition("雙邊濾波",             new Parameter("Sigma color DN", .001m, 65535, 20), new Parameter("Sigma space px", .001m, 100, 3), SmallOdd),
                                                                           PreprocessingKind.Sharpen            => new Definition("銳化",               new Parameter("銳化強度",           0,     10,    1),  Kernels: Odd),
                                                                           PreprocessingKind.FixedThreshold     => new Definition("固定二值化",            Threshold,                                         Inverse),
                                                                           PreprocessingKind.Otsu               => new Definition("Otsu 自動二值化",       Second: Inverse),
                                                                           PreprocessingKind.AdaptiveMean       => new Definition("自適應平均二值化",         AdaptiveC, Inverse, Odd),
                                                                           PreprocessingKind.AdaptiveGaussian   => new Definition("自適應 Gaussian 二值化", AdaptiveC, Inverse, Odd),
                                                                           PreprocessingKind.Erode              => new Definition("侵蝕",               Kernels: Odd),
                                                                           PreprocessingKind.Dilate             => new Definition("膨脹",               Kernels: Odd),
                                                                           PreprocessingKind.Open               => new Definition("開運算",              Kernels: Odd),
                                                                           PreprocessingKind.Close              => new Definition("閉運算",              Kernels: Odd),
                                                                           PreprocessingKind.TopHat             => new Definition("Top Hat",          Kernels: Odd),
                                                                           PreprocessingKind.BlackHat           => new Definition("Black Hat",        Kernels: Odd),
                                                                           PreprocessingKind.Sobel              => new Definition("Sobel 梯度",         Kernels: Gradient),
                                                                           PreprocessingKind.Scharr             => new Definition("Scharr 梯度"),
                                                                           PreprocessingKind.Laplacian          => new Definition("Laplacian 梯度", Kernels: Gradient),
                                                                           PreprocessingKind.Canny              => new Definition("Canny 邊緣",     new Parameter("低門檻 (梯度 DN)", 0, 262140, 50), new Parameter("高門檻 (梯度 DN)", .001m, 262140, 150), [3]),
                                                                           PreprocessingKind.HsvHue             => new Definition("HSV H 色相 (BGR8→Mono8；2°/DN)"),
                                                                           PreprocessingKind.HsvSaturation      => new Definition("HSV S 飽和度 (BGR8→Mono8；0–255)"),
                                                                           PreprocessingKind.HsvValue           => new Definition("HSV V 明度 (BGR8→Mono8；0–255)"),
                                                                           PreprocessingKind.HlsHue             => new Definition("HLS H 色相 (BGR8→Mono8；2°/DN)"),
                                                                           PreprocessingKind.HlsLightness       => new Definition("HLS L 亮度 (BGR8→Mono8；0–255)"),
                                                                           PreprocessingKind.HlsSaturation      => new Definition("HLS S 飽和度 (BGR8→Mono8；0–255)"),
                                                                           PreprocessingKind.LabLightness       => new Definition("Lab L* (BGR8→Mono8；L*=DN×100/255)"),
                                                                           PreprocessingKind.LabA               => new Definition("Lab a* (BGR8→Mono8；a*=DN−128)"),
                                                                           PreprocessingKind.LabB               => new Definition("Lab b* (BGR8→Mono8；b*=DN−128)"),
                                                                           PreprocessingKind.LuvLightness       => new Definition("Luv L* (BGR8→Mono8；L*=DN×100/255)"),
                                                                           PreprocessingKind.LuvU               => new Definition("Luv u* (BGR8→Mono8；u*=DN×354/255−134)"),
                                                                           PreprocessingKind.LuvV               => new Definition("Luv v* (BGR8→Mono8；v*=DN×262/255−140)"),
                                                                           var _                                => throw new ArgumentOutOfRangeException(nameof(kind)),
                                                                       };

        internal static bool WholeImageOnly(PreprocessingKind kind) => NativePreprocessing.OutputsMono(kind);

        /// <summary>判斷啟用工具是否需要同時處理基準圖。</summary>
        internal static bool UsesGolden(InspectionTool tool) => tool.Preprocessing?.ApplyToGolden == true || tool.PreprocessingSteps?.Any(step => step.ApplyToGolden) == true;

        /// <summary>驗證獨立節點與工具自有前處理，維持兩者不同的影像作用範圍。</summary>
        internal static void Validate(InspectionTool tool, byte[]? golden, bool ready)
        {
            if(tool.Kind == ToolKind.Preprocess)
            {
                if(tool.PreprocessingSteps is not null || tool.Preprocessing is null)
                {
                    throw new ArgumentException("獨立前處理工具必須包含單一前處理設定。");
                }
                ValidateStep(tool.Preprocessing, tool.Region);
            }
            else
            {
                if(tool.Preprocessing is not null)
                {
                    throw new ArgumentException("前處理設定與工具類型不符。");
                }

                if(tool.PreprocessingSteps is { } steps)
                {
                    if(steps.Length is < 1 or > MaximumSteps)
                    {
                        throw new ArgumentException($"工具前處理須包含 1 至 {MaximumSteps} 步。");
                    }

                    foreach(PreprocessingSettings step in steps)
                    {
                        ValidateStep(step);
                    }
                }
            }

            if(ready && tool.Enabled && golden is null && UsesGolden(tool))
            {
                throw new ArgumentException($"工具「{tool.Name}」的前處理需要基準圖。");
            }
        }

        /// <summary>依運算定義檢查參數與核大小，並檢查是否允許局部 ROI。</summary>
        internal static void ValidateStep(PreprocessingSettings? p, Roi? region = null)
        {
            if(p is null || !Enum.IsDefined(p.Kind))
            {
                throw new ArgumentException("缺少有效的影像前處理設定。");
            }
            Definition d = Describe(p.Kind);
            static bool Valid(Parameter? parameter, double value) => double.IsFinite(value) && (parameter is null ? value == 0 : value >= (double)parameter.Minimum && value <= (double)parameter.Maximum && (parameter.Decimals != 0 || value == Math.Truncate(value)));

            if(!Valid(d.First, p.Parameter1) || !Valid(d.Second, p.Parameter2) || (d.Kernels is null ? p.Kernel != 0 : !d.Kernels.Contains(p.Kernel)) || (p.Kind is PreprocessingKind.Normalize or PreprocessingKind.Canny && p.Parameter1 >= p.Parameter2) || (WholeImageOnly(p.Kind) && region is not null))
            {
                throw new ArgumentException("前處理參數、核大小或 ROI 無效。");
            }
        }

        internal sealed record Parameter(string  Name, decimal    Minimum,      decimal    Maximum,       decimal Initial, int Decimals = 3);
        internal sealed record Definition(string Name, Parameter? First = null, Parameter? Second = null, int[]?  Kernels = null);
    }

    /// <summary>借用輸入影像，只持有自身產生的中間影像；原子交換與釋放避免半完成的流水線。</summary>
    internal sealed class InspectionImagePipeline(VisionImage candidate, VisionImage? reference) : IDisposable
    {
        private  VisionImage? _candidate, _reference;
        internal VisionImage  Candidate { get => _candidate ?? candidate; }
        internal VisionImage? Reference { get => _reference ?? reference; }

        public void Dispose()
        {
            _candidate?.Dispose();
            _reference?.Dispose();
        }

        /// <summary>依序處理工具輸入，只有指定預覽索引時才另外持有該步影像。</summary>
        internal VisionImage? ApplySequence(PreprocessingSettings[]? steps, int? previewIndex, Action checkBoundary)
        {
            if(steps is null)
            {
                return null;
            }
            VisionImage? selected = null;

            try
            {
                for(int index = 0; index < steps.Length; index++)
                {
                    checkBoundary();
                    Apply(steps[index], null, null);

                    if(index == previewIndex)
                    {
                        selected = NativePixelAccess.Retain(Candidate);
                    }
                }
                return selected;
            }
            catch
            {
                selected?.Dispose();
                throw;
            }
        }

        internal void Apply(PreprocessingSettings settings, Roi? candidateRegion, Roi? referenceRegion)
        {
            VisionImage? nextCandidate = null, nextReference = null;

            try
            {
                nextCandidate = Transform(Candidate, candidateRegion);

                if(settings.ApplyToGolden)
                {
                    nextReference = Transform(Reference ?? throw new InvalidDataException("前處理需要基準圖。"), referenceRegion);
                }
                _candidate?.Dispose();
                _candidate    = nextCandidate;
                nextCandidate = null;

                if(nextReference is not null)
                {
                    _reference?.Dispose();
                    _reference    = nextReference;
                    nextReference = null;
                }
            }
            finally
            {
                nextCandidate?.Dispose();
                nextReference?.Dispose();
            }
            VisionImage Transform(VisionImage image, Roi? roi) => NativePreprocessing.Apply(image, settings.Kind, roi, settings.Parameter1, settings.Parameter2, settings.Kernel);
        }
    }
}
