namespace VisionPro
{
    internal static class PositionRules
    {
        internal static void Validate(InspectionTool tool)
        {
            if(tool.Position is not { } p)
            {
                return;
            }

            if(tool.Kind is not (ToolKind.TemplateLocation or ToolKind.FeatureLocation) || tool.Template?.EstablishFixture == true || !Valid(p.NominalX) || !Valid(p.NominalY) || !Valid(p.ToleranceX) || !Valid(p.ToleranceY))
            {
                throw new ArgumentException("中心位置允收僅適用獨立模板／特徵定位工具；不可同時建立 Fixture，座標及公差須為 0–16384 px。");
            }
        }

        private static bool Valid(double value) => double.IsFinite(value) && value >= 0 && value <= 16384;

        internal static ImageMeasurement Center(string axis, double value, double? nominal, double? tolerance)
        {
            if(!double.IsFinite(value))
            {
                throw new InvalidDataException("定位中心不是有限數值。");
            }
            var m = new ImageMeasurement("定位中心 " + axis, value, "px");

            if(nominal is not { } n || tolerance is not { } t)
            {
                return m;
            }
            return m with { Nominal = n, LowerLimit = n - t, UpperLimit = n + t, Result = value >= n - t && value <= n + t ? InspectionStatus.OK : InspectionStatus.NG };
        }

        internal static bool Append(InspectionTool tool, List<ImageMeasurement> measurements, double x, double y)
        {
            Validate(tool);
            var p  = tool.Position;
            var mx = Center("X", x, p?.NominalX, p?.ToleranceX);
            var my = Center("Y", y, p?.NominalY, p?.ToleranceY);
            measurements.Add(mx);
            measurements.Add(my);
            return mx.Result != InspectionStatus.NG && my.Result != InspectionStatus.NG;
        }
    }
}
