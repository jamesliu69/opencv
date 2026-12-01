using System.Text;

namespace VisionPro
{
    /// <summary>以記憶體內合成影像檢查幾何量測工程門檻；不代表實機量測精度。</summary>
    internal static class GeometryPrimitiveVerification
    {
        /// <summary>合成量測影像的像素寬度。</summary>
        private const           int      Width               = 256;
        /// <summary>合成量測影像的像素高度。</summary>
        private const           int      Height              = 256;
        /// <summary>合成離群值測試在影像中植入假邊緣的放射角度。</summary>
        private static readonly double[] FalseEdgeDirections = [20, 110, 205, 300];

        /// <summary>執行圓、直線、拒絕條件、16-bit 與離群值的合成影像驗證並輸出數值報告。</summary>
        internal static void Run(string root)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root);
            Directory.CreateDirectory(root);
            int    passed              = 0,          failed            = 0;
            double circleDiameterError = double.NaN, circleCenterError = double.NaN;
            double lineAngleError      = double.NaN, linePositionError = double.NaN;
            var    failures            = new List<string>();

            void Check(string name, Action action)
            {
                try
                {
                    action();
                    passed++;
                }
                catch(Exception error) when(error is not OutOfMemoryException)
                {
                    failed++;
                    failures.Add(name + ": " + error.Message);
                }
            }

            Check("8-bit 合成圓直徑與圓心", () =>
            {
                const double          centerX = 128.35, centerY = 126.8, radius = 34.6;
                using var             image   = CreateGray8((x, y) => CircleIntensity(x, y, centerX, centerY, radius, false, false));
                CircleEdgeMeasurement result  = NativeMeasurementTools.MeasureCircle(image, 128, 128, 8, 55, 360, EdgePolarity.Rising, 20, 180);
                Require(result.Passed && result.Fit is not null && result.DiameterPx is not null, "8-bit 合成圓未達最低有效點數。");
                circleDiameterError = Math.Abs(result.DiameterPx!.Value                    - 2 * radius);
                circleCenterError   = Math.Sqrt(Math.Pow(result.Fit!.CenterX - centerX, 2) + Math.Pow(result.Fit.CenterY - centerY, 2));
                Require(circleDiameterError < 0.2 && circleCenterError < 0.2, "8-bit 合成圓誤差超過 0.2 px。");
            });

            foreach(double targetAngle in new[] { 0.0, 30.0, 45.0, 80.0 })
            {
                double angle = targetAngle;

                Check(FormattableString.Invariant($"合成直線 {angle:F0} 度角度與位置"), () =>
                {
                    const double        centerX  = 128.3, centerY = 127.7;
                    using var           image    = CreateGray8((x, y) => LineIntensity(x, y, centerX, centerY, angle));
                    CaliperAxis         axis     = angle == 0 ? CaliperAxis.Vertical : CaliperAxis.Horizontal;
                    EdgePolarity        polarity = angle == 0 ? EdgePolarity.Rising : EdgePolarity.Falling;
                    LineEdgeMeasurement result   = NativeMeasurementTools.MeasureLine(image, new Roi(24, 24, 208, 208), axis, polarity, 20, 2, 40);
                    Require(result.Passed && result.Fit is not null && result.AngleDegrees is not null, "合成直線未達最低有效點數。");
                    double thisAngleError    = Math.Abs(result.AngleDegrees!.Value - angle);
                    double radians           = angle * Math.PI / 180;
                    double thisPositionError = Math.Abs(-Math.Sin(radians) * (result.Fit!.PointX - centerX) + Math.Cos(radians) * (result.Fit.PointY - centerY));
                    lineAngleError    = double.IsNaN(lineAngleError) ? thisAngleError : Math.Max(lineAngleError,          thisAngleError);
                    linePositionError = double.IsNaN(linePositionError) ? thisPositionError : Math.Max(linePositionError, thisPositionError);
                    Require(thisAngleError < 0.3 && thisPositionError < 0.2, "合成直線角度或位置誤差超過工程門檻。");
                });
            }

            Check("平坦影像無邊緣回 Passed=false", () =>
            {
                using var             image  = CreateGray8((_, _) => 100);
                CircleEdgeMeasurement result = NativeMeasurementTools.MeasureCircle(image, 128, 128, 8, 55, 180, EdgePolarity.Rising, 20, 30);
                Require(!result.Passed && result.ValidPointCount == 0 && result.Fit is null, "平坦影像產生了圓量測結果。");
            });

            Check("梯度不足回 Passed=false", () =>
            {
                using var             image  = CreateGray8((x, y) => CircleIntensity(x, y, 128.35, 126.8, 34.6, false, false));
                CircleEdgeMeasurement result = NativeMeasurementTools.MeasureCircle(image, 128, 128, 8, 55, 180, EdgePolarity.Rising, 255, 30);
                Require(!result.Passed && result.ValidPointCount == 0, "低於梯度門檻的邊緣仍通過。");
            });

            Check("minimumSamples 不足回 Passed=false", () =>
            {
                using var             image  = CreateGray8((x, y) => CircleIntensity(x, y, 128.35, 126.8, 34.6, false, false));
                CircleEdgeMeasurement result = NativeMeasurementTools.MeasureCircle(image, 128, 128, 8, 55, 180, EdgePolarity.Rising, 20, 181);
                Require(!result.Passed && result.Fit is null && result.ValidPointCount <= 180, "有效點數不足 minimumSamples 時仍擬合通過。");
            });

            Check("16-bit 灰階圓量測保留原始 DN", () =>
            {
                const double centerX = 127.65, centerY = 129.15, radius = 31.4;

                using var image = CreateGray16((x, y) =>
                {
                    double dx       = x   - centerX, dy = y - centerY;
                    double coverage = 0.5 + 0.5 * Math.Tanh((Math.Sqrt(dx * dx + dy * dy) - radius) / 0.7);
                    return 1000 + 50000 * coverage;
                });
                CircleEdgeMeasurement result = NativeMeasurementTools.MeasureCircle(image, 128, 128, 8, 55, 360, EdgePolarity.Rising, 1500, 180);
                Require(image.BitDepth == 16 && result.Passed && result.Fit is not null && Math.Abs(result.DiameterPx!.Value - 2 * radius) < 0.2 && Math.Sqrt(Math.Pow(result.Fit.CenterX - centerX, 2) + Math.Pow(result.Fit.CenterY - centerY, 2)) < 0.2, "16-bit 圓量測失真或未通過。");
            });

            Check("放射假邊緣離群點被拒絕", () =>
            {
                const double          centerX       = 128.35, centerY = 126.8, radius = 34.6;
                using var             image         = CreateGray8((x, y) => CircleIntensity(x, y, centerX, centerY, radius, true, true));
                CircleEdgeMeasurement result        = NativeMeasurementTools.MeasureCircle(image, 128, 128, 8, 55, 360, EdgePolarity.Falling, 20, 180);
                double                diameterError = result.DiameterPx is double diameter ? Math.Abs(diameter                   - 2 * radius) : double.NaN;
                double                centerError   = result.Fit is CircleFit fit ? Math.Sqrt(Math.Pow(fit.CenterX - centerX, 2) + Math.Pow(fit.CenterY - centerY, 2)) : double.NaN;
                Require(result.Passed && result.RejectedPointCount > 0 && result.Fit is not null && diameterError < 0.2 && centerError < 0.2, FormattableString.Invariant($"假邊緣未拒絕或拒絕後結果超標：rejected={result.RejectedPointCount}, diameter_err_px={diameterError:F6}, center_err_px={centerError:F6}。"));
            });

            Check("非法圓參數丟出例外", () =>
            {
                using var image = CreateGray8((_, _) => 100);
                ExpectFailure(() => NativeMeasurementTools.MeasureCircle(image, 128, 128, 8, 55, 3,   EdgePolarity.Rising, 20, 3),                               "非法 rayCount 被接受");
                ExpectFailure(() => NativeMeasurementTools.MeasureCircle(image, 10,  10,  8, 55, 180, EdgePolarity.Rising, 20, 3),                               "越界外圓被接受");
                ExpectFailure(() => NativeMeasurementTools.MeasureLine(image, new Roi(240, 240, 32, 32), CaliperAxis.Horizontal, EdgePolarity.Rising, 20, 1, 2), "越界線帶 ROI 被接受");
            });
            string report = FormattableString.Invariant($"GEOM circle_diameter_err_px={circleDiameterError:F6} circle_center_err_px={circleCenterError:F6} line_angle_err_deg={lineAngleError:F6} line_pos_err_px={linePositionError:F6} PASS={passed}; FAIL={failed}");

            if(failures.Count > 0)
            {
                report += Environment.NewLine + string.Join(Environment.NewLine, failures);
            }
            File.WriteAllText(Path.Combine(root, "geometry-primitive.txt"), report + Environment.NewLine, new UTF8Encoding(false));

            if(failed != 0)
            {
                throw new InvalidDataException("Geometry primitive verification failed:" + Environment.NewLine + string.Join(Environment.NewLine, failures));
            }
        }

        /// <summary>建立指定尺寸的記憶體內 Mono8 影像。</summary>
        private static VisionImage CreateGray8(Func<int, int, double> sample)
        {
            var pixels = new byte[Width * Height];

            for(int y = 0; y < Height; y++)
                for(int x = 0; x < Width; x++)
                    pixels[y * Width + x] = (byte)Math.Clamp(Math.Round(sample(x, y)), 0, 255);
            return NativeInspector.FromSamples(pixels, Width, Height, Width, PixelFormatKind.Mono8);
        }

        /// <summary>建立指定尺寸的記憶體內 little-endian Mono16 影像。</summary>
        private static VisionImage CreateGray16(Func<int, int, double> sample)
        {
            var pixels = new byte[Width * Height * 2];

            for(int y = 0; y < Height; y++)
                for(int x = 0; x < Width; x++)
                {
                    ushort value  = (ushort)Math.Clamp(Math.Round(sample(x, y)), 0, 65535);
                    int    offset = (y * Width + x) * 2;
                    pixels[offset]     = (byte)value;
                    pixels[offset + 1] = (byte)(value >> 8);
                }
            return NativeInspector.FromSamples(pixels, Width, Height, Width * 2, PixelFormatKind.Mono16);
        }

        /// <summary>產生平滑的圓形灰階邊緣，可選擇在指定角度區域加入內圈假邊緣。</summary>
        private static double CircleIntensity(int x, int y, double centerX, double centerY, double radius, bool brightInside, bool falseEdges)
        {
            double dx        = x - centerX, dy = y - centerY;
            double distance  = Math.Sqrt(dx * dx + dy * dy);
            double coverage  = 0.5 + 0.5 * Math.Tanh((distance - radius) / 0.7);
            double intensity = brightInside ? 220 - 200 * coverage : 20 + 200 * coverage;

            if(falseEdges)
            {
                double angle    = Math.Atan2(y - centerY, x - centerX);
                bool   inSector = false;

                foreach(double degrees in FalseEdgeDirections)
                {
                    double target     = degrees * Math.PI / 180;
                    double difference = Math.Atan2(Math.Sin(angle - target), Math.Cos(angle - target));

                    if(Math.Abs(difference) < 2.2 * Math.PI / 180)
                    {
                        inSector = true;
                        break;
                    }
                }

                if(inSector)
                {
                    double inner  = SmoothStep((distance - 14.0) / 0.7);
                    double outer  = 1 - SmoothStep((distance - 16.5) / 0.7);
                    double stripe = inner * outer;
                    intensity = intensity * (1 - stripe) + 20 * stripe;
                }
            }
            return intensity;
        }

        /// <summary>產生通過指定中心且方向角已知的平滑直線灰階邊緣。</summary>
        private static double LineIntensity(int x, int y, double centerX, double centerY, double angleDegrees)
        {
            double angle    = angleDegrees   * Math.PI / 180;
            double distance = -(x - centerX) * Math.Sin(angle) + (y - centerY) * Math.Cos(angle);
            return 20 + 200 * (0.5                             + 0.5           * Math.Tanh(distance / 0.7));
        }

        /// <summary>將輸入值限制在 0 到 1，並以三次平滑曲線連接端點。</summary>
        private static double SmoothStep(double value)
        {
            double t = Math.Clamp(value, 0, 1);
            return t * t * (3 - 2 * t);
        }

        /// <summary>驗證條件不成立時以量測驗證例外中止目前檢查。</summary>
        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException("Geometry primitive verification failed: " + message);
            }
        }

        /// <summary>要求指定的非法輸入呼叫因參數或原生驗證錯誤而失敗。</summary>
        private static void ExpectFailure(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception error) when(error is ArgumentException or InvalidDataException)
            {
                return;
            }
            throw new InvalidDataException("Geometry primitive verification unexpectedly accepted: " + message);
        }
    }
}
