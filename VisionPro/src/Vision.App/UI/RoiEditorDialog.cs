using System.Globalization;

namespace VisionPro
{
    /// <summary>Fixed Designer UI. Geometry is edited independently of the original native pixels.</summary>
    internal sealed partial class RoiEditorDialog : Form
    {
        private readonly int              _imageWidth, _imageHeight;
        private readonly List<RoiShape>   _shapes = [];
        private readonly List<RoiShape[]> _undo   = [], _redo = [];
        private          bool             _loading,     _editorDirty;

        internal RoiEditorDialog(VisionImage image, Roi? region, IReadOnlyList<RoiShape>? shapes, PlanarCalibrationVersion? calibration = null, PlanarImagePlane plane = PlanarImagePlane.Raw, string? planeIdentity = null)
        {
            ArgumentNullException.ThrowIfNull(image);
            _imageWidth  = image.Width;
            _imageHeight = image.Height;
            InitializeComponent();
            _canvas.SetNativeImage(image, calibration: calibration, plane: plane, planeIdentity: planeIdentity);
            _kind.Items.AddRange(Enum.GetValues<RoiShapeKind>().Cast<object>().ToArray());
            _kind.FormattingEnabled = true;

            _kind.Format += (_, e) =>
            {
                if(e.ListItem is RoiShapeKind k)
                {
                    e.Value = DisplayKind(k);
                }
            };

            if(shapes is not null)
            {
                _shapes.AddRange(Clone(shapes));
            }
            else if(region is not null)
            {
                _shapes.Add(new RoiShape(RoiShapeKind.Rectangle, false, region.X + (region.Width - 1) / 2d, region.Y + (region.Height - 1) / 2d, region.Width, region.Height, 0));
            }
            else
            {
                _shapes.Add(new RoiShape(RoiShapeKind.Rectangle, false, (image.Width - 1) / 2d, (image.Height - 1) / 2d, image.Width, image.Height, 0));
            }

            _shapeGrid.SelectionChanged += (_, _) =>
            {
                if(!_loading)
                {
                    ReadSelection();
                }
            };

            _kind.SelectedIndexChanged += (_, _) =>
            {
                UpdateFields();
                MarkEditorDirty();
            };

            foreach(NumericUpDown input in new[] { _x, _y, _width, _height, _angle })
            {
                input.ValueChanged += (_, _) => MarkEditorDirty();
            }
            _exclude.CheckedChanged      += (_, _) => MarkEditorDirty();
            _vertices.CellValueChanged   += (_, _) => MarkEditorDirty();
            _vertices.UserDeletedRow     += (_, _) => MarkEditorDirty();
            _vertices.RowsAdded          += (_, _) => MarkEditorDirty();
            _canvas.RegionDrawn          += OnRegionDrawn;
            _canvas.MouseClick           += OnCanvasClick;
            _pickVertices.CheckedChanged += (_, _) => UpdateFields();
            _add.Click                   += (_, _) => Safe(() => AddShape());
            _apply.Click                 += (_, _) => Safe(() => ApplyShape());
            _copy.Click                  += (_, _) => Safe(() => CopySelected());
            _delete.Click                += (_, _) => Safe(() => DeleteSelected());
            _lock.Click                  += (_, _) => Safe(() => SetLocked(true));
            _unlock.Click                += (_, _) => Safe(() => SetLocked(false));
            _transform.Click             += (_, _) => Safe(() => TransformSelected());
            _undoButton.Click            += (_, _) => Safe(() => Restore(_undo, _redo));
            _redoButton.Click            += (_, _) => Safe(() => Restore(_redo, _undo));
            _fit.Click                   += (_, _) => _canvas.FitImage();
            _actual.Click                += (_, _) => _canvas.ActualSize();
            _ok.Click                    += (_, _) => Safe(Accept);
            RefreshShapes([0]);
        }

        internal RoiShape[]? Result { get; private set; }

        internal static string DisplayKind(RoiShapeKind kind) => kind switch
                                                                 {
                                                                     RoiShapeKind.Rectangle        => "矩形",
                                                                     RoiShapeKind.RotatedRectangle => "旋轉矩形",
                                                                     RoiShapeKind.Circle           => "圓形",
                                                                     RoiShapeKind.Ellipse          => "橢圓",
                                                                     RoiShapeKind.Polygon          => "多邊形",
                                                                     RoiShapeKind.Line             => "線段",
                                                                     RoiShapeKind.Point            => "單點",
                                                                     RoiShapeKind.Annulus          => "環形",
                                                                     var _                         => throw new ArgumentOutOfRangeException(nameof(kind)),
                                                                 };

        private static RoiShape[] Clone(IEnumerable<RoiShape> shapes) => shapes.Select(shape => shape with { Points = shape.Points?.ToArray() }).ToArray();

        private int[] Selected() => _shapeGrid.SelectedRows.Cast<DataGridViewRow>().Select(row => row.Index).Where(i => i >= 0 && i < _shapes.Count).Order().ToArray();

        private void Safe(Action action)
        {
            try
            {
                action();
            }
            catch(Exception error) when(error is ArgumentException or InvalidDataException or InvalidOperationException or OverflowException)
            {
                _status.ForeColor = Color.Firebrick;
                _status.Text      = error.Message;
            }
        }

        private void MarkEditorDirty()
        {
            if(_loading)
            {
                return;
            }
            _editorDirty      = true;
            _status.ForeColor = Color.DarkOrange;
            _status.Text      = "參數尚未套用；請按新增或套用。";
        }

        private void SetStatus(string message)
        {
            _status.ForeColor = Color.DarkSlateGray;
            _status.Text      = message;
        }

        private void RefreshShapes(int[] selection)
        {
            _loading = true;

            try
            {
                _shapeGrid.Rows.Clear();

                for(int i = 0; i < _shapes.Count; i++)
                {
                    RoiShape shape = _shapes[i];
                    int      row   = _shapeGrid.Rows.Add(i + 1, DisplayKind(shape.Kind), shape.Exclude ? "排除" : "包含", shape.Locked ? "鎖定" : "", shape.Points is { } points ? $"{points.Length} 點" : FormattableString.Invariant($"({shape.X:F2}, {shape.Y:F2})"));
                    _shapeGrid.Rows[row].DefaultCellStyle.ForeColor = shape.Exclude ? Color.Firebrick : Color.DarkSlateGray;
                }

                if(selection.Length > 0 && selection[0] < _shapes.Count)
                {
                    _shapeGrid.CurrentCell = _shapeGrid.Rows[selection[0]].Cells[0];
                }
                _shapeGrid.ClearSelection();

                foreach(int i in selection.Where(i => i >= 0 && i < _shapes.Count))
                {
                    _shapeGrid.Rows[i].Selected = true;
                }
                _canvas.InspectionRegion = null;
                _canvas.SetRoiShapes(_shapes);
            }
            finally
            {
                _loading = false;
            }
            ReadSelection();
        }

        private void ReadSelection()
        {
            int[] selected = Selected();
            _loading = true;

            try
            {
                RoiShape shape = selected.Length == 1 ? _shapes[selected[0]] : new RoiShape(RoiShapeKind.Rectangle, false, (_imageWidth - 1) / 2d, (_imageHeight - 1) / 2d, Math.Max(1, _imageWidth / 2d), Math.Max(1, _imageHeight / 2d), 0);
                _kind.SelectedItem = shape.Kind;
                _exclude.Checked   = shape.Exclude;
                _x.Value           = (decimal)shape.X;
                _y.Value           = (decimal)shape.Y;
                _width.Value       = (decimal)shape.Width;
                _height.Value      = (decimal)shape.Height;
                _angle.Value       = (decimal)shape.AngleDegrees;
                _vertices.Rows.Clear();

                foreach(RoiVertex point in shape.Points ?? [])
                {
                    _vertices.Rows.Add(point.X, point.Y);
                }
                _editorDirty = false;
            }
            finally
            {
                _loading = false;
            }
            UpdateFields();
            bool any = selected.Length > 0, unlocked = any && selected.All(i => !_shapes[i].Locked);
            _apply.Enabled      = selected.Length == 1 && unlocked;
            _copy.Enabled       = any                  && _shapes.Count + selected.Length <= NativeRoiMask.MaximumShapes;
            _delete.Enabled     = _transform.Enabled = unlocked;
            _lock.Enabled       = any && selected.Any(i => !_shapes[i].Locked);
            _unlock.Enabled     = any && selected.Any(i => _shapes[i].Locked);
            _add.Enabled        = _shapes.Count < NativeRoiMask.MaximumShapes;
            _undoButton.Enabled = _undo.Count   > 0;
            _redoButton.Enabled = _redo.Count   > 0;
            SetStatus($"共 {_shapes.Count} 個形狀，選取 {selected.Length} 個。青色包含、紅色排除；鎖定形狀需先解鎖。");
        }

        private void UpdateFields()
        {
            RoiShapeKind kind              = _kind.SelectedItem is RoiShapeKind value ? value : RoiShapeKind.Rectangle;
            bool         vertices          = kind is RoiShapeKind.Polygon or RoiShapeKind.Line;
            _x.Enabled        = _y.Enabled = !vertices;
            _width.Enabled    = kind is not (RoiShapeKind.Point or RoiShapeKind.Polygon);
            _height.Enabled   = kind is RoiShapeKind.Rectangle or RoiShapeKind.RotatedRectangle or RoiShapeKind.Ellipse or RoiShapeKind.Annulus;
            _angle.Enabled    = kind is RoiShapeKind.RotatedRectangle or RoiShapeKind.Ellipse;
            _vertices.Enabled = _pickVertices.Enabled = vertices;

            _widthLabel.Text = kind switch
                               {
                                   RoiShapeKind.Circle or RoiShapeKind.Annulus => "外徑 (px)",
                                   RoiShapeKind.Line                           => "線寬 (px)",
                                   var _                                       => "全寬 (px)",
                               };
            _heightLabel.Text  = kind              == RoiShapeKind.Annulus ? "內徑 (px)" : "全高 (px)";
            _canvas.EditRegion = !vertices && kind != RoiShapeKind.Point;

            _hint.Text = kind switch
                         {
                             RoiShapeKind.Polygon => "勾選取點後，依輪廓順序點擊影像，或直接編輯頂點表；至少 3 點。",
                             RoiShapeKind.Line    => "勾選取點後點擊兩端點；線寬含圓形端帽。",
                             RoiShapeKind.Point   => "點擊影像或輸入整數像素中心。",
                             RoiShapeKind.Annulus => "拖曳外框或輸入中心、外徑及內徑；內徑小於外徑。",
                             var _                => "左鍵拖曳建立外框；旋轉角度為逆時針正值。",
                         };
        }

        private void OnRegionDrawn(int roiIndex, Roi region)
        {
            _canvas.InspectionRegion = null;

            if(_kind.SelectedItem is not RoiShapeKind kind || kind is RoiShapeKind.Point or RoiShapeKind.Polygon or RoiShapeKind.Line)
            {
                return;
            }
            _x.Value = region.X + (region.Width  - 1) / 2m;
            _y.Value = region.Y + (region.Height - 1) / 2m;

            if(kind is RoiShapeKind.Circle or RoiShapeKind.Annulus)
            {
                _width.Value = Math.Min(region.Width, region.Height);

                if(kind == RoiShapeKind.Annulus)
                {
                    _height.Value = _width.Value / 2;
                }
            }
            else
            {
                _width.Value  = region.Width;
                _height.Value = region.Height;
            }
            _angle.Value = 0;
            MarkEditorDirty();
        }

        private void OnCanvasClick(object? sender, MouseEventArgs e)
        {
            if(e.Button != MouseButtons.Left || !_canvas.TryClientToImage(e.Location, out PointF point))
            {
                return;
            }

            if(_kind.SelectedItem is RoiShapeKind.Point)
            {
                _x.Value = Math.Clamp((int)Math.Floor(point.X + .5), 0, _imageWidth  - 1);
                _y.Value = Math.Clamp((int)Math.Floor(point.Y + .5), 0, _imageHeight - 1);
            }
            else if(_pickVertices.Checked && _kind.SelectedItem is RoiShapeKind kind && kind is RoiShapeKind.Polygon or RoiShapeKind.Line)
            {
                if(kind == RoiShapeKind.Line && _vertices.Rows.Cast<DataGridViewRow>().Count(r => !r.IsNewRow) >= 2)
                {
                    _vertices.Rows.Clear();
                }

                if(_vertices.Rows.Cast<DataGridViewRow>().Count(r => !r.IsNewRow) >= NativeRoiMask.MaximumVerticesPerShape)
                {
                    SetStatus("頂點數已達上限。");
                    return;
                }
                _vertices.Rows.Add(Math.Round(point.X, 4), Math.Round(point.Y, 4));
            }
            else
            {
                return;
            }
            MarkEditorDirty();
        }

        private RoiShape ReadEditor()
        {
            _vertices.EndEdit();
            RoiShapeKind kind     = (RoiShapeKind)_kind.SelectedItem!;
            bool         vertices = kind is RoiShapeKind.Line or RoiShapeKind.Polygon;
            RoiVertex[]? points   = vertices ? _vertices.Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow).Select(r => new RoiVertex(ReadCell(r.Cells[0]), ReadCell(r.Cells[1]))).ToArray() : null;
            return new RoiShape(kind, _exclude.Checked, vertices ? 0 : (double)_x.Value, vertices ? 0 : (double)_y.Value, kind is RoiShapeKind.Point or RoiShapeKind.Polygon ? 0 : (double)_width.Value, kind is RoiShapeKind.Rectangle or RoiShapeKind.RotatedRectangle or RoiShapeKind.Ellipse or RoiShapeKind.Annulus ? (double)_height.Value : 0, kind is RoiShapeKind.RotatedRectangle or RoiShapeKind.Ellipse ? (double)_angle.Value : 0, points);
        }

        private static double ReadCell(DataGridViewCell cell)
        {
            if(cell.Value is null || !double.TryParse(Convert.ToString(cell.Value, CultureInfo.CurrentCulture), NumberStyles.Float, CultureInfo.CurrentCulture, out double value) || !double.IsFinite(value))
            {
                throw new ArgumentException("頂點表必須填寫有效 X、Y 數值。");
            }
            return value;
        }

        private void AddShape()
        {
            RoiShape shape = ReadEditor();
            Commit([.. _shapes, shape], [_shapes.Count]);
        }

        private void ApplyShape()
        {
            int[] selected = Selected();

            if(selected.Length != 1 || _shapes[selected[0]].Locked)
            {
                throw new InvalidOperationException("請選擇一個未鎖定形狀。");
            }
            RoiShape[] next = Clone(_shapes);
            next[selected[0]] = ReadEditor();
            Commit(next, selected);
        }

        private void CopySelected()
        {
            int[] selected = Selected();

            if(selected.Length == 0)
            {
                return;
            }
            IEnumerable<RoiShape> copied = selected.Select(i => _shapes[i] with { Locked = false, Points = _shapes[i].Points?.ToArray() });
            Commit([.. _shapes, .. copied], Enumerable.Range(_shapes.Count, selected.Length).ToArray());
        }

        private void DeleteSelected()
        {
            int[] selected = Selected();

            if(selected.Any(i => _shapes[i].Locked))
            {
                throw new InvalidOperationException("鎖定形狀不可刪除。");
            }
            Commit(_shapes.Where((_, i) => !selected.Contains(i)).ToArray(), []);
        }

        private void SetLocked(bool locked)
        {
            int[]      selected = Selected();
            RoiShape[] next     = Clone(_shapes);

            foreach(int i in selected)
            {
                next[i] = next[i] with { Locked = locked };
            }
            Commit(next, selected);
        }

        private void TransformSelected()
        {
            int[] selected = Selected();

            if(selected.Length == 0 || selected.Any(i => _shapes[i].Locked))
            {
                throw new InvalidOperationException("請選擇未鎖定的形狀。");
            }
            RoiShape[] next = Clone(_shapes);

            foreach(int i in selected)
            {
                next[i] = Transform(next[i], (double)_moveX.Value, (double)_moveY.Value, (double)_scale.Value, (double)_rotate.Value);
            }
            Commit(next, selected);
        }

        /// <summary>Translation, uniform scale and CCW rotation about each selected shape's own center.</summary>
        internal static RoiShape Transform(RoiShape shape, double dx, double dy, double scale, double angle)
        {
            if(shape.Locked || !double.IsFinite(dx) || !double.IsFinite(dy) || !double.IsFinite(scale) || scale <= 0 || !double.IsFinite(angle))
            {
                throw new ArgumentException("鎖定形狀或無效幾何變換。");
            }

            if(shape.Points is { Length: > 0 } points)
            {
                double cx = points.Average(p => p.X), cy = points.Average(p => p.Y);
                double r  = angle * Math.PI / 180,    c  = Math.Cos(r), s = Math.Sin(r);
                return shape with { Width = shape.Width * scale, Points = points.Select(p => new RoiVertex(cx + dx + scale * (c * (p.X - cx) + s * (p.Y - cy)), cy + dy + scale * (-s * (p.X - cx) + c * (p.Y - cy)))).ToArray() };
            }
            RoiShapeKind kind = shape.Kind == RoiShapeKind.Rectangle && angle != 0 ? RoiShapeKind.RotatedRectangle : shape.Kind;
            return shape with { Kind = kind, X = shape.X + dx, Y = shape.Y + dy, Width = shape.Width * scale, Height = shape.Height * scale, AngleDegrees = kind is RoiShapeKind.RotatedRectangle or RoiShapeKind.Ellipse ? Math.IEEERemainder(shape.AngleDegrees + angle, 360) : 0 };
        }

        private void Validate(RoiShape[] shapes)
        {
            if(shapes.Length == 0)
            {
                return;
            }
            NativeRoiMask.ValidateShapes(shapes);
            using VisionImage mask = NativeRoiMask.Rasterize(_imageWidth, _imageHeight, shapes);
        }

        private static void Push(List<RoiShape[]> history, IEnumerable<RoiShape> state)
        {
            if(history.Count == 50)
            {
                history.RemoveAt(0);
            }
            history.Add(Clone(state));
        }

        private void Commit(RoiShape[] next, int[] selection)
        {
            Validate(next);
            Push(_undo, _shapes);
            _redo.Clear();
            _shapes.Clear();
            _shapes.AddRange(Clone(next));
            RefreshShapes(selection);
        }

        private void Restore(List<RoiShape[]> source, List<RoiShape[]> destination)
        {
            if(source.Count == 0)
            {
                return;
            }
            Push(destination, _shapes);
            _shapes.Clear();
            _shapes.AddRange(Clone(source[^1]));
            source.RemoveAt(source.Count - 1);
            RefreshShapes(_shapes.Count == 0 ? [] : [0]);
        }

        private void Accept()
        {
            if(_editorDirty)
            {
                throw new InvalidOperationException("仍有未套用的形狀參數；請先按新增、套用，或重新選取形狀。");
            }
            RoiShape[] snapshot = Clone(_shapes);
            Validate(snapshot);
            Result       = snapshot.Length == 0 ? null : snapshot;
            DialogResult = DialogResult.OK;
        }
    }
}
