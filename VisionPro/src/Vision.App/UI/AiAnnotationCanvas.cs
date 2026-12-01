using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace VisionPro
{
    internal sealed class AiAnnotationCanvas : Control
    {
        private AnnotationBox[] _boxes = [];
        private Bitmap?         _image, _mask;
        private int             _selected = -1;
        private Point?          _start, _end;

        public AiAnnotationCanvas()
        {
            DoubleBuffered = true;
            BackColor      = Color.FromArgb(27, 32, 40);
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool DrawingEnabled { get; set; }
        internal event Action<Roi>? BoxDrawn;

        internal void SetImage(Bitmap? image)
        {
            _image?.Dispose();
            _image = image;
            SetMask(null, 0, 0);
            SetBoxes([], -1);
            _start  = _end = null;
            Capture = false;
            Invalidate();
        }

        internal void SetBoxes(IEnumerable<AnnotationBox> boxes, int selected)
        {
            _boxes    = boxes.ToArray();
            _selected = selected;
            Invalidate();
        }

        internal static Color ClassColor(int cls)
        {
            uint hash = unchecked((uint)(cls + 1) * 2654435761u);
            return Color.FromArgb(100 + (int)((hash >> 16) & 127), 100 + (int)((hash >> 8) & 127), 100 + (int)(hash & 127));
        }

        internal void SetMask(AnnotationMask? mask, int width, int height)
        {
            _mask?.Dispose();
            _mask = null;

            if(mask is not null)
            {
                var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);

                try
                {
                    var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);

                    try
                    {
                        int[] row = new int[width];

                        for(int y = 0; y < height; y++)
                        {
                            for(int x = 0; x < width; x++)
                                row[x] = Color.FromArgb(115, ClassColor(mask.Classes[y * width + x])).ToArgb();
                            Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, width);
                        }
                    }
                    finally
                    {
                        bitmap.UnlockBits(data);
                    }
                    _mask = bitmap;
                }
                catch
                {
                    bitmap.Dispose();
                    throw;
                }
            }
            Invalidate();
        }

        private RectangleF ImageBounds()
        {
            if(_image is null || ClientSize.Width <= 0 || ClientSize.Height <= 0)
            {
                return RectangleF.Empty;
            }
            float scale = Math.Min((float)ClientSize.Width / _image.Width, (float)ClientSize.Height / _image.Height);
            float w     = _image.Width                   * scale, h = _image.Height   * scale;
            return new RectangleF((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
        }

        private Point ImagePoint(Point p)
        {
            RectangleF bounds = ImageBounds();
            return new Point(Math.Clamp((int)Math.Round((p.X - bounds.X) * _image!.Width / bounds.Width), 0, _image.Width), Math.Clamp((int)Math.Round((p.Y - bounds.Y) * _image.Height / bounds.Height), 0, _image.Height));
        }

        private RectangleF ScreenBox(Roi roi, RectangleF bounds) => new(bounds.X + roi.X * bounds.Width / _image!.Width, bounds.Y + roi.Y * bounds.Height / _image.Height, roi.Width * bounds.Width / _image.Width, roi.Height * bounds.Height / _image.Height);

        private static Roi MakeBox(Point a, Point b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            RectangleF bounds = ImageBounds();

            if(bounds.IsEmpty)
            {
                return;
            }
            e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode   = PixelOffsetMode.Half;
            e.Graphics.DrawImage(_image!, bounds);

            if(_mask is not null)
            {
                e.Graphics.DrawImage(_mask, bounds);
            }
            GraphicsState state = e.Graphics.Save();
            e.Graphics.SetClip(bounds);

            for(int i = 0; i < _boxes.Length; i++)
            {
                AnnotationBox box  = _boxes[i];
                RectangleF    rect = ScreenBox(box.Bounds, bounds);
                using Pen     pen  = new(i == _selected ? Color.Yellow : ClassColor(box.ClassIndex), i == _selected ? 3 : 2);
                e.Graphics.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
                string           label = $"#{i + 1} / {box.ClassIndex}";
                SizeF            size  = e.Graphics.MeasureString(label, Font);
                using SolidBrush bg    = new(Color.FromArgb(200, Color.Black));
                e.Graphics.FillRectangle(bg, rect.X, rect.Y, size.Width, size.Height);
                e.Graphics.DrawString(label, Font, Brushes.White, rect.Location);
            }

            if(_start is Point a && _end is Point b)
            {
                RectangleF rect = ScreenBox(MakeBox(a, b), bounds);
                using Pen  pen  = new(Color.White, 2) { DashStyle = DashStyle.Dash };
                e.Graphics.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
            }
            e.Graphics.Restore(state);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            if(!DrawingEnabled || e.Button != MouseButtons.Left || !ImageBounds().Contains(e.Location))
            {
                return;
            }
            _start  = _end = ImagePoint(e.Location);
            Capture = true;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if(_start is null)
            {
                return;
            }
            _end = ImagePoint(e.Location);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);

            if(_start is not Point a || e.Button != MouseButtons.Left)
            {
                return;
            }
            Roi box        = MakeBox(a, ImagePoint(e.Location));
            _start  = _end = null;
            Capture = false;
            Invalidate();

            if(DrawingEnabled && box.Width > 0 && box.Height > 0)
            {
                BoxDrawn?.Invoke(box);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);

            if(!Capture)
            {
                _start = _end = null;
                Invalidate();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                _image?.Dispose();
                _mask?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
