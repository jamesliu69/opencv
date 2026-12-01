namespace VisionPro
{
    internal sealed record EdgePairSettings(Roi   SecondRegion, CaliperAxis FirstAxis,    EdgePolarity      FirstPolarity, CaliperAxis SecondAxis, EdgePolarity SecondPolarity, double MinimumGradient, int Samples);
    internal sealed record CompositeSettings(bool World,        double      MaximumRmsPx, EdgePairSettings? Edges);

    internal static class CompositeToolRules
    {
        internal static bool IsComposite(ToolKind kind) => kind is ToolKind.RingMeasurement or ToolKind.EdgePairMeasurement or ToolKind.ContourArea;

        internal static void Validate(InspectionTool tool, Recipe recipe, bool ready)
        {
            if(!IsComposite(tool.Kind))
            {
                if(tool.Composite is not null)
                {
                    throw new ArgumentException("複合量測設定與工具類型不符。");
                }
                return;
            }
            CompositeSettings? settings = tool.Composite;

            if(settings is null || tool.UseFixture || tool.Shapes is not null || (settings.World && ((tool.Kind == ToolKind.RingMeasurement) || (ready && tool.Enabled && recipe.PlanarCalibration is null))) || (tool.Kind == ToolKind.ContourArea ? settings.MaximumRmsPx != 0 : !double.IsFinite(settings.MaximumRmsPx) || settings.MaximumRmsPx is < .001 or > 16384))
            {
                throw new ArgumentException($"工具「{tool.Name}」的複合量測需要固定矩形檢區、有效 RMS 及適用平面校正（環形僅 px）。");
            }

            if(tool.Kind == ToolKind.EdgePairMeasurement)
            {
                if(settings.Edges is not { } e || !Enum.IsDefined(e.FirstAxis) || !Enum.IsDefined(e.SecondAxis) || !Enum.IsDefined(e.FirstPolarity) || !Enum.IsDefined(e.SecondPolarity) || !double.IsFinite(e.MinimumGradient) || e.MinimumGradient is <= 0 or > 65535 || e.Samples is < 3 or > 64 || !Valid(tool.Region, e.FirstAxis, e.Samples) || !Valid(e.SecondRegion, e.SecondAxis, e.Samples))
                {
                    throw new ArgumentException($"工具「{tool.Name}」需要兩個有效矩形檢區、掃描方向、極性、梯度與 3–64 組取樣。");
                }
            }
            else if(settings.Edges is not null)
            {
                throw new ArgumentException("雙邊緣設定與工具類型不符。");
            }
            static bool Valid(Roi? r, CaliperAxis axis, int samples) => r is not null && r.Fits(16384, 16384) && (axis == CaliperAxis.Horizontal ? (r.Width >= 4) && (r.Height >= samples) : (r.Height >= 4) && (r.Width >= samples));
        }

        internal static NativeToolResult Execute(VisionImage image, InspectionTool tool, bool render, PlanarCalibrationVersion? planar)
        {
            CompositeSettings      settings = tool.Composite ?? throw new InvalidDataException("缺少複合量測設定。");
            AdvancedLimits         limits   = tool.Advanced  ?? throw new InvalidDataException("缺少量測允收規格。");
            PlanarModel?           model    = settings.World ? planar?.Model ?? throw new InvalidDataException("缺少適用的平面校正。") : null;
            List<ImageMeasurement> values   = new();
            Action<Graphics, Pen>  draw;
            void Add(AdvancedMetric metric, double value) => values.Add(AdvancedToolRules.Measure(tool, metric, value));

            switch(tool.Kind)
            {
                case ToolKind.RingMeasurement:
                {
                    RingMeasurement ring = NativeCompositeMeasurements.MeasureRing(image, tool.Region, tool.Threshold, limits.Dark, tool.MinArea, settings.MaximumRmsPx);
                    Add(AdvancedMetric.OuterDiameter, ring.OuterDiameterPx);
                    Add(AdvancedMetric.InnerDiameter, ring.InnerDiameterPx);
                    Add(AdvancedMetric.CenterOffset,  ring.ConcentricityPx);
                    Add(AdvancedMetric.MinimumWall,   ring.MinimumWallPx);
                    Add(AdvancedMetric.MaximumWall,   ring.MaximumWallPx);
                    values.Add(new ImageMeasurement("外圓擬合 RMS", ring.Outer.RmsErrorPx, "px"));
                    values.Add(new ImageMeasurement("內圓擬合 RMS", ring.Inner.RmsErrorPx, "px"));

                    draw = (g, p) =>
                    {
                        foreach(CircleFit circle in new[] { ring.Outer, ring.Inner })
                        {
                            float x = (float)circle.CenterX, y = (float)circle.CenterY, radius = (float)circle.RadiusPx;
                            g.DrawEllipse(p, x - radius, y - radius, radius * 2, radius * 2);
                            g.DrawLine(p, x    - 3, y, x   + 3, y);
                            g.DrawLine(p, x,        y      - 3, x, y + 3);
                        }
                    };
                    break;
                }
                case ToolKind.EdgePairMeasurement:
                {
                    EdgePairSettings    e    = settings.Edges ?? throw new InvalidDataException("缺少雙邊緣設定。");
                    EdgePairMeasurement pair = NativeCompositeMeasurements.MeasureEdgePair(image, new EdgeLineSettings(tool.Region ?? throw new InvalidDataException("缺少第一檢區。"), e.FirstAxis, e.FirstPolarity, e.MinimumGradient, e.Samples, settings.MaximumRmsPx), new EdgeLineSettings(e.SecondRegion, e.SecondAxis, e.SecondPolarity, e.MinimumGradient, e.Samples, settings.MaximumRmsPx), model);
                    Add(AdvancedMetric.MinimumDistance,  pair.Geometry.MinimumDistance);
                    Add(AdvancedMetric.MidpointDistance, pair.Geometry.MidpointDistance);
                    Add(AdvancedMetric.Angle,            pair.Geometry.AngleDegrees);

                    if(pair.Geometry.SegmentIntersection is { } intersection)
                    {
                        Add(AdvancedMetric.IntersectionX, intersection.X);
                        Add(AdvancedMetric.IntersectionY, intersection.Y);
                    }
                    values.Add(new ImageMeasurement("第一邊緣擬合 RMS", pair.First.Fit.RmsErrorPx,  "px"));
                    values.Add(new ImageMeasurement("第二邊緣擬合 RMS", pair.Second.Fit.RmsErrorPx, "px"));

                    draw = (g, p) =>
                    {
                        foreach(EdgeLineMeasurement line in new[] { pair.First, pair.Second })
                        {
                            g.DrawLine(p, (float)line.Segment.Start.X, (float)line.Segment.Start.Y, (float)line.Segment.End.X, (float)line.Segment.End.Y);

                            foreach(PlanarPoint sample in line.Samples)
                            {
                                g.DrawEllipse(p, (float)sample.X - 1, (float)sample.Y - 1, 2, 2);
                            }
                        }
                    };
                    break;
                }
                case ToolKind.ContourArea:
                {
                    ContourAreaMeasurement contour = NativeCompositeMeasurements.MeasureContourArea(image, tool.Region, tool.Threshold, limits.Dark, tool.MinArea, model);
                    Add(AdvancedMetric.ContourArea, contour.Area);
                    Add(AdvancedMetric.OuterArea,   contour.OuterArea);
                    Add(AdvancedMetric.HoleArea,    contour.HoleArea);
                    Add(AdvancedMetric.Holes,       contour.HoleCount);

                    draw = (g, p) =>
                    {
                        foreach(PlanarPoint[] points in contour.Contours)
                        {
                            g.DrawPolygon(p, points.Select(q => new PointF((float)q.X, (float)q.Y)).ToArray());
                        }
                    };
                    break;
                }
                default:
                    throw new ArgumentException("未知複合量測工具。");
            }
            ImageMeasurement? selected = values.SingleOrDefault(m => m.Result is not null);

            // An absent intersection is not zero: reject instead of inventing a coordinate.
            bool    passed  = selected?.Result == InspectionStatus.OK;
            Bitmap? overlay = null;

            if(render)
            {
                overlay = NativeInspector.Preview(image);

                try
                {
                    using Graphics graphics = Graphics.FromImage(overlay);
                    using Pen      pen      = new(passed ? Color.LimeGreen : Color.Red, 2);
                    draw(graphics, pen);
                }
                catch
                {
                    overlay.Dispose();
                    throw;
                }
            }
            return new NativeToolResult(passed, selected is null ? "指定量測無有效唯一交點。" : passed ? "複合量測符合允收。" : "複合量測超出允收。", [], overlay) { Measurements = values.ToArray() };
        }
    }
}
