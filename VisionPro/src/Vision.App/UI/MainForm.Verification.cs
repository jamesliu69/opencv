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
            SpcSettingsVerification.VerifyUi(root);
            RequireCheck(true, "SPC 規格設定及樣本分組視窗");
            HistoryTimelineVerification.VerifyUi(root);
            RequireCheck(true, "工件歷史事件時間軸固定視窗與權限");
            SerialVerification.RunUi(root);
            RequireCheck(true, "Serial 固定設定視窗及授權（未開啟實體 COM）");
            StorageMaintenanceVerification.VerifyUi(root);
            RequireCheck(true, "容量與自動備份固定設定視窗");
            LogRetentionVerification.VerifyUi(root);
            ArtifactRetentionVerification.VerifyUi(root);
            RequireCheck(true, "分類 Log 保留政策與安全清理固定視窗");
            ColorHistogramVerification.RunUi(root);
            RequireCheck(true, "原始 DN 直方圖及 CSV");
            ImageGeometryVerification.RunUi(root);
            RequireCheck(true, "獨立幾何影像變換、非同步預覽與無損另存");
            AiVerification.VerifyUi(root);
            RequireCheck(true, "AI 四種模型任務固定設定介面");
            AiSpatialAnnotationVerification.VerifyUi(root);
            RequireCheck(true, "AI 框選與語意遮罩真值標註固定介面");
            ImageCanvasVerification.VerifyUi();
            RequireCheck(true, "影像控件原始 DN、放大鏡、座標、校正及 8 種 ROI 疊圖");
            RoiEditorDialog.VerifyUi();
            RequireCheck(true, "多形狀 ROI 固定介面、群組變換、鎖定、複製及 Undo/Redo");
            FlowEditorDialog.VerifyUi();
            SubflowTemplateVerification.VerifyUi(root);
            RequireCheck(true, "DAG 輸入、分支、群組及線性切換設定");
            AcquisitionRequirementsDialog.VerifyUi();
            RequireCheck(true, "配方取像規格與人工光源設定");
            var security = new SecurityStore(Path.Combine(root, "Config", "Users.xml"));
            const string password = "Isolated-UI-Verification!29";
            security.CreateFirstAdministrator("ui-test", password);
            var session = security.Login("ui-test", password) ?? throw new InvalidOperationException("UI test login failed");
            using var form = new MainForm(root, security, session, LicensePolicy.Open(root));
            form.Show();
            Application.DoEvents();
            PumpUntil(() => form._job is null);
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
            var secondRecipe = form._recipes.Publish(recipe.Recipe with { Tools = [tool with { Threshold = 80 }] }, null, "ui-test");
            RecipeReviewDialog.VerifyUi(form._recipes, recipe, secondRecipe);
            RequireCheck(true, "配方版本比較及完整參數關鍵字篩選");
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
            form._tabs.SelectedTab = form._enginePage;
            form.LoadRecipe(recipe.Recipe, null);
            form._autoSaveDraft.Checked = false;
            form.RefreshToolGrid(0);
            form.CopySelectedTool();
            RequireCheck(form._tools.Count == 2 && form._tools[1].Id != tool.Id, "複製工具取得獨立 Tool ID");
            form.RestoreToolEdit(form._toolUndo, form._toolRedo);
            RequireCheck(form._tools.Count == 1 && form._tools[0] == tool, "流程工具 Undo");
            form.RestoreToolEdit(form._toolRedo, form._toolUndo);
            RequireCheck(form._tools.Count == 2, "流程工具 Redo");
            form._previewSource = Path.Combine(frames, "02.png");
            form.RefreshToolGrid(1);
            var preview = form.PreviewSelectedAsync(single: false);
            PumpUntil(() => preview.IsCompleted);
            preview.GetAwaiter().GetResult();
            RequireCheck(form._engineResult.Text.Contains("逐步至", StringComparison.Ordinal) &&
                form._engineResult.Text.Contains("NG", StringComparison.Ordinal) && form._results.Count(new()).Total == 0,
                "逐步預覽真實判定且不寫入量產歷史");
            preview = form.PreviewSelectedAsync(single: true);
            PumpUntil(() => preview.IsCompleted);
            preview.GetAwaiter().GetResult();
            RequireCheck(form._engineResult.Text.Contains("單工具", StringComparison.Ordinal) &&
                form._engineResult.Text.Contains("NG", StringComparison.Ordinal) && form._results.Count(new()).Total == 0,
                "單工具預覽真實判定且不寫入量產歷史");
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
            PumpUntil(() => form._job is null);
            var counts = form._results.Count(new ResultRepository.Filter(Lot: "UI-VERIFY"));
            RequireCheck(counts.Total == 2 && counts.OK == 1 && counts.NG == 1 && form._progress.Value == 2 &&
                form._runtime.State == RuntimeState.Ready && form._productionStatus.Text == "NG", "量產 UI 繼續、原生 OK/NG、真實紀錄及進度");
            Snapshot(form, "production-completed");
            form._tabs.SelectedTab = form._historyPage;
            Application.DoEvents();
            RequireCheck(form._historyGrid.Rows.Count == 2, "歷史 UI 顯示兩筆真實工件紀錄");
            Snapshot(form, "history-completed");
            var detail = form.LoadHistoryDetailsAsync(showGolden: false);
            PumpUntil(() => detail.IsCompleted);
            detail.GetAwaiter().GetResult();
            RequireCheck(form._historyDetails.Text.Contains(recipe.Hash, StringComparison.Ordinal) &&
                form._historyDetails.Text.Contains("UI Fixture", StringComparison.Ordinal), "讀取當時鎖定的配方版本與雜湊");
            var replay = form.ReplayHistoryAsync();
            PumpUntil(() => replay.IsCompleted);
            replay.GetAwaiter().GetResult();
            RequireCheck(form._historyDetails.Text.Contains("離線重檢", StringComparison.Ordinal) &&
                form._results.Count(new()).Total == 2, "歷史原圖重檢且不修改正式結果");
            var settingsStore = new CameraSettingsStore(root);
            settingsStore.Save(new CameraSettings("ui-offline-camera", CameraMode.SimulatorFolder, frames, 30000));
            var simulator = new SimulatorCameraDevice(settingsStore.Load()!);
            try
            {
                form._tabs.SelectedTab = form._productionPage;
                var simulatedBatch = form.RunProductionAsync(recipe, simulator, [], "SIM", "UI-SIM", TimeSpan.FromSeconds(30));
                PumpUntil(() => simulatedBatch.IsCompleted);
                simulatedBatch.GetAwaiter().GetResult();
                PumpUntil(() => form._job is null);
                var simulated = form._results.Query(new ResultRepository.Filter(Lot: "UI-SIM"));
                RequireCheck(simulated.Count == 2 && simulated.All(record => record.Frame?.CameraId == "ui-offline-camera") &&
                    simulated.Count(record => record.Status == InspectionStatus.OK) == 1 &&
                    simulated.Count(record => record.Status == InspectionStatus.NG) == 1 && simulator.State == CameraDeviceState.Disconnected,
                    "依相機設定量產模擬、真實識別、正確判定及斷線");
            }
            finally
            {
                var dispose = simulator.DisposeAsync().AsTask();
                PumpUntil(() => dispose.IsCompleted);
                dispose.GetAwaiter().GetResult();
            }
            using var wizard = new QuickSetupWizard();
            using var editor = new ToolEditor(tool);
            ToolEditor.VerifyCompositeEditors();
            RequireCheck(true, "環形、雙邊緣、輪廓量測固定編輯器往返");
            ToolEditor.VerifyPositionEditors();
            RequireCheck(true, "定位中心標稱與公差固定編輯器往返");
            ToolEditor.VerifyRegistrationEditor();
            RequireCheck(true, "相位與 ECC 配準固定編輯器往返");
            using var featureEditor = new ToolEditor(tool with { Kind = ToolKind.FeatureLocation, Region = null,
                Feature = new FeatureLocationLimits(new Roi(0, 0, 64, 64), FeatureDetectorKind.Orb,
                    FeatureMatcherKind.BruteForce, 2000, .8, 18, .5, 3) });
            using var credentials = new VisionPro.UI.CredentialDialog("UI test", "isolated", true, true);
            using var users = new VisionPro.UI.UserManagementDialog(security, session);
            using var logs = new VisionPro.UI.LogViewer(root, _ => true);
            using var calibration = new CalibrationDialog(root, session.Username);
            using var camera = new CameraDialog(root, () => true);
            using var aiModels = new AiModelDialog(root, session.Username, () => true);
            using var ocrData = new OcrDataDialog(form._ocrData, session.Username, () => true);
            using var planar = new PlanarCalibrationDialog(new PlanarCalibrationRepository(Path.Combine(root, "PlanarCalibration")),
                session.Username, 64, 64, PlanarImagePlane.Raw, "UI fixture", authorized: () => true);
            using var retention = new RetentionDialog(form._results, new RetentionPolicyStore(Path.Combine(root, "Config")), () => true);
            using var mes = new MesDialog(root, form._results, () => true, (_, _, _) => { });
            using var tcp = new LoopbackDialog(Path.Combine(root, "Recovery", "TCP"), recipe, form._runtime,
                TimeSpan.FromSeconds(30), () => true, (_, _, _) => { }, session.Username);
            using var modbus = new ModbusLoopbackDialog(Path.Combine(root, "Recovery", "Modbus"), recipe, form._runtime,
                TimeSpan.FromSeconds(30), () => true, (_, _, _) => { }, session.Username);
            using var quality = new QualityReportDialog(form._results.AnalyzeQuality(new(), TimeZoneInfo.Local), () => true);
            foreach (Form dialog in new Form[] { wizard, editor, featureEditor, credentials, users, logs, calibration, tcp, modbus, quality,
                camera, aiModels, ocrData, planar, retention, mes })
            {
                dialog.CreateControl();
                RequireCheck(dialog.Controls.Count > 0, dialog.GetType().Name + " 初始化");
                Snapshot(dialog, dialog.GetType().Name);
            }
            DataRootBackupVerification.VerifyUi(root);
            RequireCheck(true, "完整資料根備份管理視窗");
            form.LoadRecipe(new Recipe(Guid.NewGuid(), 1, "Auto draft", "AUTO", [tool]), null);
            form._product.Text = "Auto draft saved";
            var autoDraft = form.StoreDraft(automatic: true);
            RequireCheck(autoDraft is not null && form._recipes.LoadDraft(autoDraft.Recipe.Id).Recipe.Product == "Auto draft saved" &&
                !form._dirty && form._draftBaselineHash == autoDraft.Hash && !autoDraft.IsPublished, "UI 自動草稿原子保存及狀態");
            // The isolated editor fixture intentionally exercises unsaved undo/redo.
            // No user draft is present; close without displaying a discard prompt.
            form._dirty = false;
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
