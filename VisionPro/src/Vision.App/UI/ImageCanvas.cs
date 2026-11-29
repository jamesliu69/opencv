using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace VisionPro;

/// <summary>顯示影像及多個 ROI，並以影像座標回報使用者繪製的 ROI 索引。</summary>
internal sealed class ImageCanvas : Control
{
    private Bitmap? _image;
    /// <summary>依影像座標保存畫布目前繪出的全部矩形 ROI。</summary>
    private Roi[] _regions = [];
    /// <summary>指定目前高亮顯示及下次拖曳要更新的 ROI 索引。</summary>
    private int _selectedRegionIndex;
    private float _scale = 1;
    private PointF _offset;
    private bool _fit = true;
    private Point? _panStart;
    private PointF _panOffset;
    private Point? _roiStart;
    private Roi? _dragRegion;
    /// <summary>保存滑鼠按下時要更新或新增的 ROI 索引。</summary>
    private int _drawRegionIndex;

    /// <summary>使用者完成拖曳時回報被編輯或新增的 ROI 索引及座標。</summary>
    public event Action<int, Roi>? RegionDrawn;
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
    /// <summary>相容單 ROI 編輯器使用的目前 ROI 屬性。</summary>
    internal Roi? InspectionRegion
    {
        get => _selectedRegionIndex < _regions.Length ? _regions[_selectedRegionIndex] : null;
        set
        {
            _regions = value is { } region ? [region] : [];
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
            if (_regions.Length != 0)
                _selectedRegionIndex = Math.Clamp(_selectedRegionIndex, 0, _regions.Length - 1);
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

    /// <summary>繪製影像、所有 ROI 與目前的拖曳預覽。</summary>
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
        for (int i = 0; i < _regions.Length; i++)
            DrawRegion(e.Graphics, _dragRegion is { } drag && i == _drawRegionIndex ? drag : _regions[i],
                i == _selectedRegionIndex);
        if (_dragRegion is { } pending && _drawRegionIndex == _regions.Length)
            DrawRegion(e.Graphics, pending, true);
    }

    /// <summary>依影像縮放與位移繪製 ROI，並以較亮線條標示目前選取項目。</summary>
    private void DrawRegion(Graphics graphics, Roi region, bool selected)
    {
        var rect = new RectangleF(_offset.X + region.X * _scale,
            _offset.Y + region.Y * _scale, region.Width * _scale, region.Height * _scale);
        using var brush = new SolidBrush(Color.FromArgb(30, selected ? 0 : 255, selected ? 220 : 190, selected ? 220 : 0));
        using var pen = new Pen(selected ? Color.Cyan : Color.Gold, selected ? 2 : 1);
        graphics.FillRectangle(brush, rect);
        graphics.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
    }

    private Point ImagePoint(Point p)
    {
        if (_image is null) return Point.Empty;
        return new Point(Math.Clamp((int)Math.Floor((p.X - _offset.X) / _scale), 0, _image.Width),
            Math.Clamp((int)Math.Floor((p.Y - _offset.Y) / _scale), 0, _image.Height));
    }

    private Roi MakeRegion(Point a, Point b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
        Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    /// <summary>記錄平移起點或目前 ROI 的繪製起點與索引。</summary>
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
            _drawRegionIndex = Math.Clamp(_selectedRegionIndex, 0, _regions.Length);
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

    /// <summary>結束平移或只更新選取 ROI，並以其索引回報完成的繪製。</summary>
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
                if (_drawRegionIndex == _regions.Length)
                    InspectionRegions = [.. _regions, result];
                else
                {
                    var updated = _regions.ToArray();
                    updated[_drawRegionIndex] = result;
                    InspectionRegions = updated;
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
