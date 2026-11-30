using System.Drawing.Imaging;
using VisionPro.Security;

namespace VisionPro;

internal sealed partial class MainForm
{
    /// <summary>在隔離資料根執行主畫面、對話框及固定尺寸 UI 驗證。</summary>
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
        // 尚未顯示的表單其子控件沒有視窗控制代碼，直接 DrawToBitmap 只會得到空白客戶區；
        // 因此先移到所有螢幕之外短暫顯示，取得與實際操作相同的外觀後立即隱藏。
        void Snapshot(Form form, string name)
        {
            bool hidden = !form.Visible;
            var start = form.StartPosition;
            var location = form.Location;
            if (hidden)
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(SystemInformation.VirtualScreen.Right + 64, SystemInformation.VirtualScreen.Top);
                form.Show();
                Application.DoEvents();
            }
            form.PerformLayout();
            using var image = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
            image.Save(Path.Combine(root, name + ".png"), ImageFormat.Png);
            if (hidden)
            {
                form.Hide();
                form.StartPosition = start;
                form.Location = location;
            }
            RequireCheck(HasContent(image, form.Height - form.ClientSize.Height), name + " 截圖含控制項內容");
        }
        // 客戶區取樣後只有單一顏色即視為空白截圖（子控件未被繪製），不能當成 UI 證據。
        bool HasContent(Bitmap image, int chromeHeight)
        {
            var colors = new HashSet<int>();
            for (int y = chromeHeight + 4; y < image.Height - 4; y += 6)
                for (int x = 4; x < image.Width - 4; x += 6) colors.Add(image.GetPixel(x, y).ToArgb());
            return colors.Count > 1;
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
            const string password = "7926";
            security.InitializeDefaultAdministrator();
            using var form = new MainForm(root, security, security.StartUserSession(), LicensePolicy.Open(root));
            MaintenanceDialog.VerifyUi(RequireCheck);
            form.Show();
            Application.DoEvents();
            RequireCheck(form._session is { Username: "user", Role: SecurityRole.Operator } &&
                !form._usersButton.Visible && form._sessionButton.Text == "切換為 admin", "直接以 user 顯示主畫面");
            ClickSwitch();
            RequireCheck(form._session is { Username: "admin" } && form._usersButton.Visible,
                "空密碼直接切換 admin");
            ClickSwitch();
            RequireCheck(form._session is { Username: "user" } && !form._usersButton.Visible, "直接切回 user");
            ClickSwitch();
            PumpUntil(() => form._usersButton.Enabled);
            security.ResetPassword(form._session!, "admin", password);
            form.CheckSession();
            RequireCheck(form._session is { Username: "user" }, "重設密碼後以 user 繼續工作");
            CheckPasswordPrompt(null);
            RequireCheck(form._session is { Username: "user" }, "取消密碼視窗保留 user");
            CheckPasswordPrompt(password);
            var session = form._session ?? throw new InvalidOperationException("UI test administrator switch failed");
            RequireCheck(session is { Username: "admin" } && form._usersButton.Visible, "管理員密碼正確後切換 admin");

            /// <summary>等候歷史查詢完成、切換按鈕恢復可用後觸發實際點擊。</summary>
            void ClickSwitch()
            {
                PumpUntil(() => form._sessionButton.Enabled);
                ClickAsync(form._sessionButton);
            }

            /// <summary>操作實際切換按鈕並在密碼視窗出現時取消或填入測試密碼。</summary>
            void CheckPasswordPrompt(string? input)
            {
                bool passwordOnly = false;
                using var probe = new System.Windows.Forms.Timer { Interval = 25 };
                probe.Tick += (_, _) =>
                {
                    if (Application.OpenForms.OfType<UI.CredentialDialog>().FirstOrDefault() is not { } dialog) return;
                    probe.Stop();
                    var field = dialog.Controls.Find("_password", true).OfType<TextBox>().Single();
                    passwordOnly = field is { Visible: true, UseSystemPasswordChar: true } &&
                        !dialog.Controls.Find("_user", true).Single().Visible;
                    if (input is null || !passwordOnly) dialog.DialogResult = DialogResult.Cancel;
                    else
                    {
                        field.Text = input;
                        ((Button)dialog.Controls.Find("_ok", true).Single()).PerformClick();
                    }
                };
                probe.Start();
                ClickSwitch();
                RequireCheck(passwordOnly, "切換 admin 的視窗只顯示密碼欄");
            }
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
                    Snapshot(form, $"{size.Width}x{size.Height}-{tab.Name}");
                    if (tab == form._enginePage)
                    {
                        RequireCheck(form._toolActions.Controls.Cast<Control>().All(control => control.Visible &&
                            form._toolActions.ClientRectangle.Contains(control.Bounds)),
                            $"{size.Width}x{size.Height} 全部工具操作按鈕完整可見");
                        var navigation = form.RectangleToClient(form._workspaceTree.RectangleToScreen(form._workspaceTree.ClientRectangle));
                        var image = form.RectangleToClient(form._engineViews.RectangleToScreen(form._engineViews.ClientRectangle));
                        var properties = form.RectangleToClient(form._workspaceProperties.RectangleToScreen(form._workspaceProperties.ClientRectangle));
                        var results = form.RectangleToClient(form._workspaceResultsHost.RectangleToScreen(form._workspaceResultsHost.ClientRectangle));
                        RequireCheck(form._workspaceMenu.Visible && form._workspaceActions.Visible &&
                            form._workspaceTree.Visible && form._engineViews.Visible && form._workspaceProperties.Visible &&
                            form._workspaceResultsHost.Visible && navigation.Right <= image.Left &&
                            image.Right <= properties.Left && results.Top >= image.Bottom &&
                            results.Left <= navigation.Left && results.Right >= properties.Right &&
                            image.Width > navigation.Width + properties.Width && form._workspaceTree.BackColor.GetBrightness() < .3,
                            $"{size.Width}x{size.Height} 深色工作台排列正確：左 {navigation}／中 {image}／右 {properties}／下 {results}");
                    }
                }
            }
            var message = new Message();
            RequireCheck(form.ProcessCmdKey(ref message, Keys.F11) && form._fullscreen && form.FormBorderStyle == FormBorderStyle.None, "F11 進入全螢幕");
            Snapshot(form, "fullscreen");
            RequireCheck(form.ProcessCmdKey(ref message, Keys.Escape) && !form._fullscreen && form.FormBorderStyle != FormBorderStyle.None, "Esc 還原視窗");
            RequireCheck(CapabilitySpecificationDialog.VerifyInputs(), "SPC 規格主從編輯、未確認預設及輸入驗證");
            var tool = new InspectionTool(Guid.NewGuid(), "UI test", ToolKind.Bright, true, null, 40, 4, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var recipe = form._recipes.Publish(new Recipe(Guid.NewGuid(), 1, "UI Fixture", "UI-001", [tool]), null);
            var secondRecipe = form._recipes.Publish(recipe.Recipe with { Tools = [tool with { Threshold = 80 }] }, null, "ui-test");
            RecipeReviewDialog.VerifyUi(form._recipes, recipe, secondRecipe);
            RequireCheck(true, "配方版本比較及完整參數關鍵字篩選");
            var calibrationModel = new CalibrationModel(64, 64, 3, 3, 1,
                [1, 0, 32, 0, 1, 32, 0, 0, 1], new double[5], 0, new double[5]);
            var calibrationSamples = Enumerable.Range(0, 5).Select(index => new CalibrationSample(
                $"view-{index}.png", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData([(byte)index])), 0)).ToArray();
            var calibrationNow = DateTimeOffset.UtcNow;
            var publishedCalibration = form._calibrations.Publish(Guid.NewGuid(), "UI 綁定測試", session.Username,
                calibrationNow.AddMinutes(-1), calibrationNow.AddDays(1), calibrationModel, calibrationSamples,
                new MetricScale(.5, 5, 10, "UI fixture"), new FixtureFrame(10, 20, "UI fixture"));
            var reference = new CalibrationReference(publishedCalibration.Id, publishedCalibration.Version);
            form.LoadRecipe(recipe.Recipe, null);
            form.ApplyCalibrationBinding(reference, publishedCalibration);
            var bound = form.Bind(RecipeRepository.CreatePreview(form.Snapshot(), null));
            RequireCheck(bound.Recipe.CalibrationReference == reference && bound.Calibration is { } resolved &&
                resolved.Id == reference.Id && resolved.MetricScale == publishedCalibration.MetricScale &&
                form.SelectedCalibration() == reference, "主畫面校正綁定及預覽快照一致");
            form.ApplyCalibrationBinding(null, null);
            RequireCheck(form.Snapshot().CalibrationReference is null && form.Snapshot().Calibration is null &&
                form.SelectedCalibration() is null, "解除校正同步清除參照及內嵌校正");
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
            form.LoadRecipe(recipe.Recipe, File.ReadAllBytes(Path.Combine(frames, "01.png")));
            form._engineViews.SelectedTab = form._workspaceGoldenPage;
            using (var sample = form.CurrentEngineCanvas().RetainNativeImage())
                RequireCheck(sample is { Width: 64, Height: 64 }, "標準樣本分頁顯示已載入的配方原始影像");
            form.LoadRecipe(recipe.Recipe, null);
            RequireCheck(form._workspaceGoldenImage.RetainNativeImage() is null, "配方切換後清除上一份標準樣本");
            form._autoSaveDraft.Checked = false;
            form.RefreshToolGrid(0);
            form.CopySelectedTool();
            RequireCheck(form._tools.Count == 2 && form._tools[1].Id != tool.Id, "複製工具取得獨立 Tool ID");
            form.RestoreToolEdit(form._toolUndo, form._toolRedo);
            RequireCheck(form._tools.Count == 1 && form._tools[0] == tool, "流程工具 Undo");
            form.RestoreToolEdit(form._toolRedo, form._toolUndo);
            RequireCheck(form._tools.Count == 2, "流程工具 Redo");
            form._previewSource = Path.Combine(frames, "02.png");
            var secondToolNode = form._workspaceTree.Nodes.Find(form._tools[1].Id.ToString("N"), true).Single();
            form._workspaceTree.SelectedNode = secondToolNode;
            RequireCheck(form.SelectedToolIndex() == 1 && form._workspaceSelectedTool.Text == form._tools[1].Name,
                "點選流程樹同步工具表格及右側屬性");
            var preview = OnUi(() => form.PreviewSelectedAsync(single: false));
            PumpUntil(() => preview.IsCompleted);
            preview.GetAwaiter().GetResult();
            RequireCheck(form._engineResult.Text.Contains("逐步至", StringComparison.Ordinal) &&
                form._engineResult.Text.Contains("NG", StringComparison.Ordinal) && form._results.Count(new()).Total == 0,
                "逐步預覽真實判定且不寫入量產歷史");
            RequireCheck(form._workspaceSingleButton.Enabled, "選取工具及影像後可從上方執行單次預覽");
            ClickAsync(form._workspaceSingleButton);
            RequireCheck(form._engineResult.Text.Contains("單工具", StringComparison.Ordinal) &&
                form._engineResult.Text.Contains("NG", StringComparison.Ordinal) && form._results.Count(new()).Total == 0,
                "單工具預覽真實判定且不寫入量產歷史");
            string circlePath = Path.Combine(root, "circle.png");
            using (var circleImage = new Bitmap(80, 64, PixelFormat.Format24bppRgb))
            {
                for (int y = 20; y <= 44; y++)
                    for (int x = 28; x <= 52; x++)
                        if ((x - 40) * (x - 40) + (y - 32) * (y - 32) <= 12 * 12)
                            circleImage.SetPixel(x, y, Color.White);
                circleImage.Save(circlePath, ImageFormat.Png);
            }
            var circle = new InspectionTool(Guid.NewGuid(), "圓孔量測", ToolKind.CircleFit, true, new Roi(20, 12, 40, 40),
                180, 3, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3)
            {
                Advanced = new AdvancedLimits(AdvancedMetric.Major, false, 24, 22, 25)
            };
            var circleRecipe = new Recipe(Guid.NewGuid(), 1, "圓孔治具", "UI-CIRCLE", [circle]);
            form.LoadRecipe(circleRecipe, null);
            form._previewSource = circlePath;
            form.ShowPreviewImage(circlePath);
            var inspector = form._workspaceInspector;
            var lower = FindControl<NumericUpDown>(inspector, "_advancedMinimum");
            var upper = FindControl<NumericUpDown>(inspector, "_advancedMaximum");
            var nominal = FindControl<NumericUpDown>(inspector, "_advancedNominal");
            var roiX = FindControl<NumericUpDown>(inspector, "_x");
            RequireCheck(inspector.Visible && inspector.Enabled && ReferenceEquals(inspector.Value, circle) &&
                lower.Value == 22 && upper.Value == 25, "右欄顯示所選工具的實際公差");
            lower.Value = 27;
            RequireCheck(!inspector.TryApply(out _) && form._tools[0].Advanced?.Minimum == 22, "右欄拒絕反向公差並保留原值");
            inspector.CancelButton.PerformClick();
            RequireCheck(lower.Value == 22 && !inspector.IsDirty, "右欄取消還原原值");
            roiX.Value = 19;
            inspector.ApplyButton.PerformClick();
            RequireCheck(form._tools[0].Region is { X: 19 } && form._engineImage.InspectionRegions[0].X == 19,
                "右欄套用 ROI 並更新工程畫布");
            ClickAsync(form._workspacePreviewButton);
            RequireCheck(form._engineViews.SelectedTab == form._overlayPage &&
                form._workspacePreviewRecord is { Status: InspectionStatus.OK } circleOutput &&
                circleOutput.Tools.Single().Measurements!.Any(item => item.Name == "圓直徑" && item.Value is >= 22 and <= 25) &&
                form._workspaceMeasurement.Text.Contains("px", StringComparison.Ordinal), "右欄即時預覽顯示實際圓直徑與 OK");
            RequireCheck(form._workspaceSteps.Visible &&
                form._workspaceSteps.Items.Cast<ToolResult>().Single() == form._workspacePreviewRecord?.Tools.Single() &&
                form._workspaceSteps.GetItemText(form._workspaceSteps.Items[0])?.Contains("圓孔量測 · OK", StringComparison.Ordinal) == true &&
                form._workspaceSteps.Bottom <= form._engineResult.Top, "底部工作台判定卡對應工程實際紀錄並保留詳細文字");
            form.Size = new Size(1366, 768);
            Application.DoEvents();
            var inspectorTable = FindControl<TableLayoutPanel>(inspector, "_table");
            RequireCheck(TableContainsControls(inspectorTable, [nominal, lower, upper]),
                "1366x768 右欄首屏完整顯示名目值與允收規格");
            Snapshot(form, "1366x768-workspace-circle");
            upper.Value = 31;
            nominal.Value = 30;
            lower.Value = 29;
            ClickAsync(form._workspacePreviewButton);
            RequireCheck(form._workspacePreviewRecord?.Status == InspectionStatus.NG &&
                form._workspaceMeasurement.Text.Contains("NG", StringComparison.Ordinal) && form._results.Count(new()).Total == 0,
                "右欄套用新公差後真實量測 NG 且不寫入量產歷史");
            RequireCheck(form._workspaceSteps.Items[0] is ToolResult { Status: InspectionStatus.NG },
                "同一工具新結果更新工程判定卡");
            form._workspaceSaveButton.PerformClick();
            RequireCheck(form._recipes.LoadDraft(circleRecipe.Id).Recipe.Tools.Single() is { Region.X: 19, Advanced.Minimum: 29 },
                "工具與 ROI 由上方儲存進入現有配方草稿");
            var skippedTool = tool with { Id = Guid.NewGuid(), Name = "停用項目", Enabled = false };
            var production = form._recipes.Publish(recipe.Recipe with { Tools = [tool, skippedTool] }, null);
            ClickAsync(form._sessionButton);
            RequireCheck(form._session is { Username: "user" } && !form._tabs.TabPages.Contains(form._enginePage) &&
                form._inspectSimulatorButton.Enabled,
                $"操作員進入離線生產且無工程編輯權限：{form._session?.Username}/{form._runtime.State}/{form._inspectSimulatorButton.Enabled}");
            form._tabs.SelectedTab = form._productionPage;
            Application.DoEvents();
            var source = new FolderReplayImageSource(frames);
            var batch = OnUi(() => form.RunProductionAsync(production, source, source.Paths.ToArray(), "UI", "UI-VERIFY", TimeSpan.FromSeconds(30)));
            form._batchPause.PerformClick();
            /// <summary>以實際按鈕啟動工作並等候狀態收尾。</summary>
            void ClickAsync(Button button)
            {
                OnUi(() =>
                {
                    button.PerformClick();
                    return Task.CompletedTask;
                });
                PumpUntil(() => form._job is null);
            }

            /// <summary>讓離線測試的非同步續行與正式 WinForms 訊息迴圈使用同一 UI 執行緒。</summary>
            Task OnUi(Func<Task> action)
            {
                var previous = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(previous as WindowsFormsSynchronizationContext
                    ?? new WindowsFormsSynchronizationContext());
                try { return action(); }
                finally { SynchronizationContext.SetSynchronizationContext(previous); }
            }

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
            RequireCheck(form._productionSteps.Items.Cast<ToolResult>().Select(item => item.Status)
                .SequenceEqual([InspectionStatus.OK, InspectionStatus.NOT_INSPECTED]), "暫停時保留已完成工件判定與未檢測狀態");
            form._batchPause.PerformClick();
            RequireCheck(form._pauseGate is null, "量產繼續按鈕解除暫停");
            PumpUntil(() => batch.IsCompleted);
            batch.GetAwaiter().GetResult();
            PumpUntil(() => form._job is null);
            var counts = form._results.Count(new ResultRepository.Filter(Lot: "UI-VERIFY"));
            RequireCheck(counts.Total == 2 && counts.OK == 1 && counts.NG == 1 && form._progress.Value == 2 &&
                form._runtime.State == RuntimeState.Ready && form._productionStatus.Text == "NG", "量產 UI 繼續、原生 OK/NG、真實紀錄及進度");
            RequireCheck(form._productionSteps.Visible && form._productionSteps.Items.Cast<ToolResult>()
                .Select(item => (item.ToolId, item.Status))
                .SequenceEqual([(tool.Id, InspectionStatus.NG), (skippedTool.Id, InspectionStatus.NOT_INSPECTED)]),
                "量產全寬判定卡按實際工具順序顯示最新工件");
            Snapshot(form, "production-completed");
            form._tabs.SelectedTab = form._historyPage;
            Application.DoEvents();
            RequireCheck(form._historyGrid.Rows.Count == 2, "歷史 UI 顯示兩筆真實工件紀錄");
            Snapshot(form, "history-completed");
            var detail = OnUi(() => form.LoadHistoryDetailsAsync(showGolden: false));
            PumpUntil(() => detail.IsCompleted);
            detail.GetAwaiter().GetResult();
            RequireCheck(form._historyDetails.Text.Contains(production.Hash, StringComparison.Ordinal) &&
                form._historyDetails.Text.Contains("UI Fixture", StringComparison.Ordinal), "讀取當時鎖定的配方版本與雜湊");
            var replay = OnUi(form.ReplayHistoryAsync);
            PumpUntil(() => replay.IsCompleted);
            replay.GetAwaiter().GetResult();
            RequireCheck(form._historyDetails.Text.Contains("離線重檢", StringComparison.Ordinal) &&
                form._results.Count(new()).Total == 2, "歷史原圖重檢且不修改正式結果");
            form._tabs.SelectedTab = form._productionPage;
            var stopSource = new FolderReplayImageSource(frames);
            var stop = OnUi(() => form.RunProductionAsync(production, stopSource, stopSource.Paths.ToArray(), "STOP", "UI-STOP", TimeSpan.FromSeconds(30)));
            form._batchPause.PerformClick();
            PumpUntil(() => form._runtime.State == RuntimeState.Paused || stop.IsCompleted);
            RequireCheck(form._runtime.State == RuntimeState.Paused, "第二批次在首件完成後等待停止");
            form._batchStop.PerformClick();
            PumpUntil(() => stop.IsCompleted);
            stop.GetAwaiter().GetResult();
            RequireCheck(form._productionStatus.Text == "已停止" && form._runtime.State == RuntimeState.Ready &&
                form._results.Count(new ResultRepository.Filter(Lot: "UI-STOP")).Total == 1,
                "停止暫停中的批次只保留完成工件及其判定");
            var settingsStore = new CameraSettingsStore(root);
            settingsStore.Save(new CameraSettings("ui-offline-camera", CameraMode.SimulatorFolder, frames, 30000));
            form._productionRecipes.SelectedItem = form._productionRecipes.Items.Cast<RecipeChoice>()
                .Single(choice => choice.Item.Id == production.Recipe.Id && choice.Item.Version == production.Recipe.Version);
            form._serial.Text = "SIM";
            form._lot.Text = "UI-SIM";
            ClickAsync(form._inspectSimulatorButton);
            var simulated = form._results.Query(new ResultRepository.Filter(Lot: "UI-SIM"));
            RequireCheck(simulated.Count == 2 &&
                simulated.All(record => record is { Actor: "user", Frame.CameraId: "ui-offline-camera" }) &&
                simulated.Count(record => record.Status == InspectionStatus.OK) == 1 &&
                simulated.Count(record => record.Status == InspectionStatus.NG) == 1 &&
                form._activeProductionCamera is null && form._systemStatus.Text.Contains("相機：離線檔案", StringComparison.Ordinal),
                "操作員從模擬相機按鈕檢測、記錄真實身分與相機並結束連線");
            CheckPasswordPrompt(password);
            session = form._session ?? throw new InvalidOperationException("UI test administrator switch failed");
            // 以最小支援解析度 1366 × 768 的工作區走各對話框的正式建構流程；尺寸不另由測試強制縮放。
            var workArea = new Rectangle(0, 0, 1366, 728);
            DialogSizing.WorkingAreaOverride = workArea;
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
            var firstRegion = new Roi(5, 6, 18, 20);
            var secondRegion = new Roi(27, 29, 16, 17);
            int singleRegionPrompts = 0;
            using var singleRegionEditor = new ToolEditor(tool with { Region = firstRegion },
                confirmSingleRegion: () => { singleRegionPrompts++; return true; });
            form._engineImage.InspectionRegions = [firstRegion, secondRegion];
            form._engineImage.SelectedRegionIndex = 1;
            using var multiRoiEditor = new ToolEditor(tool with
                { Region = firstRegion, Regions = [firstRegion, secondRegion] },
                selectedRegionIndex: form._engineImage.SelectedRegionIndex);
            using var caliperEditor = new ToolEditor(tool with
                { Kind = ToolKind.Caliper, Region = firstRegion });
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
            using var opcUa = new OpcUaLoopbackDialog(Path.Combine(root, "Recovery", "OpcUa"), recipe, form._runtime,
                TimeSpan.FromSeconds(30), () => true, (_, _, _) => { }, session.Username);
            using var multiCamera = new MultiCameraGroupDialog(root, form._recipes, session.Username,
                () => true, () => true, () => true);
            form._tabs.SelectedTab = form._productionPage;
            Application.DoEvents();
            RequireCheck(form._productionActions.Controls.Contains(form._opcUaButton) &&
                form._productionActions.Controls.Contains(form._multiCameraButton) &&
                form._opcUaButton.Visible && form._multiCameraButton.Visible,
                "OPC UA 與多相機群組固定主畫面入口");
            RequireCheck(FindControl<Button>(opcUa, "_start") is { Enabled: false } &&
                FindControl<Button>(opcUa, "_trigger") is { Enabled: false } &&
                FindControl<Button>(multiCamera, "_run") is { Enabled: false },
                "未設定來源時不可啟動 OPC UA 或多相機檢測");
            var recipeKey = new QualityStatistics.RecipeKey(recipe.Recipe.Id, recipe.Recipe.Version, recipe.Hash);
            var toolKey = new QualityStatistics.ToolKey(recipeKey, tool.Id, tool.Name);
            var firstMeasurement = new QualityStatistics.MeasurementKey(toolKey, "A 尺寸", "mm");
            var secondMeasurement = new QualityStatistics.MeasurementKey(toolKey, "B 尺寸", "mm");
            var specifications = new[]
            {
                new QualityStatistics.CapabilitySpecification(firstMeasurement, 5, 15, "同一校正條件",
                    false, false, false, null, SubgroupMode.ByLot)
            };
            using var capability = new CapabilitySpecificationDialog(
                [firstMeasurement, secondMeasurement], specifications);
            using var quality = new QualityReportDialog(form._results.AnalyzeQuality(new(), TimeZoneInfo.Local), () => true,
                spcStore: new SpcSettingsStore(Path.Combine(root, "Config", "Spc")), configureAuthorized: () => true,
                recipeSpcStore: form._capabilitySpecifications);
            using var maintenance = new MaintenanceDialog(() => true, _ => "COMPACT removed=0 retained=0", () => "已保護");
            foreach (Form dialog in new Form[] { wizard, editor, featureEditor, credentials, users, logs, calibration, tcp, modbus, quality,
                camera, aiModels, ocrData, planar, retention, mes, capability, maintenance, opcUa, multiCamera })
            {
                dialog.CreateControl();
                RequireCheck(dialog.Controls.Count > 0, dialog.GetType().Name + " 初始化");
                RequireCheck(dialog.Width <= workArea.Width && dialog.Height <= workArea.Height,
                    dialog.GetType().Name + " 於 1366x768 工作區可完整顯示");
                RequireCheck(dialog.MaximumSize == workArea.Size, dialog.GetType().Name + " 不可放大超過工作區");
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
            var pendingControls = new Queue<Control>(multiRoiEditor.Controls.Cast<Control>());
            ListBox? regionList = null;
            NumericUpDown? regionX = null, regionY = null, regionWidth = null, regionHeight = null;
            Button? addRegion = null;
            Button? removeRegion = null;
            Button? moveRegionUp = null;
            Button? moveRegionDown = null;
            FlowLayoutPanel? regionActions = null;
            TableLayoutPanel? regionTable = null;
            ComboBox? kindList = null;
            while (pendingControls.TryDequeue(out var control))
            {
                if (control.Name == "_regionList") regionList = control as ListBox;
                if (control.Name == "_x") regionX = control as NumericUpDown;
                if (control.Name == "_y") regionY = control as NumericUpDown;
                if (control.Name == "_width") regionWidth = control as NumericUpDown;
                if (control.Name == "_height") regionHeight = control as NumericUpDown;
                if (control.Name == "_addRegionButton") addRegion = control as Button;
                if (control.Name == "_removeRegionButton") removeRegion = control as Button;
                if (control.Name == "_moveRegionUpButton") moveRegionUp = control as Button;
                if (control.Name == "_moveRegionDownButton") moveRegionDown = control as Button;
                if (control.Name == "_regionActions") regionActions = control as FlowLayoutPanel;
                if (control.Name == "_table") regionTable = control as TableLayoutPanel;
                if (control.Name == "_kind") kindList = control as ComboBox;
                foreach (Control child in control.Controls) pendingControls.Enqueue(child);
            }
            RequireCheck(regionList is { Items.Count: 2, SelectedIndex: 1 } && regionX is not null &&
                regionX.Value == secondRegion.X && addRegion is not null && removeRegion is not null &&
                moveRegionUp is not null && moveRegionDown is not null && kindList is not null &&
                regionY is not null && regionWidth is not null && regionHeight is not null &&
                regionActions is not null && regionList.AccessibleName == "ROI 清單（最多 64）" &&
                regionX.AccessibleName == "ROI X (px)" && regionY.AccessibleName == "ROI Y (px)" &&
                regionWidth.AccessibleName == "ROI 寬 (px)" && regionHeight.AccessibleName == "ROI 高 (px)" &&
                regionList.TabIndex < regionX.TabIndex && regionX.TabIndex < regionY.TabIndex &&
                regionY.TabIndex < regionWidth.TabIndex && regionWidth.TabIndex < regionHeight.TabIndex &&
                regionHeight.TabIndex < regionActions.TabIndex &&
                addRegion.TabIndex < removeRegion.TabIndex && removeRegion.TabIndex < moveRegionUp.TabIndex &&
                moveRegionUp.TabIndex < moveRegionDown.TabIndex,
                "ToolEditor 多 ROI 清單、像素單位、無障礙名稱及 Tab 順序");
            DialogSizing.Fit(multiRoiEditor, workArea);
            multiRoiEditor.StartPosition = FormStartPosition.Manual;
            multiRoiEditor.Location = new Point(SystemInformation.VirtualScreen.Right + 64,
                SystemInformation.VirtualScreen.Top);
            multiRoiEditor.Show();
            Application.DoEvents();
            multiRoiEditor.PerformLayout();
            Control[] multiRegionControls =
                [regionList!, regionX!, regionY!, regionWidth!, regionHeight!,
                    addRegion!, removeRegion!, moveRegionUp!, moveRegionDown!];
            RequireCheck(TableContainsControls(regionTable!, multiRegionControls),
                "1366x728 Bright 多 ROI 清單、座標及操作按鈕不需捲動即可看到");
            var caliperControls = new Queue<Control>(caliperEditor.Controls.Cast<Control>());
            var caliperRegionControls = new List<Control>();
            TableLayoutPanel? caliperTable = null;
            while (caliperControls.TryDequeue(out var control))
            {
                if (control.Name is "_regionList" or "_x" or "_y" or "_width" or "_height" or
                    "_addRegionButton" or "_removeRegionButton" or "_moveRegionUpButton" or
                    "_moveRegionDownButton")
                    caliperRegionControls.Add(control);
                if (control.Name == "_table") caliperTable = control as TableLayoutPanel;
                foreach (Control child in control.Controls) caliperControls.Enqueue(child);
            }
            DialogSizing.Fit(caliperEditor, workArea);
            caliperEditor.StartPosition = FormStartPosition.Manual;
            caliperEditor.Location = new Point(SystemInformation.VirtualScreen.Right + 64,
                SystemInformation.VirtualScreen.Top);
            caliperEditor.Show();
            Application.DoEvents();
            caliperEditor.PerformLayout();
            RequireCheck(caliperRegionControls.Count == 9 &&
                TableContainsControls(caliperTable!, caliperRegionControls.ToArray()),
                "1366x728 Caliper ROI 清單、座標及操作按鈕不需捲動即可看到");
            caliperEditor.Hide();
            var singleRegionList = FindControl<ListBox>(singleRegionEditor, "_regionList");
            var singleAddRegion = FindControl<Button>(singleRegionEditor, "_addRegionButton");
            var singleKindList = FindControl<ComboBox>(singleRegionEditor, "_kind");
            RequireCheck(singleRegionList is { Items.Count: 1 } && singleAddRegion?.Enabled == true &&
                singleKindList is not null, "ToolEditor Bright 單 ROI 可新增");
            var verifiedSingleRegionList = singleRegionList!;
            var verifiedSingleAddRegion = singleAddRegion!;
            var verifiedSingleKindList = singleKindList!;
            verifiedSingleKindList.SelectedItem = ToolKind.Caliper;
            RequireCheck(!verifiedSingleAddRegion.Enabled && verifiedSingleRegionList.Items.Count == 1 &&
                singleRegionPrompts == 0, "ToolEditor Caliper 單 ROI 不詢問且停用新增");
            verifiedSingleKindList.SelectedItem = ToolKind.Bright;
            verifiedSingleKindList.SelectedItem = ToolKind.TemplateLocation;
            RequireCheck(!verifiedSingleAddRegion.Enabled && verifiedSingleRegionList.Items.Count == 1 &&
                singleRegionPrompts == 0, "ToolEditor TemplateLocation 單 ROI 不詢問且停用新增");
            verifiedSingleKindList.SelectedItem = ToolKind.Bright;
            RequireCheck(verifiedSingleAddRegion.Enabled && verifiedSingleRegionList.Items.Count == 1 &&
                singleRegionPrompts == 0, "ToolEditor 切回 Bright 復原新增狀態");
            int wholeImagePrompts = 0;
            using var wholeImageEditor = new ToolEditor(tool,
                confirmSingleRegion: () => { wholeImagePrompts++; return true; });
            var wholeKindList = FindControl<ComboBox>(wholeImageEditor, "_kind");
            var wholeRegionList = FindControl<ListBox>(wholeImageEditor, "_regionList");
            var wholeImageCheck = FindControl<CheckBox>(wholeImageEditor, "_wholeImage");
            wholeKindList.SelectedItem = ToolKind.Caliper;
            wholeKindList.SelectedItem = ToolKind.TemplateLocation;
            RequireCheck(wholeImagePrompts == 0 && wholeImageCheck.Checked && wholeRegionList.Items.Count == 0,
                "ToolEditor 全圖切換至 Caliper／TemplateLocation 不詢問且保留全圖");

            foreach (ToolKind restrictedKind in new[] { ToolKind.Caliper, ToolKind.TemplateLocation })
            {
                int yesPrompts = 0;
                using var yesEditor = new ToolEditor(tool with
                    { Region = firstRegion, Regions = [firstRegion, secondRegion] },
                    selectedRegionIndex: 1, confirmSingleRegion: () => { yesPrompts++; return true; });
                var yesKind = FindControl<ComboBox>(yesEditor, "_kind");
                var yesList = FindControl<ListBox>(yesEditor, "_regionList");
                var yesX = FindControl<NumericUpDown>(yesEditor, "_x");
                yesKind.SelectedItem = restrictedKind;
                RequireCheck(yesPrompts == 1 && Equals(yesKind.SelectedItem, restrictedKind) &&
                    yesList.Items.Count == 1 && yesList.SelectedIndex == 0 && yesX.Value == secondRegion.X,
                    $"ToolEditor {restrictedKind} Yes 保留選取 ROI 並同步清單座標");
                if (restrictedKind == ToolKind.TemplateLocation)
                {
                    // Use a valid template within the retained search ROI, not the unrelated 64x64 default.
                    FindControl<NumericUpDown>(yesEditor, "_referenceWidth").Value = secondRegion.Width;
                    FindControl<NumericUpDown>(yesEditor, "_referenceHeight").Value = secondRegion.Height;
                }
                yesEditor.StartPosition = FormStartPosition.Manual;
                yesEditor.Location = new Point(SystemInformation.VirtualScreen.Right + 64,
                    SystemInformation.VirtualScreen.Top);
                yesEditor.Show();
                Application.DoEvents();
                FindControl<Button>(yesEditor, "_ok").PerformClick();
                RequireCheck(yesEditor.DialogResult == DialogResult.OK &&
                    yesEditor.Value.Region == secondRegion && yesEditor.Value.Regions is null,
                    $"ToolEditor {restrictedKind} Yes Accept 僅輸出保留 ROI 且 Regions 為 null");
                yesEditor.Hide();

                int noPrompts = 0;
                using var noEditor = new ToolEditor(tool with
                    { Region = firstRegion, Regions = [firstRegion, secondRegion] },
                    selectedRegionIndex: 1, confirmSingleRegion: () => { noPrompts++; return false; });
                var noKind = FindControl<ComboBox>(noEditor, "_kind");
                var noList = FindControl<ListBox>(noEditor, "_regionList");
                var noX = FindControl<NumericUpDown>(noEditor, "_x");
                noKind.SelectedItem = restrictedKind;
                RequireCheck(noPrompts == 1 && Equals(noKind.SelectedItem, ToolKind.Bright) &&
                    noList.Items.Count == 2 && noList.SelectedIndex == 1 && noX.Value == secondRegion.X,
                    $"ToolEditor {restrictedKind} No 還原原類型並保留多 ROI");
            }
            regionList!.SelectedIndex = 1;
            RequireCheck(regionX!.Value == secondRegion.X, "ToolEditor 選取 ROI 時座標欄位同步");
            regionList.SelectedIndex = 0;
            moveRegionDown!.PerformClick();
            RequireCheck(regionList.SelectedIndex == 1 && regionX.Value == firstRegion.X,
                "ToolEditor 下移 ROI 並同步座標");
            addRegion!.PerformClick();
            RequireCheck(regionList.Items.Count == 3 && regionList.SelectedIndex == 2,
                "ToolEditor 新增 ROI 並選取新增項目");
            removeRegion!.PerformClick();
            RequireCheck(regionList.Items.Count == 2 && regionList.SelectedIndex == 1,
                "ToolEditor 刪除 ROI 並選取相鄰項目");
            Snapshot(multiRoiEditor, "ToolEditor-multi-roi-selected-2");
            multiRoiEditor.Hide();
            form._tools.Clear();
            var engineMultiRoiTool = tool with
            {
                Name = "UI multi ROI",
                Region = firstRegion,
                Regions = [firstRegion, secondRegion]
            };
            form._tools.Add(engineMultiRoiTool);
            form.RefreshToolGrid(0);
            form._engineImage.SelectedRegionIndex = 1;
            var engineImage = new Bitmap(240, 180, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(engineImage))
            {
                graphics.Clear(Color.FromArgb(44, 55, 67));
                graphics.FillRectangle(Brushes.SteelBlue, 100, 40, 45, 55);
            }
            form._engineImage.SetImage(engineImage);
            form._tabs.SelectedTab = form._enginePage;
            form.WindowState = FormWindowState.Normal;
            form.Size = new Size(1366, 768);
            Application.DoEvents();
            RequireCheck(form._engineImage.InspectionRegions.Count == 2 &&
                form._engineImage.SelectedRegionIndex == 1 &&
                Equals(form._toolGrid.Rows[0].Cells[4].Value, "2 個 ROI"),
                "工程頁顯示第 2 個高亮 ROI 與 2 個 ROI 工具摘要");
            Snapshot(form, "1366x768-_enginePage-multi-roi");
            RequireCheck(FindControl<TextBox>(maintenance, "_auditProtectionStatus").ReadOnly,
                "稽核保護狀態唯讀");
            Snapshot(maintenance, "MaintenanceDialog-audit");
            // 上限必須同時約束尺寸與最小尺寸；表單移動後改以其所在螢幕的工作區重新設上限。
            using var oversized = new Form { Size = new Size(1200, 900), MinimumSize = new Size(1100, 800) };
            DialogSizing.Fit(oversized, new Rectangle(0, 0, 1000, 700));
            var fitted = new Size(1000 - 48, 700 - 48);
            RequireCheck(oversized.MaximumSize == new Size(1000, 700) && oversized.Size == fitted &&
                oversized.MinimumSize == fitted, "DialogSizing 初始尺寸、最小尺寸與放大上限皆受工作區約束");
            DialogSizing.Cap(oversized, new Rectangle(0, 0, 900, 600));
            RequireCheck(oversized.MaximumSize == new Size(900, 600) && oversized.Size == new Size(900, 600) &&
                oversized.MinimumSize == new Size(900, 600), "DialogSizing 較小工作區同時縮小尺寸與最小尺寸");
            oversized.Location = new Point(5, 5);
            RequireCheck(oversized.MaximumSize == workArea.Size && oversized.Size == new Size(900, 600),
                "DialogSizing 於表單移動後依工作區重設上限且不放大表單");
            DialogSizing.WorkingAreaOverride = null;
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

    /// <summary>以螢幕座標轉換檢查所有 ROI 控件完整位於 TableLayoutPanel 可視客戶區。</summary>
    private static bool TableContainsControls(TableLayoutPanel table, IReadOnlyList<Control> controls)
    {
        Rectangle viewport = table.ClientRectangle;
        return controls.All(control =>
        {
            Point location = table.PointToClient(control.PointToScreen(Point.Empty));
            return control.Visible && viewport.Contains(new Rectangle(location, control.Size));
        });
    }

    /// <summary>依固定 Designer 控件名稱遞迴取得 UI 驗證所需的實際控件。</summary>
    private static T FindControl<T>(Control parent, string name) where T : Control
    {
        var pending = new Queue<Control>(parent.Controls.Cast<Control>());
        while (pending.TryDequeue(out var control))
        {
            if (control.Name == name && control is T match) return match;
            foreach (Control child in control.Controls) pending.Enqueue(child);
        }
        throw new InvalidDataException($"找不到 UI 驗證控件：{name}");
    }
}
