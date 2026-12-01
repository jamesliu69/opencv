namespace VisionPro
{
    internal sealed partial class AcquisitionRequirementsDialog : Form
    {
        private readonly Recipe                  _recipe;
        private readonly AcquisitionRequirement? _sample;

        internal AcquisitionRequirementsDialog(Recipe recipe, AcquisitionRequirement? sample = null)
        {
            InitializeComponent();
            _recipe = recipe;
            _sample = sample;
            _format.Items.AddRange(Enum.GetNames<FramePixelFormat>());
            var value = recipe.Acquisition ?? sample ?? new AcquisitionRequirement(null, 640, 480, FramePixelFormat.Mono8);
            _enforce.Checked     = recipe.Acquisition is not null;
            _cameraId.Text       = value.CameraId ?? "";
            _width.Value         = value.Width;
            _height.Value        = value.Height;
            _format.SelectedItem = value.PixelFormat.ToString();
            _recordLight.Checked = recipe.Lighting is not null;
            _lightName.Text      = recipe.Lighting?.Name       ?? "";
            _lightNotes.Text     = recipe.Lighting?.SetupNotes ?? "";
            Acquisition          = recipe.Acquisition;
            Lighting             = recipe.Lighting;
            UpdateEnabled();
        }

        internal AcquisitionRequirement? Acquisition { get; private set; }
        internal ManualLighting?         Lighting    { get; private set; }

        private void ModeChanged(object? sender, EventArgs e) => UpdateEnabled();

        private void UpdateEnabled()
        {
            _cameraId.Enabled  = _width.Enabled = _height.Enabled = _format.Enabled = _enforce.Checked;
            _useSample.Enabled = _sample is not null;
            _lightName.Enabled = _lightNotes.Enabled = _recordLight.Checked;
        }

        private void UseSample(object? sender, EventArgs e)
        {
            if(_sample is not { } sample)
            {
                return;
            }
            _enforce.Checked     = true;
            _width.Value         = sample.Width;
            _height.Value        = sample.Height;
            _format.SelectedItem = sample.PixelFormat.ToString();
        }

        private (AcquisitionRequirement? Acquisition, ManualLighting? Lighting) ReadSettings()
        {
            var                     id          = _cameraId.Text.Trim();
            AcquisitionRequirement? acquisition = _enforce.Checked ? new AcquisitionRequirement(id.Length == 0 ? null : id, (int)_width.Value, (int)_height.Value, Enum.Parse<FramePixelFormat>((string)_format.SelectedItem!)) : null;
            ManualLighting?         lighting    = _recordLight.Checked ? new ManualLighting(_lightName.Text.Trim(), _lightNotes.Text) : null;
            AcquisitionRules.Validate(_recipe with { Acquisition = acquisition, Lighting = lighting });
            return (acquisition, lighting);
        }

        private void Confirm(object? sender, EventArgs e)
        {
            try
            {
                (Acquisition, Lighting) = ReadSettings();
                DialogResult            = DialogResult.OK;
                Close();
            }
            catch(ArgumentException error)
            {
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        internal static void VerifyUi()
        {
            Recipe                              recipe = new(Guid.NewGuid(), 1, "UI", "", []);
            using AcquisitionRequirementsDialog dialog = new(recipe, new AcquisitionRequirement(null, 64, 48, FramePixelFormat.Mono16));
            dialog.CreateControl();
            dialog.UseSample(null, EventArgs.Empty);
            dialog._cameraId.Text       = "camera-1";
            dialog._recordLight.Checked = true;
            dialog._lightName.Text      = "同軸光";
            dialog._lightNotes.Text     = "人工確認 50%";
            (AcquisitionRequirement? Acquisition, ManualLighting? Lighting) settings = dialog.ReadSettings();

            if(settings.Acquisition != new AcquisitionRequirement("camera-1", 64, 48, FramePixelFormat.Mono16) || settings.Lighting != new ManualLighting("同軸光", "人工確認 50%"))
            {
                throw new InvalidDataException("取像規格 UI 與光源設定不符。");
            }
            dialog._enforce.Checked     = false;
            dialog._recordLight.Checked = false;

            if(dialog.ReadSettings() != (null, null))
            {
                throw new InvalidDataException("停用取像／光源設定後未清除配方要求。");
            }
        }
    }
}
