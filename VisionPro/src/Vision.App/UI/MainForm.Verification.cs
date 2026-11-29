using System.Drawing.Imaging;
using VisionPro.Security;

namespace VisionPro;

internal sealed partial class MainForm
{
    internal static int VerifyUi(string reportPath)
    {
        string reportFile = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(reportFile)!);
        string root = Path.Combine(Path.GetDirectoryName(reportFile)!, "ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var report = new StreamWriter(reportFile, false, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        void RequireCheck(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
            report.WriteLine("PASS " + message);
        }
        void Snapshot(Form form, string name)
        {
            form.PerformLayout();
            using var image = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
            image.Save(Path.Combine(root, name + ".png"), ImageFormat.Png);
        }
        try
        {
            var security = new SecurityStore(Path.Combine(root, "Config", "Users.xml"));
            const string password = "Isolated-UI-Verification!29";
            security.CreateFirstAdministrator("ui-test", password);
            var session = security.Login("ui-test", password) ?? throw new InvalidOperationException("UI test login failed");
            using var form = new MainForm(root, security, session, LicensePolicy.Open(root));
            form.Show();
            Application.DoEvents();
            RequireCheck(form.WindowState == FormWindowState.Maximized, "主畫面預設最大化");
            foreach (var size in new[] { new Size(1366, 768), new Size(1920, 1080) })
            {
                form.WindowState = FormWindowState.Normal;
                form.Size = size;
                foreach (TabPage tab in form._tabs.TabPages)
                {
                    form._tabs.SelectedTab = tab;
                    Application.DoEvents();
                    RequireCheck(tab.Visible && tab.Width > 0 && tab.Height > 0, $"{size.Width}x{size.Height} {tab.Text} 可切換");
                    if (tab == form._enginePage)
                    {
                        RequireCheck(form._toolActions.Controls.Cast<Control>().All(control => control.Visible &&
                            form._toolActions.ClientRectangle.Contains(control.Bounds)),
                            $"{size.Width}x{size.Height} 全部工具操作按鈕完整可見");
                    }
                    Snapshot(form, $"{size.Width}x{size.Height}-{tab.Name}");
                }
            }
            var message = new Message();
            RequireCheck(form.ProcessCmdKey(ref message, Keys.F11) && form._fullscreen && form.FormBorderStyle == FormBorderStyle.None, "F11 進入全螢幕");
            Snapshot(form, "fullscreen");
            RequireCheck(form.ProcessCmdKey(ref message, Keys.Escape) && !form._fullscreen && form.FormBorderStyle != FormBorderStyle.None, "Esc 還原視窗");
            var tool = new InspectionTool(Guid.NewGuid(), "UI test", ToolKind.Bright, true, null, 40, 4, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var recipe = form._recipes.Publish(new Recipe(Guid.NewGuid(), 1, "UI Fixture", "UI-001", [tool]), null);
            string frames = Path.Combine(root, "Fixtures");
            Directory.CreateDirectory(frames);
            for (int i = 0; i < 2; i++)
            {
                using var frame = new Bitmap(64, 64, PixelFormat.Format24bppRgb);
                using (var graphics = Graphics.FromImage(frame))
                {
                    graphics.Clear(Color.Black);
                    if (i == 1) graphics.FillRectangle(Brushes.White, 12, 12, 8, 8);
                }
                frame.Save(Path.Combine(frames, $"{i + 1:D2}.png"), ImageFormat.Png);
            }
            form.RefreshRecipes();
            form._tabs.SelectedTab = form._productionPage;
            Application.DoEvents();
            var source = new FolderReplayImageSource(frames);
            var batch = form.RunProductionAsync(recipe, source, source.Paths.ToArray(), "UI", "UI-VERIFY", TimeSpan.FromSeconds(30));
            form._batchPause.PerformClick();
            void PumpUntil(Func<bool> condition)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!condition())
                {
                    if (clock.Elapsed > TimeSpan.FromSeconds(45)) throw new TimeoutException("UI 檢測工作逾時。");
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
            }
            PumpUntil(() => form._runtime.State == RuntimeState.Paused || batch.IsCompleted);
            RequireCheck(form._runtime.State == RuntimeState.Paused && form._progress.Value == 1,
                "量產 UI 暫停於第一筆工件完成後的邊界");
            form._batchPause.PerformClick();
            PumpUntil(() => batch.IsCompleted);
            batch.GetAwaiter().GetResult();
            var counts = form._results.Count(new ResultRepository.Filter(Lot: "UI-VERIFY"));
            RequireCheck(counts.Total == 2 && counts.OK == 1 && counts.NG == 1 && form._progress.Value == 2 &&
                form._runtime.State == RuntimeState.Ready && form._productionStatus.Text == "NG", "量產 UI 繼續、原生 OK/NG、真實紀錄及進度");
            Snapshot(form, "production-completed");
            form._tabs.SelectedTab = form._historyPage;
            Application.DoEvents();
            RequireCheck(form._historyGrid.Rows.Count == 2, "歷史 UI 顯示兩筆真實工件紀錄");
            Snapshot(form, "history-completed");
            using var wizard = new QuickSetupWizard();
            using var editor = new ToolEditor(tool);
            using var credentials = new VisionPro.UI.CredentialDialog("UI test", "isolated", true, true);
            using var users = new VisionPro.UI.UserManagementDialog(security, session);
            using var logs = new VisionPro.UI.LogViewer(root, _ => true);
            using var calibration = new CalibrationDialog(root, session.Username);
            using var tcp = new LoopbackDialog(Path.Combine(root, "Recovery", "TCP"), recipe, form._runtime,
                TimeSpan.FromSeconds(30), () => true, (_, _, _) => { }, session.Username);
            using var modbus = new ModbusLoopbackDialog(Path.Combine(root, "Recovery", "Modbus"), recipe, form._runtime,
                TimeSpan.FromSeconds(30), () => true, (_, _, _) => { }, session.Username);
            using var quality = new QualityReportDialog(form._results.AnalyzeQuality(new(), TimeZoneInfo.Local), () => true);
            foreach (Form dialog in new Form[] { wizard, editor, credentials, users, logs, calibration, tcp, modbus, quality })
            {
                dialog.CreateControl();
                RequireCheck(dialog.Controls.Count > 0, dialog.GetType().Name + " 初始化");
                Snapshot(dialog, dialog.GetType().Name);
            }
            form.Close();
            report.WriteLine("DPI=" + form.DeviceDpi + "; screenshots=" + root);
            report.WriteLine("NOT_RUN Visual Studio Designer、實際多螢幕 DPI、所有人工操作與設備測試");
            return 0;
        }
        catch (Exception ex)
        {
            report.WriteLine("FAIL " + ex);
            return 1;
        }
    }
}
