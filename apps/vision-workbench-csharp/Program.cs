namespace VisionWorkbench;

internal static class Program
{
    /// <summary>從桌面入口啟動工作台，或執行無對話框的驗收模式。</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is ["--self-test", var report, ..])
        {
            return WorkbenchVerification.Run(report, args.Length > 2 ? args[2] : null);
        }

        Application.Run(new MainForm());
        return 0;
    }
}

internal sealed class MainForm : Form
{
    /// <summary>集中保存七個工作分頁的控制項。</summary>
    internal TabControl Workspaces { get; } = new() { Dock = DockStyle.Fill, Padding = new Point(13, 7), Name = "Workspaces" };

    /// <summary>將七個可獨立操作的工具接入主視窗。</summary>
    internal MainForm()
    {
        Text = "OpenCV 影像工作台（C#）";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(980, 690);
        ClientSize = new Size(1210, 810);
        Font = new Font("Microsoft JhengHei UI", 10F);
        AddWorkspace("QR 批次解碼", new QrPane());
        AddWorkspace("AOI 影像差異", new AoiDifferencePane());
        AddWorkspace("單相機校正", new CalibrationPane());
        AddWorkspace("影像處理", new ProcessingPane());
        AddWorkspace("影像標註", new AnnotationPane());
        AddWorkspace("AOI 檢測量測", new AoiInspectionPane());
        AddWorkspace("AOI 批次報表", new AoiBatchPane());
        Controls.Add(Workspaces);
    }

    /// <summary>讓每個工具填滿分頁並使用分頁標題作為導覽名稱。</summary>
    private void AddWorkspace(string title, UserControl pane)
    {
        var page = new TabPage(title) { Padding = new Padding(8), UseVisualStyleBackColor = true };
        pane.Dock = DockStyle.Fill;
        page.Controls.Add(pane);
        Workspaces.TabPages.Add(page);
    }

    /// <summary>背景作業途中保留主視窗，並切到可查看進度的分頁。</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            foreach (TabPage page in Workspaces.TabPages)
            {
                if (page.Controls[0] is IWorkbenchActivity { IsBusy: true })
                {
                    Workspaces.SelectedTab = page;
                    e.Cancel = true;
                    break;
                }
            }
        }

        base.OnFormClosing(e);
    }
}
