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
            var security = new SecurityStore(Path.Combine(root, "Config", "Users.xml"));
            const string password = "Isolated-UI-Verification!29";
            security.CreateFirstAdministrator("ui-test", password);
            var session = security.Login("ui-test", password) ?? throw new InvalidOperationException("UI test login failed");
            using var form = new MainForm(root, security, session, LicensePolicy.Open(root));
            MaintenanceDialog.VerifyUi(RequireCheck);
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
            RequireCheck(CapabilitySpecificationDialog.VerifyInputs(), "SPC 規格主從編輯、未確認預設及輸入驗證");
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
            // 以最小支援解析度 1366 × 768 的工作區走各對話框的正式建構流程；尺寸不另由測試強制縮放。
            var workArea = new Rectangle(0, 0, 1366, 728);
            DialogSizing.WorkingAreaOverride = workArea;
            using var wizard = new QuickSetupWizard();
            var firstRegion = new Roi(5, 6, 18, 20);
            var secondRegion = new Roi(27, 29, 16, 17);
            int singleRegionPrompts = 0;
            using var editor = new ToolEditor(tool with { Region = firstRegion },
                confirmSingleRegion: () => { singleRegionPrompts++; return true; });
            form._engineImage.InspectionRegions = [firstRegion, secondRegion];
            form._engineImage.SelectedRegionIndex = 1;
            using var multiRoiEditor = new ToolEditor(tool with
                { Region = firstRegion, Regions = [firstRegion, secondRegion] },
                form._engineImage.SelectedRegionIndex);
            using var caliperEditor = new ToolEditor(tool with
                { Kind = ToolKind.Caliper, Region = firstRegion });
            using var credentials = new VisionPro.UI.CredentialDialog("UI test", "isolated", true, true);
            using var users = new VisionPro.UI.UserManagementDialog(security, session);
            using var logs = new VisionPro.UI.LogViewer(root, _ => true);
            using var calibration = new CalibrationDialog(root, session.Username);
            using var tcp = new LoopbackDialog(Path.Combine(root, "Recovery", "TCP"), recipe, form._runtime,
                TimeSpan.FromSeconds(30), () => true, (_, _, _) => { }, session.Username);
            using var modbus = new ModbusLoopbackDialog(Path.Combine(root, "Recovery", "Modbus"), recipe, form._runtime,
                TimeSpan.FromSeconds(30), () => true, (_, _, _) => { }, session.Username);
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
            var qualityReport = form._results.AnalyzeQuality(new(), TimeZoneInfo.Local);
            using var quality = new QualityReportDialog(qualityReport, () => true,
                specifications: specifications, editSpecifications: _ => null);
            using var maintenance = new MaintenanceDialog(root, session.Role, _ => "COMPACT removed=0 retained=0", () => "已保護");
            foreach (Form dialog in new Form[] { wizard, editor, credentials, users, logs, calibration, tcp, modbus, quality, capability, maintenance })
            {
                dialog.CreateControl();
                RequireCheck(dialog.Controls.Count > 0, dialog.GetType().Name + " 初始化");
                RequireCheck(dialog.Width <= workArea.Width && dialog.Height <= workArea.Height,
                    dialog.GetType().Name + " 於 1366x768 工作區可完整顯示");
                RequireCheck(dialog.MaximumSize == workArea.Size, dialog.GetType().Name + " 不可放大超過工作區");
                Snapshot(dialog, dialog.GetType().Name);
            }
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
            var singleRegionList = FindControl<ListBox>(editor, "_regionList");
            var singleAddRegion = FindControl<Button>(editor, "_addRegionButton");
            var singleKindList = FindControl<ComboBox>(editor, "_kind");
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
                    { Region = firstRegion, Regions = [firstRegion, secondRegion] }, 1,
                    () => { yesPrompts++; return true; });
                var yesKind = FindControl<ComboBox>(yesEditor, "_kind");
                var yesList = FindControl<ListBox>(yesEditor, "_regionList");
                var yesX = FindControl<NumericUpDown>(yesEditor, "_x");
                yesKind.SelectedItem = restrictedKind;
                RequireCheck(yesPrompts == 1 && Equals(yesKind.SelectedItem, restrictedKind) &&
                    yesList.Items.Count == 1 && yesList.SelectedIndex == 0 && yesX.Value == secondRegion.X,
                    $"ToolEditor {restrictedKind} Yes 保留選取 ROI 並同步清單座標");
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
                    { Region = firstRegion, Regions = [firstRegion, secondRegion] }, 1,
                    () => { noPrompts++; return false; });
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
            var (columnsWidth, visibleWidth) = maintenance.SelectRetentionTabForVerification();
            RequireCheck(columnsWidth <= visibleWidth, "MaintenanceDialog 清理清單欄寬不超出可視寬度");
            Snapshot(maintenance, "MaintenanceDialog-cleanup");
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
