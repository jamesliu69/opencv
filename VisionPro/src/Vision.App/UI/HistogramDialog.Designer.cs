using System.Drawing;
using System.Windows.Forms;

namespace VisionPro;

partial class HistogramDialog
{
    private TableLayoutPanel _layout=null!;
    private FlowLayoutPanel _options=null!,_commands=null!;
    private Label _context=null!,_channelLabel=null!,_binsLabel=null!,_summary=null!,_hint=null!;
    private ComboBox _channel=null!,_bins=null!;
    private Panel _chart=null!;
    private Button _export=null!,_close=null!;

    protected override void Dispose(bool disposing)
    {
        if(disposing) _image?.Dispose();
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        var resources=new System.ComponentModel.ComponentResourceManager(typeof(HistogramDialog));
        _layout=new TableLayoutPanel();
        _options=new FlowLayoutPanel();
        _commands=new FlowLayoutPanel();
        _context=new Label();
        _channelLabel=new Label();
        _binsLabel=new Label();
        _summary=new Label();
        _hint=new Label();
        _channel=new ComboBox();
        _bins=new ComboBox();
        _chart=new Panel();
        _export=new Button();
        _close=new Button();
        SuspendLayout();
        _layout.SuspendLayout();
        _options.SuspendLayout();
        _commands.SuspendLayout();
        _layout.Name="_layout";
        _layout.Dock=DockStyle.Fill;
        _layout.Padding=new Padding(12);
        _layout.ColumnCount=1;
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        _layout.RowCount=6;
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _context.Name="_context";
        _context.AutoSize=true;
        _channelLabel.AutoSize=true;
        _channelLabel.Text=resources.GetString("_channelLabel.Text");
        _binsLabel.AutoSize=true;
        _binsLabel.Text=resources.GetString("_binsLabel.Text");
        _channel.Name="_channel";
        _channel.DropDownStyle=ComboBoxStyle.DropDownList;
        _channel.Width=200;
        _bins.Name="_bins";
        _bins.DropDownStyle=ComboBoxStyle.DropDownList;
        _bins.Width=120;
        _options.Name="_options";
        _options.AutoSize=true;
        _options.Dock=DockStyle.Fill;
        _options.Controls.AddRange(new Control[]{_channelLabel,_channel,_binsLabel,_bins});
        _chart.Name="_chart";
        _chart.Dock=DockStyle.Fill;
        _chart.BackColor=SystemColors.Window;
        _chart.BorderStyle=BorderStyle.FixedSingle;
        _chart.Resize+=(_,_)=>_chart.Invalidate();
        _summary.Name="_summary";
        _summary.AutoSize=true;
        _hint.AutoSize=true;
        _hint.MaximumSize=new Size(820,0);
        _hint.Text=resources.GetString("_hint.Text");
        _export.Name="_export";
        _export.AutoSize=true;
        _export.Text=resources.GetString("_export.Text");
        _close.Name="_close";
        _close.AutoSize=true;
        _close.Text=resources.GetString("_close.Text");
        _commands.Name="_commands";
        _commands.AutoSize=true;
        _commands.Dock=DockStyle.Fill;
        _commands.FlowDirection=FlowDirection.RightToLeft;
        _commands.Controls.AddRange(new Control[]{_close,_export});
        _layout.Controls.Add(_context,0,0);
        _layout.Controls.Add(_options,0,1);
        _layout.Controls.Add(_chart,0,2);
        _layout.Controls.Add(_summary,0,3);
        _layout.Controls.Add(_hint,0,4);
        _layout.Controls.Add(_commands,0,5);
        AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(880,560);
        MinimumSize=new Size(650,400);
        Text=resources.GetString("$this.Text");
        StartPosition=FormStartPosition.CenterParent;
        Controls.Add(_layout);
        _options.ResumeLayout(false);
        _options.PerformLayout();
        _commands.ResumeLayout(false);
        _commands.PerformLayout();
        _layout.ResumeLayout(false);
        _layout.PerformLayout();
        ResumeLayout(false);
    }
}
