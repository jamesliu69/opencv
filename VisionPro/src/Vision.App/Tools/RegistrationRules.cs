namespace VisionPro
{
    internal static class RegistrationRules
    {
        internal static void Validate(InspectionTool tool)
        {
            if(tool.Kind != ToolKind.Registration)
            {
                if(tool.Registration is not null)
                {
                    throw new ArgumentException("非配準工具不得包含配準設定。");
                }
                return;
            }
            var p = tool.Registration ?? throw new ArgumentException("缺少配準設定。");

            if(!Enum.IsDefined(p.Mode) || p.MaximumShiftPx is < 2 or > 64 || !InRange(p.MinimumCorrelation, .7, 1) || !InRange(p.MinimumPeakGap, .02, 1) || !InRange(p.MinimumPhaseResponse, .2, 1) || !InRange(p.AcceptedMaximumShift, 0, p.MaximumShiftPx) || tool.UseFixture || tool.Shapes is not null)
            {
                throw new ArgumentException("配準範圍、信心或允收設定無效；不得使用 Fixture 或幾何遮罩。");
            }

            if(tool.Region is { } r)
            {
                ValidateRegion(r, p);
            }
        }

        internal static void ValidateRegion(Roi r, RegistrationLimits p)
        {
            int minimum = 2 * (p.MaximumShiftPx + 2) + 24;

            if(r.Width < minimum || r.Height < minimum || r.Width > 2048 || r.Height > 2048 || (long)r.Width * r.Height > 1024 * 1024 || p.MaximumShiftPx > Math.Min(r.Width, r.Height) / 4)
            {
                throw new ArgumentException("配準 ROI 過小或超過 2048 px／1 MP；請調整搜尋位移與檢區。");
            }
        }

        private static bool InRange(double value, double minimum, double maximum) => double.IsFinite(value) && value >= minimum && value <= maximum;

        internal static NativeToolResult Execute(VisionImage candidate, VisionImage? reference, InspectionTool tool, bool render)
        {
            Validate(tool);

            if(reference is null)
            {
                throw new InvalidDataException("配準需要基準影像。");
            }
            var p   = tool.Registration!;
            var roi = tool.Region ?? new Roi(0, 0, reference.Width, reference.Height);
            ValidateRegion(roi, p);
            var found = NativeRegistration.Register(candidate, reference, roi, p.Mode, p.MaximumShiftPx, p.MinimumCorrelation, p.MinimumPeakGap, p.MinimumPhaseResponse);
            ImageMeasurement Offset(string name, double value) => new(name, value, "px") { Nominal = 0, LowerLimit = -p.AcceptedMaximumShift, UpperLimit = p.AcceptedMaximumShift, Result = Math.Abs(value) <= p.AcceptedMaximumShift ? InspectionStatus.OK : InspectionStatus.NG };
            ImageMeasurement x       = Offset("配準中心位移 X", found.CenterOffsetX), y = Offset("配準中心位移 Y", found.CenterOffsetY);
            bool             passed  = x.Result == InspectionStatus.OK && y.Result == InspectionStatus.OK;
            var              metrics = new[] { x, y, new("配準相關係數", found.Correlation, "ratio") { LowerLimit = p.MinimumCorrelation, Result = InspectionStatus.OK }, new("Phase response", found.PhaseResponse, "ratio") { LowerLimit = p.MinimumPhaseResponse, Result = InspectionStatus.OK }, new("配準峰值差", found.PeakGap, "ratio") { LowerLimit = p.MinimumPeakGap, Result = InspectionStatus.OK }, new("仿射 M00", found.M00, "ratio"), new("仿射 M01", found.M01, "ratio"), new("仿射 M02", found.M02, "px"), new("仿射 M10", found.M10, "ratio"), new("仿射 M11", found.M11, "ratio"), new("仿射 M12", found.M12, "px") };
            Bitmap?          overlay = null;

            if(render)
            {
                overlay = NativeInspector.Preview(candidate);

                try
                {
                    using Graphics graphics = Graphics.FromImage(overlay);
                    using Pen      original = new(Color.SkyBlue, 1);
                    using Pen      matched  = new(passed ? Color.LimeGreen : Color.Red, 2);
                    float          cx       = roi.X + (roi.Width - 1) / 2f, cy = roi.Y + (roi.Height - 1) / 2f;
                    float          dx       = (float)found.CenterOffsetX,   dy = (float)found.CenterOffsetY;
                    graphics.DrawEllipse(original, cx     - 3, cy      - 3, 6, 6);
                    graphics.DrawLine(matched, cx, cy, cx + dx, cy     + dy);
                    graphics.DrawEllipse(matched, cx + dx - 3, cy + dy - 3, 6, 6);
                }
                catch
                {
                    overlay.Dispose();
                    throw;
                }
            }
            return new NativeToolResult(passed, passed ? "配準有效且中心位移符合允收（不建立 Fixture）。" : "配準有效，但中心位移超出允收。", [], overlay) { Measurements = metrics };
        }
    }
}
