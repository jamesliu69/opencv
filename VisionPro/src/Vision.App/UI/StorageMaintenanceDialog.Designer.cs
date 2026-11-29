#nullable enable
using System.ComponentModel;

namespace VisionPro;

partial class StorageMaintenanceDialog
{
    private IContainer? components;
    private Label _warningLabel = null!;
    private Label _minimumLabel = null!;
    private Label _destinationLabel = null!;
    private Label _hoursLabel = null!;
    private Label _retryLabel = null!;
    private Label _capacity = null!;
    private Label _status = null!;
    private NumericUpDown _warning = null!;
    private NumericUpDown _minimum = null!;
    private NumericUpDown _hours = null!;
    private NumericUpDown _retry = null!;
    private CheckBox _enabled = null!;
    private CheckBox _consent = null!;
    private TextBox _destination = null!;
    private Button _browse = null!;
    private Button _save = null!;
    private Button _cancel = null!;

    private void InitializeComponent()
    {
        components = new Container();
        var resources = new ComponentResourceManager(typeof(StorageMaintenanceDialog));
        _warningLabel = new Label();
        _minimumLabel = new Label();
        _destinationLabel = new Label();
        _hoursLabel = new Label();
        _retryLabel = new Label();
        _capacity = new Label();
        _status = new Label();
        _warning = new NumericUpDown();
        _minimum = new NumericUpDown();
        _hours = new NumericUpDown();
        _retry = new NumericUpDown();
        _enabled = new CheckBox();
        _consent = new CheckBox();
        _destination = new TextBox();
        _browse = new Button();
        _save = new Button();
        _cancel = new Button();
        ((ISupportInitialize)_warning).BeginInit();
        ((ISupportInitialize)_minimum).BeginInit();
        ((ISupportInitialize)_hours).BeginInit();
        ((ISupportInitialize)_retry).BeginInit();
        SuspendLayout();
        _warningLabel.Name = "_warningLabel";
        _warningLabel.Location = new Point(20, 52);
        _warningLabel.Size = new Size(245, 25);
        _warningLabel.Text = resources.GetString("_warningLabel.Text");
        _minimumLabel.Name = "_minimumLabel";
        _minimumLabel.Location = new Point(20, 92);
        _minimumLabel.Size = new Size(245, 25);
        _minimumLabel.Text = resources.GetString("_minimumLabel.Text");
        _destinationLabel.Name = "_destinationLabel";
        _destinationLabel.Location = new Point(20, 182);
        _destinationLabel.Size = new Size(155, 28);
        _destinationLabel.Text = resources.GetString("_destinationLabel.Text");
        _hoursLabel.Name = "_hoursLabel";
        _hoursLabel.Location = new Point(20, 226);
        _hoursLabel.Size = new Size(245, 25);
        _hoursLabel.Text = resources.GetString("_hoursLabel.Text");
        _retryLabel.Name = "_retryLabel";
        _retryLabel.Location = new Point(20, 265);
        _retryLabel.Size = new Size(245, 25);
        _retryLabel.Text = resources.GetString("_retryLabel.Text");
        _capacity.Name = "_capacity";
        _capacity.Location = new Point(20, 18);
        _capacity.Size = new Size(670, 26);
        _status.Name = "_status";
        _status.Location = new Point(20, 356);
        _status.Size = new Size(670, 95);
        _status.AutoEllipsis = true;
        _warning.Name = "_warning";
        _warning.Location = new Point(275, 50);
        _warning.Size = new Size(150, 28);
        _warning.Minimum = 64;
        _warning.Maximum = StorageMaintenanceSettings.MaxMiB;
        _warning.ThousandsSeparator = true;
        _minimum.Name = "_minimum";
        _minimum.Location = new Point(275, 90);
        _minimum.Size = new Size(150, 28);
        _minimum.Minimum = 64;
        _minimum.Maximum = StorageMaintenanceSettings.MaxMiB;
        _minimum.ThousandsSeparator = true;
        _enabled.Name = "_enabled";
        _enabled.Location = new Point(20, 136);
        _enabled.Size = new Size(670, 32);
        _enabled.Text = resources.GetString("_enabled.Text");
        _destination.Name = "_destination";
        _destination.Location = new Point(175, 180);
        _destination.Size = new Size(400, 28);
        _browse.Name = "_browse";
        _browse.Location = new Point(585, 179);
        _browse.Size = new Size(105, 30);
        _browse.Text = resources.GetString("_browse.Text");
        _browse.Click += BrowseClicked;
        _hours.Name = "_hours";
        _hours.Location = new Point(275, 224);
        _hours.Size = new Size(150, 28);
        _hours.Minimum = 1;
        _hours.Maximum = StorageMaintenanceSettings.MaxHours;
        _retry.Name = "_retry";
        _retry.Location = new Point(275, 263);
        _retry.Size = new Size(150, 28);
        _retry.Minimum = 1;
        _retry.Maximum = 60;
        _consent.Name = "_consent";
        _consent.Location = new Point(20, 305);
        _consent.Size = new Size(670, 45);
        _consent.Text = resources.GetString("_consent.Text");
        _save.Name = "_save";
        _save.Location = new Point(465, 460);
        _save.Size = new Size(105, 34);
        _save.Text = resources.GetString("_save.Text");
        _save.Click += SaveClicked;
        _cancel.Name = "_cancel";
        _cancel.Location = new Point(585, 460);
        _cancel.Size = new Size(105, 34);
        _cancel.Text = resources.GetString("_cancel.Text");
        _cancel.DialogResult = DialogResult.Cancel;
        Controls.AddRange([_warningLabel, _minimumLabel, _destinationLabel, _hoursLabel, _retryLabel,
            _capacity, _status, _warning, _minimum, _enabled, _destination, _browse, _hours, _retry,
            _consent, _save, _cancel]);
        AcceptButton = _save;
        CancelButton = _cancel;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(710, 515);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = resources.GetString("$this.Text");
        ((ISupportInitialize)_warning).EndInit();
        ((ISupportInitialize)_minimum).EndInit();
        ((ISupportInitialize)_hours).EndInit();
        ((ISupportInitialize)_retry).EndInit();
        ResumeLayout(false);
        PerformLayout();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) components?.Dispose();
        base.Dispose(disposing);
    }
}
