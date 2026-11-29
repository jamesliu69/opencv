using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace VisionPro;

internal sealed class ImageCanvas : Control
{
    private Bitmap? _image;
    private Roi? _region;
    private float _scale = 1;
    private PointF _offset;
    private bool _fit = true;
    private Point? _panStart;
    private PointF _panOffset;
    private Point? _roiStart;
    private Roi? _dragRegion;

    public event Action<Roi>? RegionDrawn;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool EditRegion { get; set; }

    public ImageCanvas()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(27, 32, 40);
        ForeColor = Color.Gainsboro;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Roi? InspectionRegion
    {
        get => _region;
        set { _region = value; Invalidate(); }
    }

    public void SetImage(Bitmap? image)
    {
        if (ReferenceEquals(_image, image)) return;
        _image?.Dispose();
        _image = image;
        _dragRegion = null;
        _roiStart = null;
        FitImage();
    }

    public void FitImage()
    {
        _fit = true;
        Refit();
        Invalidate();
    }

    public void ActualSize()
    {
        if (_image is null) return;
        _fit = false;
        _scale = 1;
        _offset = new PointF((ClientSize.Width - _image.Width) / 2f,
            (ClientSize.Height - _image.Height) / 2f);
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_fit) Refit();
    }

    private void Refit()
    {
        if (_image is null || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        _scale = Math.Min((float)ClientSize.Width / _image.Width,
            (float)ClientSize.Height / _image.Height);
        _offset = new PointF((ClientSize.Width - _image.Width * _scale) / 2,
            (ClientSize.Height - _image.Height * _scale) / 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_image is null)
        {
            TextRenderer.DrawText(e.Graphics, "載入影像後開始操作", Font, ClientRectangle,
                ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        e.Graphics.InterpolationMode = _scale >= 1
            ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        e.Graphics.DrawImage(_image, new RectangleF(_offset.X, _offset.Y,
            _image.Width * _scale, _image.Height * _scale));
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Default;
        var region = _dragRegion ?? _region;
        if (region is { } r)
        {
            var rect = new RectangleF(_offset.X + r.X * _scale,
                _offset.Y + r.Y * _scale, r.Width * _scale, r.Height * _scale);
            using var brush = new SolidBrush(Color.FromArgb(35, 0, 220, 220));
            using var pen = new Pen(Color.Cyan, 2);
            e.Graphics.FillRectangle(brush, rect);
            e.Graphics.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
        }
    }

    private Point ImagePoint(Point p)
    {
        if (_image is null) return Point.Empty;
        return new Point(Math.Clamp((int)Math.Floor((p.X - _offset.X) / _scale), 0, _image.Width),
            Math.Clamp((int)Math.Floor((p.Y - _offset.Y) / _scale), 0, _image.Height));
    }

    private Roi MakeRegion(Point a, Point b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
        Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_image is null) return;
        Focus();
        if (e.Button == MouseButtons.Right || e.Button == MouseButtons.Middle)
        {
            _panStart = e.Location;
            _panOffset = _offset;
            _fit = false;
            Capture = true;
        }
        else if (e.Button == MouseButtons.Left && EditRegion && _panStart is null)
        {
            var bounds = new RectangleF(_offset.X, _offset.Y, _image.Width * _scale, _image.Height * _scale);
            if (!bounds.Contains(e.Location)) return;
            _roiStart = ImagePoint(e.Location);
            Capture = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_panStart is Point pan)
        {
            _offset = new PointF(_panOffset.X + e.X - pan.X, _panOffset.Y + e.Y - pan.Y);
            Invalidate();
        }
        else if (_roiStart is Point start)
        {
            _dragRegion = MakeRegion(start, ImagePoint(e.Location));
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_panStart is not null && (e.Button == MouseButtons.Right || e.Button == MouseButtons.Middle))
        {
            _panStart = null;
            Capture = false;
        }
        else if (_roiStart is Point start && e.Button == MouseButtons.Left)
        {
            var result = MakeRegion(start, ImagePoint(e.Location));
            _roiStart = null;
            _dragRegion = null;
            Capture = false;
            if (result.Width > 0 && result.Height > 0)
            {
                InspectionRegion = result;
                RegionDrawn?.Invoke(result);
            }
            Invalidate();
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        _panStart = null;
        _roiStart = null;
        _dragRegion = null;
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_image is null || _roiStart is not null || _panStart is not null) return;
        var oldScale = _scale;
        _scale = Math.Clamp(_scale * (e.Delta > 0 ? 1.25f : 0.8f),
            Math.Min(oldScale, 0.01f), Math.Max(oldScale, 32f));
        _offset = new PointF(e.X - (e.X - _offset.X) * _scale / oldScale,
            e.Y - (e.Y - _offset.Y) * _scale / oldScale);
        _fit = false;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _image?.Dispose(); _image = null; }
        base.Dispose(disposing);
    }
}
