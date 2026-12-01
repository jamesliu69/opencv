using System.Globalization;

namespace VisionPro
{
    internal enum EngineeringGeometryKind
    {
        Resize,
        Rotate,
        Flip,
        Crop,
        Affine,
        Perspective,
    }

    /// <summary>獨立工程影像工具，從原始影像產生衍生影像；無 Recipe/Runtime 或校正接線。</summary>
    internal sealed partial class ImageGeometryDialog : Form
    {
        private bool         _busy,   _initializing;
        private VisionImage? _source, _result;

        internal ImageGeometryDialog(VisionImage? image = null)
        {
            InitializeComponent();
            _initializing = true;

            try
            {
                _operation.Items.AddRange("Resize 縮放", "Rotate 旋轉", "Flip 翻轉", "Crop 裁切", "Affine 仿射", "Perspective 透視");
                _interpolation.Items.AddRange("Nearest 最近鄰", "Linear 雙線性");
                _flip.Items.AddRange("水平（左右）", "垂直（上下）", "水平及垂直");
                _operation.SelectedIndex            =  0;
                _interpolation.SelectedIndex        =  1;
                _flip.SelectedIndex                 =  0;
                _select.Click                       += (_,       _) => SelectSource();
                _apply.Click                        += async (_, _) => await ApplyAsync();
                _save.Click                         += async (_, _) => await SaveAsync();
                _close.Click                        += (_,       _) => Close();
                _operation.SelectedIndexChanged     += (_,       _) => ConfigureOperation();
                _interpolation.SelectedIndexChanged += (_,       _) => InvalidateResult();
                _flip.SelectedIndexChanged          += (_,       _) => InvalidateResult();
                _width.ValueChanged                 += (_,       _) => InvalidateResult();
                _height.ValueChanged                += (_,       _) => InvalidateResult();
                _x.ValueChanged                     += (_,       _) => InvalidateResult();
                _y.ValueChanged                     += (_,       _) => InvalidateResult();
                _angle.ValueChanged                 += (_,       _) => InvalidateResult();
                _matrix.TextChanged                 += (_,       _) => InvalidateResult();

                FormClosing += (_, e) =>
                {
                    if(_busy)
                    {
                        e.Cancel     = true;
                        _status.Text = "原生影像處理或保存中，完成後即可關閉。";
                    }
                };

                if(image is not null)
                {
                    AdoptSource(NativePixelAccess.Retain(image), "呼叫端提供的原始影像");
                }
            }
            catch
            {
                Dispose();
                throw;
            }
            finally
            {
                _initializing = false;
            }
            ConfigureOperation();
        }

        private EngineeringGeometryKind Kind { get => (EngineeringGeometryKind)_operation.SelectedIndex; }

        private void SelectSource()
        {
            if(_busy)
            {
                return;
            }
            using var picker = new OpenFileDialog { Title = "選擇原始影像", Filter = "影像|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff;*.pgm;*.ppm|所有檔案|*.*", CheckFileExists = true };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            try
            {
                var source = NativeInspector.Open(NativeCalibration.ReadImage(picker.FileName));
                AdoptSource(source, picker.FileName);
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                _status.Text = "原始影像載入失敗：" + error.Message;
            }
        }

        private void AdoptSource(VisionImage source, string name)
        {
            Bitmap? preview = null;

            try
            {
                preview = NativeInspector.Preview(source);
            }
            catch
            {
                source.Dispose();
                throw;
            }
            var old = _source;
            _source = source;
            ReplacePreview(_sourceView, preview);
            old?.Dispose();
            _initializing = true;

            try
            {
                _sourceInfo.Text = name + " ｜ " + Metadata(source);
                _width.Value     = source.Width;
                _height.Value    = source.Height;
                _x.Value         = 0;
                _y.Value         = 0;
            }
            finally
            {
                _initializing = false;
            }
            ConfigureOperation();
        }

        private void ConfigureOperation()
        {
            if(_operation.SelectedIndex < 0)
            {
                return;
            }
            _initializing = true;

            try
            {
                if(_source is { } image)
                {
                    _width.Value  = image.Width;
                    _height.Value = image.Height;
                }
                _x.Value     = 0;
                _y.Value     = 0;
                _angle.Value = 0;

                _matrix.Text = Kind switch
                               {
                                   EngineeringGeometryKind.Affine      => "1 0 0\r\n0 1 0",
                                   EngineeringGeometryKind.Perspective => "1 0 0\r\n0 1 0\r\n0 0 1",
                                   var _                               => "",
                               };

                _operationHint.Text = Kind switch
                                      {
                                          EngineeringGeometryKind.Resize      => "指定新寬高；Nearest 保留來源 DN，Linear 插值會產生新 DN。",
                                          EngineeringGeometryKind.Rotate      => "正角為逆時針，繞原圖中心；固定原尺寸，可能裁切，邊界填零。",
                                          EngineeringGeometryKind.Flip        => "依所選方向翻轉，尺寸不變但座標改變。",
                                          EngineeringGeometryKind.Crop        => "原圖 (X,Y) 為左上角像素索引；衍生影像左上角重新為 (0,0)。",
                                          EngineeringGeometryKind.Affine      => "2×3 矩陣（每列空白分隔，十進位小數點 .），原圖像素中心 → 輸出像素中心，邊界填零。",
                                          EngineeringGeometryKind.Perspective => "3×3 齊次矩陣（每列空白分隔，十進位小數點 .），原圖像素中心 → 輸出像素中心，邊界填零。",
                                          var _                               => "",
                                      };
            }
            finally
            {
                _initializing = false;
            }
            InvalidateResult();
            UpdateControls();
        }

        private void InvalidateResult()
        {
            if(_initializing)
            {
                return;
            }
            _result?.Dispose();
            _result = null;
            ReplacePreview(_resultView, null);
            _resultInfo.Text = "尚未產生目前參數的衍生影像。";
            _status.Text     = "請確認操作參數，再按預覽變換。";
            UpdateControls();
        }

        private void UpdateControls()
        {
            bool ready = !_busy && _source is not null && _operation.SelectedIndex >= 0;
            _select.Enabled        = !_busy;
            _operation.Enabled     = ready;
            _apply.Enabled         = ready;
            _save.Enabled          = !_busy && _result is not null;
            _close.Enabled         = !_busy;
            _width.Enabled         = _height.Enabled = ready && Kind is EngineeringGeometryKind.Resize or EngineeringGeometryKind.Crop or EngineeringGeometryKind.Affine or EngineeringGeometryKind.Perspective;
            _x.Enabled             = _y.Enabled      = ready && Kind == EngineeringGeometryKind.Crop;
            _angle.Enabled         = ready && Kind == EngineeringGeometryKind.Rotate;
            _flip.Enabled          = ready && Kind == EngineeringGeometryKind.Flip;
            _interpolation.Enabled = ready && Kind is EngineeringGeometryKind.Resize or EngineeringGeometryKind.Rotate or EngineeringGeometryKind.Affine or EngineeringGeometryKind.Perspective;
            _matrix.Enabled        = ready && Kind is EngineeringGeometryKind.Affine or EngineeringGeometryKind.Perspective;
        }

        private double[] ReadMatrix(int rows, int columns)
        {
            var lines = _matrix.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if(lines.Length != rows)
            {
                throw new InvalidDataException($"矩陣必須為 {rows} 列 × {columns} 欄。");
            }
            var result = new double[rows * columns];

            for(int row = 0; row < rows; row++)
            {
                var values = lines[row].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                if(values.Length != columns)
                {
                    throw new InvalidDataException($"矩陣第 {row + 1} 列需要 {columns} 個數值。");
                }

                for(int column = 0; column < columns; column++)
                    if(!double.TryParse(values[column], NumberStyles.Float, CultureInfo.InvariantCulture, out result[row * columns + column]) || !double.IsFinite(result[row * columns + column]))
                    {
                        throw new InvalidDataException("矩陣須使用有限數值，小數點請用 .。");
                    }
            }
            return result;
        }

        private async Task ApplyAsync()
        {
            if(_source is not { } source || _busy)
            {
                return;
            }
            InvalidateResult();

            try
            {
                var    kind          = Kind;
                int    width         = (int)_width.Value, height = (int)_height.Value, x = (int)_x.Value, y = (int)_y.Value;
                double angle         = (double)_angle.Value;
                var    interpolation = (GeometryInterpolation)_interpolation.SelectedIndex;
                var    flip          = (GeometryFlip)_flip.SelectedIndex;

                double[] matrix = kind switch
                                  {
                                      EngineeringGeometryKind.Affine      => ReadMatrix(2, 3),
                                      EngineeringGeometryKind.Perspective => ReadMatrix(3, 3),
                                      var _                               => [],
                                  };
                using var retained = NativePixelAccess.Retain(source);
                _busy = true;
                UpdateControls();
                _status.Text = "正在計算衍生影像…";

                var output = await Task.Run(() =>
                {
                    var transformed = kind switch
                                      {
                                          EngineeringGeometryKind.Resize      => NativeImageGeometry.Resize(retained, width, height, interpolation),
                                          EngineeringGeometryKind.Rotate      => NativeImageGeometry.Rotate(retained, angle, interpolation),
                                          EngineeringGeometryKind.Flip        => NativeImageGeometry.Flip(retained, flip),
                                          EngineeringGeometryKind.Crop        => NativeImageGeometry.Crop(retained, new Roi(x, y, width, height)),
                                          EngineeringGeometryKind.Affine      => NativeImageGeometry.Affine(retained, width, height, matrix, interpolation),
                                          EngineeringGeometryKind.Perspective => NativeImageGeometry.Perspective(retained, width, height, matrix, interpolation),
                                          var _                               => throw new ArgumentOutOfRangeException(nameof(kind)),
                                      };

                    try
                    {
                        return (Image: transformed, Preview: NativeInspector.Preview(transformed));
                    }
                    catch
                    {
                        transformed.Dispose();
                        throw;
                    }
                });

                if(IsDisposed)
                {
                    output.Image.Dispose();
                    output.Preview.Dispose();
                    return;
                }
                _result = output.Image;
                ReplacePreview(_resultView, output.Preview);
                _resultInfo.Text = "衍生影像：" + Metadata(output.Image);
                _status.Text     = "已完成。另存 PNG 保留衍生影像的原始位元深度；既有校正／ROI 不適用。";
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                if(!IsDisposed)
                {
                    _status.Text = "幾何變換失敗：" + error.Message;
                }
            }
            finally
            {
                _busy = false;

                if(!IsDisposed)
                {
                    UpdateControls();
                }
            }
        }

        private async Task SaveAsync()
        {
            if(_result is not { } result || _busy)
            {
                return;
            }
            using var picker = new SaveFileDialog { Title = "另存衍生影像（不覆寫）", Filter = "PNG 無損影像|*.png", DefaultExt = "png", AddExtension = true, FileName = "derived.png", OverwritePrompt = false };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            try
            {
                string    path     = picker.FileName;
                using var retained = NativePixelAccess.Retain(result);
                _busy = true;
                UpdateControls();
                _status.Text = "正在以原生 PNG 編碼另存…";
                await Task.Run(() => NativeImageGeometry.SavePng(retained, path));

                if(!IsDisposed)
                {
                    _status.Text = "衍生影像已另存：" + path;
                }
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                if(!IsDisposed)
                {
                    _status.Text = "另存失敗：" + error.Message;
                }
            }
            finally
            {
                _busy = false;

                if(!IsDisposed)
                {
                    UpdateControls();
                }
            }
        }

        private static string Metadata(VisionImage image) => $"{image.Width} × {image.Height} px / {image.BitDepth}-bit / {(image.Channels == 1 ? "Mono" : "BGR")}";

        private static void ReplacePreview(PictureBox control, Bitmap? bitmap)
        {
            var old = control.Image;
            control.Image = bitmap;
            old?.Dispose();
        }
    }
}
