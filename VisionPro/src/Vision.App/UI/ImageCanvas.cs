using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace VisionPro
{
    /// <summary>顯示影像及多個 ROI，並以影像座標回報使用者繪製的 ROI 索引。</summary>
    internal sealed class ImageCanvas : Control
    {
        private DateTimeOffset?           _asOf;
        private PlanarCalibrationVersion? _calibration;
        private Point?                    _cursor;
        private Roi?                      _dragRegion;
        /// <summary>保存滑鼠按下時要更新或新增的 ROI 索引。</summary>
        private int                       _drawRegionIndex;
        private bool                      _fit = true;
        /// <summary>保存來源影像上的目前檢視位置標記。</summary>
        private Roi?                      _focusMarker;
        /// <summary>指定目前檢視位置是否代表不良判定。</summary>
        private bool                      _focusMarkerRejected;
        /// <summary>保存來源畫布上供局部檢視追焦的 ROI。</summary>
        private Roi?                      _focusRegion;
        /// <summary>保存目前局部檢視對應於來源影像的可見範圍。</summary>
        private RectangleF?               _focusViewport;
        private Bitmap?                   _image;
        private VisionImage?              _native;
        private PointF                    _offset;
        private Bitmap?                   _overlay;
        private PointF                    _panOffset;
        private Point?                    _panStart;
        private PlanarImagePlane          _plane;
        private string?                   _planeIdentity;
        private bool                      _processedSamples;
        /// <summary>依影像座標保存畫布目前繪出的全部矩形 ROI。</summary>
        private Roi[]                     _regions = [];
        /// <summary>以來源畫布的原始影像座標顯示局部檢視。</summary>
        private ImageCanvas?              _reviewSource;
        private RoiShape[]                _roiShapes = [];
        private Point?                    _roiStart;
        private float                     _scale = 1;
        /// <summary>指定目前高亮顯示及下次拖曳要更新的 ROI 索引。</summary>
        private int                       _selectedRegionIndex;
        private bool                      _showCrosshair = true;
        private bool                      _showMagnifier = true;

        public ImageCanvas()
        {
            DoubleBuffered = true;
            BackColor      = Color.FromArgb(27, 32, 40);
            ForeColor      = Color.Gainsboro;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
        }

        [DefaultValue(true)]
        public bool ShowCrosshair
        {
            get => _showCrosshair;
            set
            {
                _showCrosshair = value;
                Invalidate();
            }
        }

        [DefaultValue(true)]
        public bool ShowMagnifier
        {
            get => _showMagnifier;
            set
            {
                _showMagnifier = value;
                Invalidate();
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool EditRegion { get; set; }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]

        /// <summary>相容單 ROI 編輯器使用的目前 ROI 屬性。</summary>
        internal Roi? InspectionRegion
        {
            get => _selectedRegionIndex < _regions.Length ? _regions[_selectedRegionIndex] : null;
            set
            {
                _regions             = value is { } region ? [region] : [];
                _selectedRegionIndex = 0;
                Invalidate();
            }
        }

        /// <summary>設定畫布顯示的完整 ROI 清單，並保留目前仍有效的選取索引。</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal IReadOnlyList<Roi> InspectionRegions
        {
            get => _regions;
            set
            {
                _regions = value?.ToArray() ?? [];

                if(_regions.Length != 0)
                {
                    _selectedRegionIndex = Math.Clamp(_selectedRegionIndex, 0, _regions.Length - 1);
                }
                Invalidate();
            }
        }

        /// <summary>設定拖曳繪製及高亮顯示所使用的 ROI 索引。</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal int SelectedRegionIndex
        {
            get => _selectedRegionIndex;
            set
            {
                _selectedRegionIndex = Math.Max(0, _regions.Length == 0 ? value : Math.Min(value, _regions.Length - 1));
                Invalidate();
            }
        }

        /// <summary>取得目前來源影像尺寸，供來源與局部檢視按相同像素座標操作。</summary>
        internal Size DisplaySize { get => (_reviewSource?.DisplayImage ?? DisplayImage)?.Size ?? Size.Empty; }

        /// <summary>取得畫布實際繪出的原圖或組合疊圖。</summary>
        private Bitmap? DisplayImage { get => _overlay ?? _image; }

        /// <summary>使用者完成拖曳時回報被編輯或新增的 ROI 索引及座標。</summary>
        public event   Action<int, Roi>?    RegionDrawn;
        internal event Action<PixelProbe?>? PixelChanged;
        /// <summary>來源畫布影像或檢視標記變動時通知借用其影像的畫布重繪。</summary>
        internal event Action?              DisplayChanged;

        internal void SetRoiShapes(IReadOnlyList<RoiShape>? shapes)
        {
            if(shapes is null || shapes.Count == 0)
            {
                _roiShapes = [];
            }
            else
            {
                NativeRoiMask.ValidateShapes(shapes);
                _roiShapes = shapes.Select(s => s with { Points = s.Points?.ToArray() }).ToArray();
            }
            Invalidate();
        }

        public void SetImage(Bitmap? image)
        {
            if(image is not null && ReferenceEquals(_image, image) && _native is null)
            {
                return;
            }
            ReplaceImage(image, null, null, null, PlanarImagePlane.Raw, null, null, false);
            PixelChanged?.Invoke(null);
        }

        /// <summary>
        ///     Retains native samples independently; caller owns image and displayOverlay.
        ///     The optional composite overlay must have the same dimensions and coordinate plane.
        /// </summary>
        internal void SetNativeImage(VisionImage image, Bitmap? displayOverlay = null, PlanarCalibrationVersion? calibration = null, PlanarImagePlane plane = PlanarImagePlane.Raw, string? planeIdentity = null, DateTimeOffset? asOf = null, bool processedSamples = false)
        {
            ArgumentNullException.ThrowIfNull(image);

            if(!Enum.IsDefined(plane))
            {
                throw new ArgumentOutOfRangeException(nameof(plane));
            }

            if(displayOverlay is not null && (displayOverlay.Width != image.Width || displayOverlay.Height != image.Height))
            {
                throw new ArgumentException("Overlay 尺寸必須與影像平面完全相同。", nameof(displayOverlay));
            }
            VisionImage? retained = null;
            Bitmap?      preview  = null, overlay = null;

            try
            {
                retained = NativePixelAccess.Retain(image);
                preview  = NativeInspector.Preview(retained);
                overlay  = displayOverlay is null ? null : new Bitmap(displayOverlay);
                ReplaceImage(preview, retained, overlay, calibration, plane, planeIdentity, asOf, processedSamples);
                retained = null;
                preview  = null;
                overlay  = null;
            }
            finally
            {
                overlay?.Dispose();
                preview?.Dispose();
                retained?.Dispose();
            }
            PixelChanged?.Invoke(null);
        }

        private void ReplaceImage(Bitmap? image, VisionImage? native, Bitmap? overlay, PlanarCalibrationVersion? calibration, PlanarImagePlane plane, string? identity, DateTimeOffset? asOf, bool processedSamples)
        {
            if(!ReferenceEquals(_image, image))
            {
                _image?.Dispose();
            }
            _native?.Dispose();
            _overlay?.Dispose();
            _image               = image;
            _native              = native;
            _overlay             = overlay;
            _calibration         = calibration;
            _plane               = plane;
            _planeIdentity       = identity;
            _asOf                = asOf;
            _processedSamples    = processedSamples;
            _roiShapes           = [];
            _dragRegion          = null;
            _roiStart            = null;
            _panStart            = null;
            _cursor              = null;
            _focusMarker         = null;
            _focusMarkerRejected = false;
            Capture              = false;
            FitImage();
            DisplayChanged?.Invoke();
        }

        /// <summary>設定唯讀檢視所借用的來源畫布，並在來源更新時自動重繪。</summary>
        internal void SetReviewSource(ImageCanvas? source)
        {
            if(ReferenceEquals(source, this))
            {
                throw new ArgumentException("畫布不能借用自身作為來源。", nameof(source));
            }

            for(ImageCanvas? ancestor = source; ancestor is not null; ancestor = ancestor._reviewSource)
                if(ReferenceEquals(ancestor, this))
                {
                    throw new ArgumentException("唯讀檢視來源不能形成循環。", nameof(source));
                }

            if(_reviewSource is not null)
            {
                _reviewSource.DisplayChanged -= ReviewSourceChanged;
            }
            _reviewSource = source;

            if(_reviewSource is not null)
            {
                _reviewSource.DisplayChanged += ReviewSourceChanged;
            }
            _fit = true;
            Refit();
            Invalidate();
        }

        /// <summary>設定來源影像座標的檢視焦點，對越出原圖的有效 ROI 限定至影像範圍。</summary>
        internal bool SetFocusRegion(Roi? region)
        {
            if(region is null)
            {
                _focusRegion   = null;
                _focusViewport = null;
                _fit           = true;
                Refit();
                Invalidate();
                return true;
            }

            if(region.Width <= 0 || region.Height <= 0)
            {
                _focusRegion   = null;
                _focusViewport = null;
                Invalidate();
                return false;
            }
            _focusRegion = region;
            _fit         = true;
            bool valid = UpdateFocusViewport();
            Refit();
            Invalidate();
            return valid;
        }

        /// <summary>在來源及唯讀檢視上標示目前 ROI，並依判定選擇狀態顏色。</summary>
        internal void SetFocusMarker(Roi? region, bool rejected)
        {
            _focusMarker         = region is { Width: > 0, Height: > 0 } ? region : null;
            _focusMarkerRejected = _focusMarker is not null && rejected;
            Invalidate();
            DisplayChanged?.Invoke();
        }

        /// <summary>來源畫布更換影像或標記時重繪局部檢視。</summary>
        private void ReviewSourceChanged()
        {
            if(_reviewSource?.IsDisposed == true)
            {
                SetReviewSource(null);
            }
            else
            {
                Refit();
            }
            Invalidate();
        }

        /// <summary>依焦點 ROI 與檢視尺寸計算原影像座標中的等比例顯示範圍。</summary>
        private bool UpdateFocusViewport()
        {
            _focusViewport = null;
            Bitmap? source = _reviewSource?.DisplayImage;

            if(source is null || ClientSize.Width <= 0 || ClientSize.Height <= 0 || _focusRegion is not { } region || !TryClipRegion(region, source.Size, out RectangleF clipped))
            {
                return false;
            }
            double aspect = (double)ClientSize.Width / ClientSize.Height;
            double width  = Math.Min(source.Width,  clipped.Width  * 1.5);
            double height = Math.Min(source.Height, clipped.Height * 1.5);

            if(width / height > aspect)
            {
                height = Math.Min(source.Height, width / aspect);
            }
            else
            {
                width = Math.Min(source.Width, height * aspect);
            }
            double centerX = clipped.Left + clipped.Width  / 2d;
            double centerY = clipped.Top  + clipped.Height / 2d;
            double left    = Math.Clamp(centerX - width  / 2d, 0, source.Width  - width);
            double top     = Math.Clamp(centerY - height / 2d, 0, source.Height - height);
            _focusViewport = new RectangleF((float)left, (float)top, (float)width, (float)height);
            return true;
        }

        /// <summary>驗證 ROI 尺寸並裁限至來源影像邊界。</summary>
        private static bool TryClipRegion(Roi region, Size imageSize, out RectangleF clipped)
        {
            clipped = default(RectangleF);

            if(region.Width <= 0 || region.Height <= 0 || imageSize.Width <= 0 || imageSize.Height <= 0)
            {
                return false;
            }
            double left   = Math.Max(0, (double)region.X), top = Math.Max(0, (double)region.Y);
            double right  = Math.Min(imageSize.Width,  (double)region.X + region.Width);
            double bottom = Math.Min(imageSize.Height, (double)region.Y + region.Height);

            if(right <= left || bottom <= top)
            {
                return false;
            }
            clipped = new RectangleF((float)left, (float)top, (float)(right - left), (float)(bottom - top));
            return true;
        }

        public void FitImage()
        {
            _fit = true;
            Refit();
            Invalidate();
        }

        internal VisionImage? RetainNativeImage() => _native is null ? null : NativePixelAccess.Retain(_native);

        public void ActualSize()
        {
            if(_image is null)
            {
                return;
            }
            _fit    = false;
            _scale  = 1;
            _offset = new PointF((ClientSize.Width - _image.Width) / 2f, (ClientSize.Height - _image.Height) / 2f);
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);

            if(_fit)
            {
                Refit();
            }
        }

        private void Refit()
        {
            if(_reviewSource is not null)
            {
                if(!UpdateFocusViewport())
                {
                    return;
                }
                RectangleF view = _focusViewport!.Value;
                _scale  = Math.Min(ClientSize.Width / view.Width, ClientSize.Height / view.Height);
                _offset = new PointF((ClientSize.Width - view.Width * _scale) / 2 - view.X * _scale, (ClientSize.Height - view.Height * _scale) / 2 - view.Y * _scale);
                return;
            }

            if(_image is null || ClientSize.Width <= 0 || ClientSize.Height <= 0)
            {
                return;
            }
            _scale  = Math.Min((float)ClientSize.Width                      / _image.Width, (float)ClientSize.Height          / _image.Height);
            _offset = new PointF((ClientSize.Width - _image.Width * _scale) / 2, (ClientSize.Height - _image.Height * _scale) / 2);
        }

        /// <summary>繪製影像、所有 ROI 與目前的拖曳預覽。</summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Bitmap? image = _reviewSource is null ? DisplayImage : _focusRegion is not null ? _reviewSource.DisplayImage : null;

            if(image is null || (_reviewSource is not null && _focusViewport is null))
            {
                string hint = _reviewSource is null ? "載入影像後開始操作" : "選取檢測位置後顯示局部影像";
                TextRenderer.DrawText(e.Graphics, hint, Font, ClientRectangle, ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            e.Graphics.InterpolationMode = _scale >= 1 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
            e.Graphics.PixelOffsetMode   = PixelOffsetMode.Half;

            if(_reviewSource is not null && _focusViewport is RectangleF focus)
            {
                RectangleF destination = new(_offset.X + focus.X * _scale, _offset.Y + focus.Y * _scale, focus.Width * _scale, focus.Height * _scale);
                e.Graphics.DrawImage(image, destination, focus, GraphicsUnit.Pixel);
            }
            else
            {
                e.Graphics.DrawImage(image, new RectangleF(_offset.X, _offset.Y, image.Width * _scale, image.Height * _scale));
            }
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Default;

            for(int i = 0; i < _regions.Length; i++)
            {
                DrawRegion(e.Graphics, _dragRegion is { } drag && i == _drawRegionIndex ? drag : _regions[i], i == _selectedRegionIndex);
            }

            if(_dragRegion is { } pending && _drawRegionIndex == _regions.Length)
            {
                DrawRegion(e.Graphics, pending, true);
            }
            DrawRoiShapes(e.Graphics);

            if(_reviewSource is not null && _reviewSource._focusMarker is { } sourceMarker)
            {
                DrawFocusMarker(e.Graphics, sourceMarker, _reviewSource._focusMarkerRejected);
            }
            else if(_reviewSource is null && _focusMarker is { } marker)
            {
                DrawFocusMarker(e.Graphics, marker, _focusMarkerRejected);
            }

            if(_cursor is Point cursor && _panStart is null && _roiStart is null && TryProbe(cursor, out PixelProbe? probe))
            {
                DrawProbe(e.Graphics, cursor, probe!);
            }
        }

        /// <summary>依共用來源座標繪製判定位置標記。</summary>
        private void DrawFocusMarker(Graphics graphics, Roi region, bool rejected)
        {
            if(!TryClipRegion(region, DisplaySize, out RectangleF clipped))
            {
                return;
            }
            Color     color = rejected ? Color.FromArgb(255, 116, 110) : Color.FromArgb(102, 225, 204);
            using Pen pen   = new(color, 2);
            graphics.DrawRectangle(pen, _offset.X + clipped.X * _scale, _offset.Y + clipped.Y * _scale, clipped.Width * _scale, clipped.Height * _scale);
        }

        /// <summary>依影像縮放與位移繪製 ROI，並以較亮線條標示目前選取項目。</summary>
        private void DrawRegion(Graphics graphics, Roi region, bool selected)
        {
            RectangleF       rect  = new(_offset.X + region.X * _scale, _offset.Y + region.Y * _scale, region.Width * _scale, region.Height * _scale);
            using SolidBrush brush = new(Color.FromArgb(30, selected ? 0 : 255, selected ? 220 : 190, selected ? 220 : 0));
            using Pen        pen   = new(selected ? Color.Cyan : Color.Gold, selected ? 2 : 1);
            graphics.FillRectangle(brush, rect);
            graphics.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
        }

        private void DrawRoiShapes(Graphics graphics)
        {
            Size imageSize = DisplaySize;

            if(imageSize.IsEmpty || _roiShapes.Length == 0)
            {
                return;
            }
            GraphicsState state = graphics.Save();

            try
            {
                graphics.SetClip(new RectangleF(_offset.X, _offset.Y, imageSize.Width * _scale, imageSize.Height * _scale), CombineMode.Intersect);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                PointF Screen(double x, double y) => new(_offset.X + (float)(x + .5) * _scale, _offset.Y + (float)(y + .5) * _scale);

                // Positive angle in the model is CCW, while GDI+ rotates clockwise on a Y-down screen.
                foreach(RoiShape shape in _roiShapes.OrderBy(s => s.Exclude))
                {
                    Color              color   = shape.Exclude ? Color.OrangeRed : Color.Cyan;
                    using Pen          outline = new(color, 2) { DashStyle = shape.Exclude ? DashStyle.Dash : DashStyle.Solid };
                    using SolidBrush   fill    = new(Color.FromArgb(42, color));
                    using GraphicsPath path    = new(FillMode.Alternate);
                    PointF             center  = Screen(shape.X, shape.Y);
                    PointF             anchor  = center;
                    float              w       = (float)shape.Width * _scale, h = (float)shape.Height * _scale;
                    RectangleF Bounds(float width, float height) => new(center.X - width / 2, center.Y - height / 2, width, height);

                    switch(shape.Kind)
                    {
                        case RoiShapeKind.Rectangle:
                        case RoiShapeKind.RotatedRectangle:
                            path.AddRectangle(Bounds(w, h));
                            break;
                        case RoiShapeKind.Circle:
                            path.AddEllipse(Bounds(w, w));
                            break;
                        case RoiShapeKind.Ellipse:
                            path.AddEllipse(Bounds(w, h));
                            break;
                        case RoiShapeKind.Annulus:
                            path.AddEllipse(Bounds(w, w));
                            path.AddEllipse(Bounds(h, h));
                            break;
                        case RoiShapeKind.Polygon:
                            PointF[] vertices = shape.Points!.Select(p => Screen(p.X, p.Y)).ToArray();
                            path.AddPolygon(vertices);
                            anchor = vertices[0];
                            break;
                        case RoiShapeKind.Line:
                            PointF start = Screen(shape.Points![0].X, shape.Points[0].Y);
                            PointF end   = Screen(shape.Points[1].X,  shape.Points[1].Y);
                            anchor = start;

                            using(Pen stroke = new(Color.FromArgb(65, color), Math.Max(1, w)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            {
                                graphics.DrawLine(stroke, start, end);
                            }
                            graphics.DrawLine(outline, start, end);
                            break;
                        case RoiShapeKind.Point:
                            path.AddRectangle(Bounds(_scale, _scale));
                            graphics.DrawLine(outline, center.X - 5, center.Y, center.X + 5, center.Y);
                            graphics.DrawLine(outline, center.X,     center.Y           - 5, center.X, center.Y + 5);
                            break;
                    }

                    if(path.PointCount > 0)
                    {
                        if(shape.AngleDegrees != 0)
                        {
                            using Matrix transform = new();
                            transform.RotateAt(-(float)shape.AngleDegrees, center);
                            path.Transform(transform);
                        }
                        graphics.FillPath(fill, path);
                        graphics.DrawPath(outline, path);
                    }

                    if(shape.Locked)
                    {
                        TextRenderer.DrawText(graphics, "鎖定", Font, Point.Round(anchor), color, Color.FromArgb(25, 30, 36), TextFormatFlags.NoPadding);
                    }
                }
            }
            finally
            {
                graphics.Restore(state);
            }
        }

        /// <summary>Pixel-center convention: image (0,0) is the center of the first pixel.</summary>
        internal bool TryClientToImage(PointF client, out PointF image)
        {
            image = default(PointF);

            if(_image is null || _scale <= 0 || !float.IsFinite(client.X) || !float.IsFinite(client.Y))
            {
                return false;
            }
            double x = ((double)client.X - _offset.X) / _scale;
            double y = ((double)client.Y - _offset.Y) / _scale;

            if(x < 0 || y < 0 || x >= _image.Width || y >= _image.Height)
            {
                return false;
            }
            image = new PointF((float)(x - .5), (float)(y - .5));
            return true;
        }

        internal bool TryImageToClient(PointF image, out PointF client)
        {
            client = default(PointF);

            if(_image is null || !float.IsFinite(image.X) || !float.IsFinite(image.Y) || image.X < -.5f || image.Y < -.5f || image.X >= _image.Width - .5f || image.Y >= _image.Height - .5f)
            {
                return false;
            }
            client = new PointF(_offset.X + (image.X + .5f) * _scale, _offset.Y + (image.Y + .5f) * _scale);
            return true;
        }

        internal bool TryImageToWorld(PlanarPoint pixel, out PlanarPoint world, out string reason)
        {
            world = default(PlanarPoint);

            if(_native is null || _calibration is null || string.IsNullOrWhiteSpace(_planeIdentity))
            {
                reason = "未提供已驗證的平面校正與影像識別";
                return false;
            }

            try
            {
                _calibration.RequireApplicable(_native, _asOf ?? DateTimeOffset.UtcNow, _plane, _planeIdentity);

                if(!_calibration.Model.Contains(pixel))
                {
                    reason = "校正凸包外，禁止外插";
                    return false;
                }
                world  = _calibration.Map(pixel);
                reason = "";
                return true;
            }
            catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException or ArgumentException)
            {
                reason = ex.Message;
                return false;
            }
        }

        internal bool TryProbe(PointF client, out PixelProbe? probe)
        {
            probe = null;

            if(!TryClientToImage(client, out PointF image))
            {
                return false;
            }

            // Compute integer sample from the edge coordinate, not rounded PointF near the image boundary.
            int x = (int)Math.Floor(((double)client.X - _offset.X) / _scale);
            int y = (int)Math.Floor(((double)client.Y - _offset.Y) / _scale);

            if((uint)x >= (uint)_image!.Width || (uint)y >= (uint)_image.Height)
            {
                return false;
            }
            ImagePixelSample? sample = _native is null ? null : NativePixelAccess.Read(_native, x, y);
            bool              mapped = TryImageToWorld(new PlanarPoint(image.X, image.Y), out PlanarPoint world, out string reason);
            probe = new PixelProbe(new Point(x, y), image, sample, mapped ? world : null, reason, _plane);
            return true;
        }

        private void DrawProbe(Graphics graphics, Point cursor, PixelProbe probe)
        {
            if(_showCrosshair && TryImageToClient(probe.Pixel, out PointF center))
            {
                GraphicsState state = graphics.Save();
                graphics.SetClip(new RectangleF(_offset.X, _offset.Y, _image!.Width * _scale, _image.Height * _scale), CombineMode.Intersect);
                using Pen shadow = new(Color.Black, 3);
                using Pen cross  = new(Color.Yellow, 1);
                graphics.DrawLine(shadow, center.X - 13, center.Y, center.X + 13, center.Y);
                graphics.DrawLine(shadow, center.X,      center.Y           - 13, center.X, center.Y + 13);
                graphics.DrawLine(cross,  center.X                          - 13, center.Y, center.X + 13, center.Y);
                graphics.DrawLine(cross,  center.X,                               center.Y           - 13, center.X, center.Y + 13);
                graphics.Restore(state);
            }

            if(_showMagnifier && ClientSize.Width >= 160 && ClientSize.Height >= 160)
            {
                const int radius = 5, cell = 9;
                int       size   = (radius * 2 + 1) * cell;
                int       left   = cursor.X    + 18 + size <= ClientSize.Width ? cursor.X  + 18 : cursor.X - size - 18;
                int       top    = cursor.Y    + 18 + size <= ClientSize.Height ? cursor.Y + 18 : cursor.Y - size - 18;
                left = Math.Clamp(left, 0, ClientSize.Width                                - size);
                top  = Math.Clamp(top,  0, ClientSize.Height                               - size);
                Rectangle     source      = new(probe.Pixel.X - radius, probe.Pixel.Y - radius, radius * 2 + 1, radius * 2 + 1);
                Rectangle     valid       = Rectangle.Intersect(source, new Rectangle(Point.Empty, _image!.Size));
                Rectangle     destination = new(left + (valid.X - source.X) * cell, top + (valid.Y - source.Y) * cell, valid.Width * cell, valid.Height * cell);
                Rectangle     box         = new(left, top, size, size);
                GraphicsState state       = graphics.Save();
                graphics.FillRectangle(Brushes.Black, box);
                graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                graphics.PixelOffsetMode   = PixelOffsetMode.Half;
                graphics.DrawImage(_image, destination, valid, GraphicsUnit.Pixel);
                graphics.PixelOffsetMode = PixelOffsetMode.Default;
                graphics.DrawRectangle(Pens.White,  box);
                graphics.DrawRectangle(Pens.Yellow, left + radius * cell, top + radius * cell, cell - 1, cell - 1);
                graphics.Restore(state);
            }
            string samples = probe.Sample is { } sample ? sample.IsMono ? $"Mono{sample.BitDepth} DN {sample.MonoDn}" : $"RGB{sample.BitDepth} R {sample.Red} G {sample.Green} B {sample.Blue} | Y' {sample.BrightnessDn:F2} DN" : "僅顯示圖，原始 DN 不可用";

            if(probe.Sample is not null && probe.Plane == PlanarImagePlane.Undistorted)
            {
                samples = "校正後 " + samples;
            }

            if(probe.Sample is not null && _processedSamples)
            {
                samples = "前處理後 " + samples;
            }
            string    text     = $"px ({probe.Pixel.X}, {probe.Pixel.Y})  sub ({probe.Subpixel.X:F2}, {probe.Subpixel.Y:F2})\n{samples}\n" + (probe.World is { } mm ? $"world ({mm.X:F3}, {mm.Y:F3}) mm" + (probe.Plane == PlanarImagePlane.Raw ? "（配方宣告光學設定）" : "") : $"world — {probe.WorldReason}");
            Size      sizeText = TextRenderer.MeasureText(text, Font, new Size(Math.Max(1, ClientSize.Width - 8), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            Rectangle label    = new(4, Math.Max(0, ClientSize.Height - sizeText.Height - 8), Math.Min(ClientSize.Width - 4, sizeText.Width + 8), sizeText.Height + 8);

            if(label.Width <= 0)
            {
                return;
            }
            using SolidBrush background = new(Color.FromArgb(225, 12, 18, 25));
            graphics.FillRectangle(background, label);
            label.Inflate(-4, -4);
            TextRenderer.DrawText(graphics, text, Font, label, Color.White, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        }

        private Point ImagePoint(Point p)
        {
            if(_image is null)
            {
                return Point.Empty;
            }
            return new Point(Math.Clamp((int)Math.Floor((p.X - _offset.X) / _scale), 0, _image.Width), Math.Clamp((int)Math.Floor((p.Y - _offset.Y) / _scale), 0, _image.Height));
        }

        private Roi MakeRegion(Point a, Point b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

        /// <summary>記錄平移起點或目前 ROI 的繪製起點與索引。</summary>
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            if(_image is null)
            {
                return;
            }
            Focus();

            if(e.Button == MouseButtons.Right || e.Button == MouseButtons.Middle)
            {
                _panStart  = e.Location;
                _panOffset = _offset;
                _fit       = false;
                Capture    = true;
            }
            else if(e.Button == MouseButtons.Left && EditRegion && _panStart is null)
            {
                RectangleF bounds = new(_offset.X, _offset.Y, _image.Width * _scale, _image.Height * _scale);

                if(!bounds.Contains(e.Location))
                {
                    return;
                }
                _roiStart        = ImagePoint(e.Location);
                _drawRegionIndex = Math.Clamp(_selectedRegionIndex, 0, _regions.Length);
                Capture          = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if(_panStart is Point pan)
            {
                _offset = new PointF(_panOffset.X + e.X - pan.X, _panOffset.Y + e.Y - pan.Y);
                Invalidate();
            }
            else if(_roiStart is Point start)
            {
                _dragRegion = MakeRegion(start, ImagePoint(e.Location));
                Invalidate();
            }
            _cursor = e.Location;

            if(PixelChanged is { } changed)
            {
                changed(_panStart is null && _roiStart is null && TryProbe(e.Location, out PixelProbe? probe) ? probe : null);
            }
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _cursor = null;
            PixelChanged?.Invoke(null);
            Invalidate();
        }

        /// <summary>結束平移或只更新選取 ROI，並以其索引回報完成的繪製。</summary>
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);

            if(_panStart is not null && (e.Button == MouseButtons.Right || e.Button == MouseButtons.Middle))
            {
                _panStart = null;
                Capture   = false;
            }
            else if(_roiStart is Point start && e.Button == MouseButtons.Left)
            {
                Roi result = MakeRegion(start, ImagePoint(e.Location));
                _roiStart   = null;
                _dragRegion = null;
                Capture     = false;

                if(result.Width > 0 && result.Height > 0)
                {
                    if(_drawRegionIndex == _regions.Length)
                    {
                        InspectionRegions = [.. _regions, result];
                    }
                    else
                    {
                        Roi[] updated = _regions.ToArray();
                        updated[_drawRegionIndex] = result;
                        InspectionRegions         = updated;
                    }
                    SelectedRegionIndex = _drawRegionIndex;
                    RegionDrawn?.Invoke(_drawRegionIndex, result);
                }
                Invalidate();
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);

            if(Capture)
            {
                return;
            }
            _panStart   = null;
            _roiStart   = null;
            _dragRegion = null;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);

            if(_image is null || _roiStart is not null || _panStart is not null)
            {
                return;
            }
            float oldScale = _scale;
            _scale  = Math.Clamp(_scale * (e.Delta > 0 ? 1.25f : 0.8f), Math.Min(oldScale, 0.01f), Math.Max(oldScale, 32f));
            _offset = new PointF(e.X - (e.X - _offset.X) * _scale / oldScale, e.Y - (e.Y - _offset.Y) * _scale / oldScale);
            _fit    = false;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                _image?.Dispose();
                _image = null;
                _overlay?.Dispose();
                _overlay = null;
                _native?.Dispose();
                _native      = null;
                _calibration = null;
                PixelChanged = null;

                if(_reviewSource is not null)
                {
                    _reviewSource.DisplayChanged -= ReviewSourceChanged;
                }
                _reviewSource = null;
            }
            base.Dispose(disposing);

            if(disposing)
            {
                DisplayChanged?.Invoke();
                DisplayChanged = null;
            }
        }

        internal sealed record PixelProbe(Point Pixel, PointF Subpixel, ImagePixelSample? Sample, PlanarPoint? World, string WorldReason, PlanarImagePlane Plane);
    }
}
