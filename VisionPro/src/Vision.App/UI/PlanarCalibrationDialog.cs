using System.Globalization;
using System.Xml;

namespace VisionPro
{
    internal sealed partial class PlanarCalibrationDialog : Form
    {
        private readonly string                      _actor;
        private readonly Func<bool>                  _authorized;
        private readonly Guid                        _id;
        private readonly PlanarImagePlane            _plane;
        private readonly PlanarCalibrationRepository _repository;
        private readonly int                         _width, _height;

        internal PlanarCalibrationDialog(PlanarCalibrationRepository repository, string actor, int width, int height, PlanarImagePlane plane, string planeIdentity, Guid? calibrationId = null, Func<bool>? authorized = null)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            ArgumentException.ThrowIfNullOrWhiteSpace(actor);

            if(width is < 2 or > 16384 || height is < 2 or > 16384 || (long)width * height > 40000000 || !Enum.IsDefined(plane) || calibrationId == Guid.Empty || planeIdentity is null || (plane == PlanarImagePlane.Undistorted && (planeIdentity.Length != 64 || !planeIdentity.All(char.IsAsciiHexDigitUpper))))
            {
                throw new ArgumentException("影像尺寸、平面或校正識別無效。");
            }
            _actor      = actor;
            _width      = width;
            _height     = height;
            _plane      = plane;
            _id         = calibrationId ?? Guid.NewGuid();
            _authorized = authorized    ?? (() => true);
            InitializeComponent();
            DialogSizing.FitToWorkingArea(this);
            _context.Text      =  $"影像：{width} × {height} px ｜ 平面：{(plane == PlanarImagePlane.Raw ? "原始影像（配置由工程師確認）" : "去畸變影像（綁定內參 SHA-256）")}";
            _identity.Text     =  planeIdentity;
            _identity.ReadOnly =  plane == PlanarImagePlane.Undistorted;
            Shown              += (_, _) => RefreshVersions();
            _apply.Click       += (_, _) => ApplySelected();
            _solve.Click       += (_, _) => Evaluate(false);
            _publish.Click     += (_, _) => Evaluate(true);
            _close.Click       += (_, _) => DialogResult = DialogResult.Cancel;
        }

        internal PlanarCalibrationVersion? PublishedVersion { get; private set; }
        internal PlanarCalibrationVersion? SelectedVersion  { get => PublishedVersion; }

        private void Evaluate(bool publish)
        {
            try
            {
                if(!_authorized())
                {
                    throw new UnauthorizedAccessException("校正權限已失效。");
                }
                _pairs.EndEdit();
                _standards.EndEdit();
                var  pairs     = ReadPairs();
                var  standards = ReadStandards();
                var  model     = NativePlanarCalibration.Solve(_width, _height, pairs);
                var  results   = standards.Select(model.Verify).ToArray();
                bool passed    = results.Length > 0 && model.RmsMm <= (double)_rms.Value && results.All(s => s.Passed);
                _result.Text = $"擬合 RMS：{model.RmsMm:G8} mm　最大誤差：{model.MaximumErrorMm:G8} mm\r\n" + $"凸包：{model.ValidHull.Length} 頂點；凸包外禁止量測。\r\n" + string.Join("\r\n", results.Select(r => $"{r.Standard.Id}：標準 {r.Standard.KnownMm:G8} mm；量測 {r.MeasuredMm:G8} mm；誤差 {r.ErrorMm:G8} mm；{(r.Passed ? "PASS" : "FAIL")}")) + $"\r\n{(passed ? "符合設定的離線量測條件。" : "未通過 RMS 或獨立標準件；不可發布。")}";

                if(!publish)
                {
                    return;
                }

                if(!passed)
                {
                    throw new InvalidDataException("未通過 RMS 或獨立標準件，禁止發布。");
                }

                if(!_authorized())
                {
                    throw new UnauthorizedAccessException("校正權限已失效。");
                }
                var now = DateTimeOffset.UtcNow;
                PublishedVersion = _repository.Publish(_id, _name.Text.Trim(), _actor, now, now.AddDays((double)_days.Value), _plane, _identity.Text.Trim(), model, (double)_rms.Value, standards);
                DialogResult     = DialogResult.OK;
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException or OverflowException)
            {
                _result.AppendText("\r\n錯誤：" + ex.Message);
            }
        }

        private void RefreshVersions()
        {
            try
            {
                var choices = _repository.List().Where(v => v.Plane == _plane && v.Model.Width == _width && v.Model.Height == _height && (_plane == PlanarImagePlane.Raw || v.PlaneIdentity == _identity.Text)).Select(v => new Choice(v)).ToArray();
                _versions.Items.Clear();
                _versions.Items.AddRange(choices);

                if(choices.Length > 0)
                {
                    _versions.SelectedIndex = 0;
                }
                _apply.Enabled = choices.Length > 0;
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException or FormatException or XmlException)
            {
                _apply.Enabled = false;
                _result.AppendText("\r\n無法載入校正版本：" + ex.Message);
            }
        }

        private void ApplySelected()
        {
            try
            {
                if(!_authorized())
                {
                    throw new UnauthorizedAccessException("校正權限已失效。");
                }

                if(_versions.SelectedItem is not Choice choice)
                {
                    throw new InvalidOperationException("未選擇校正版本。");
                }
                var value = _repository.Load(choice.Value.Id, choice.Value.Version);
                var now   = DateTimeOffset.UtcNow;

                if(value.Model.Width != _width || value.Model.Height != _height || value.Plane != _plane || value.PlaneIdentity != _identity.Text.Trim() || now < value.CreatedUtc || now >= value.ExpiresUtc)
                {
                    throw new InvalidDataException("所選校正版本的影像配置不符、尚未生效或已過期。請先確認光學配置識別。");
                }
                PublishedVersion = value;
                DialogResult     = DialogResult.OK;
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException or FormatException or XmlException)
            {
                _result.AppendText("\r\n錯誤：" + ex.Message);
            }
        }

        private PlanarCorrespondence[] ReadPairs() => Rows(_pairs, 512).Select(row => new PlanarCorrespondence(new PlanarPoint(Number(row, 0), Number(row, 1)), new PlanarPoint(Number(row, 2), Number(row, 3)))).ToArray();

        private PlanarStandard[] ReadStandards() => Rows(_standards, 100).Select(row => new PlanarStandard(Convert.ToString(row.Cells[0].Value, CultureInfo.InvariantCulture)?.Trim() ?? "", new PlanarPoint(Number(row, 1), Number(row, 2)), new PlanarPoint(Number(row, 3), Number(row, 4)), Number(row, 5), Number(row, 6))).ToArray();

        private static DataGridViewRow[] Rows(DataGridView grid, int maximum)
        {
            var rows = grid.Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow).ToArray();

            if(rows.Length > maximum)
            {
                throw new InvalidDataException($"輸入資料最多 {maximum} 筆。");
            }
            return rows;
        }

        private static double Number(DataGridViewRow row, int column)
        {
            string? text = Convert.ToString(row.Cells[column].Value, CultureInfo.InvariantCulture);

            if(!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double result) || !double.IsFinite(result))
            {
                throw new InvalidDataException($"第 {row.Index + 1} 列、第 {column + 1} 欄需要有效數值（小數點使用 .）。");
            }
            return result;
        }

        private sealed record Choice(PlanarCalibrationVersion Value)
        {
            public override string ToString() => $"{Value.Name} / v{Value.Version} / {Value.PlaneIdentity}";
        }
    }
}
