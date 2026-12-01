using System.Diagnostics;
using System.Drawing.Imaging;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using VisionPro.Security;
using VisionPro.UI;

namespace VisionPro
{
    internal sealed partial class MainForm
    {
        /// <summary>在隔離資料根執行實際螢幕、相對尺寸與對話框 UI 驗證。</summary>
        internal static int VerifyUi(string reportPath)
        {
            string reportFile = Path.GetFullPath(reportPath);
            Directory.CreateDirectory(Path.GetDirectoryName(reportFile)!);
            string root = Path.Combine(Path.GetDirectoryName(reportFile)!, "ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            using var report = new StreamWriter(reportFile, false, new UTF8Encoding(false)) { AutoFlush = true };

            void RequireCheck(bool condition, string message)
            {
                if(!condition)
                {
                    throw new InvalidDataException(message);
                }
                report.WriteLine("PASS " + message);
            }

            /// <summary>依 sRGB 相對亮度檢查實際控制項前景與背景的文字對比。</summary>
            double ContrastRatio(Color foreground, Color background)
            {
                /// <summary>將顏色的線性 RGB 加權為相對亮度。</summary>
                double Luminance(Color color)
                {
                    /// <summary>將單一 sRGB 分量轉換為線性值。</summary>
                    double Linear(byte component)
                    {
                        double value = component / 255d;
                        return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
                    }

                    return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
                }

                double front = Luminance(foreground), back = Luminance(background);
                return (Math.Max(front, back) + .05) / (Math.Min(front, back) + .05);
            }

            // 尚未顯示的表單其子控件沒有視窗控制代碼，直接 DrawToBitmap 只會得到空白客戶區；
            // 因此先移到所有螢幕之外短暫顯示，取得與實際操作相同的外觀後立即隱藏。
            void Snapshot(Form form, string name)
            {
                bool hidden   = !form.Visible;
                var  start    = form.StartPosition;
                var  location = form.Location;

                if(hidden)
                {
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location      = new Point(SystemInformation.VirtualScreen.Right + 64, SystemInformation.VirtualScreen.Top);
                    form.Show();
                    Application.DoEvents();
                }
                form.PerformLayout();
                using var image = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(Path.Combine(root, name + ".png"), ImageFormat.Png);

                if(hidden)
                {
                    form.Hide();
                    form.StartPosition = start;
                    form.Location      = location;
                }
                RequireCheck(HasContent(image, form.Height - form.ClientSize.Height), name + " 截圖含控制項內容");
            }

            // 客戶區取樣後只有單一顏色即視為空白截圖（子控件未被繪製），不能當成 UI 證據。
            bool HasContent(Bitmap image, int chromeHeight)
            {
                var colors = new HashSet<int>();

                for(int y = chromeHeight + 4; y < image.Height - 4; y += 6)
                    for(int x = 4; x < image.Width - 4; x += 6)
                        colors.Add(image.GetPixel(x, y).ToArgb());
                return colors.Count > 1;
            }

            // 以真實繪圖中心的灰階值區分試片上的兩處缺陷。
            int FixtureDetailGray(ImageCanvas canvas)
            {
                using var image = new Bitmap(canvas.Width, canvas.Height);
                canvas.DrawToBitmap(image, canvas.ClientRectangle);
                var center = image.GetPixel(image.Width / 2, image.Height / 2);
                return center.R == center.G && center.G == center.B ? center.R : -1;
            }

            // 測試用 DoEvents 代替 Application.Run；明確保留 UI 同步內容，讓背景查詢回到表單執行緒。
            var       previousContext = SynchronizationContext.Current;
            bool      autoInstall     = WindowsFormsSynchronizationContext.AutoInstall;
            using var uiContext       = new WindowsFormsSynchronizationContext();
            WindowsFormsSynchronizationContext.AutoInstall = false;
            SynchronizationContext.SetSynchronizationContext(uiContext);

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
                ToolEditor.VerifyPreprocessingEditor();
                RequireCheck(true, "量測工具獨立保存前處理步驟、自動 ROI 與候選上限");
                FlowEditorDialog.VerifyUi();
                SubflowTemplateVerification.VerifyUi(root);
                RequireCheck(true, "DAG 輸入、分支、群組及線性切換設定");
                AcquisitionRequirementsDialog.VerifyUi();
                RequireCheck(true, "配方取像規格與人工光源設定");
                var          security = new SecurityStore(Path.Combine(root, "Config", "Users.xml"));
                const string password = "7926";
                security.InitializeDefaultAdministrator();
                using var form = new MainForm(root, security, security.StartUserSession(), LicensePolicy.Open(root));
                MaintenanceDialog.VerifyUi(RequireCheck);
                form.Show();
                Application.DoEvents();
                RequireCheck(form._session is { Username: "user", Role: SecurityRole.Operator } && !form._usersButton.Visible && !form._engineeringSettingsButton.Visible && form._sessionButton.Text == "切換為 admin", "直接以 user 顯示主畫面，工程設定入口依權限隱藏");
                ClickSwitch();
                RequireCheck(form._session is { Username: "admin" } && form._usersButton.Visible, "空密碼直接切換 admin");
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

                /// <summary>走真正的工程設定按鈕，在模態訊息循環中操作設定後返回同一個工作台頁籤。</summary>
                void RunEngineeringDialog(Action<Form> verify)
                {
                    PumpUntil(() => form._engineeringSettingsButton.Enabled);
                    var        selectedTab = form._tabs.SelectedTab;
                    var        dialog      = form._engineeringDialog;
                    bool       opened      = false;
                    Exception? failure     = null;

                    form.BeginInvoke(() =>
                    {
                        if(!dialog.Visible)
                        {
                            return;
                        }
                        opened = true;

                        try
                        {
                            RequireCheck(dialog.Modal && dialog.Owner == form && form._engineLayout.FindForm() == dialog, "工程設定使用獨立模態視窗，並以工作台為父視窗");
                            verify(dialog);
                        }
                        catch(Exception ex)
                        {
                            failure = ex;
                        }
                        finally
                        {
                            if(dialog.Visible && dialog.DialogResult == DialogResult.None)
                            {
                                ((Button)dialog.CancelButton!).PerformClick();
                            }
                        }
                    });
                    form._engineeringSettingsButton.PerformClick();

                    if(failure is not null)
                    {
                        throw new InvalidOperationException("工程設定視窗驗證失敗。", failure);
                    }
                    RequireCheck(opened && !dialog.Visible && form._tabs.SelectedTab == selectedTab, "關閉工程設定後返回原本的工作台頁籤");
                }

                /// <summary>等候歷史查詢完成、切換按鈕恢復可用後觸發實際點擊。</summary>
                void ClickSwitch()
                {
                    PumpUntil(() => form._sessionButton.Enabled);
                    form._sessionButton.PerformClick();
                }

                /// <summary>操作實際切換按鈕並在密碼視窗出現時取消或填入測試密碼。</summary>
                void CheckPasswordPrompt(string? input)
                {
                    bool                             passwordOnly = false;
                    using System.Windows.Forms.Timer probe        = new() { Interval = 25 };

                    probe.Tick += (_, _) =>
                    {
                        if(Application.OpenForms.OfType<CredentialDialog>().FirstOrDefault() is not { } dialog)
                        {
                            return;
                        }
                        probe.Stop();
                        TextBox field = dialog.Controls.Find("_password",                                                        true).OfType<TextBox>().Single();
                        passwordOnly = field is { Visible: true, UseSystemPasswordChar: true } && !dialog.Controls.Find("_user", true).Single().Visible;

                        if(input is null || !passwordOnly)
                        {
                            dialog.DialogResult = DialogResult.Cancel;
                        }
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
                RequireCheck(form._fullscreen && form.FormBorderStyle == FormBorderStyle.None && form.Bounds == Screen.FromControl(form).Bounds, "啟動即依實際螢幕無框全螢幕顯示");

                foreach(Screen screen in Screen.AllScreens)
                {
                    form.Bounds = screen.Bounds;
                    Application.DoEvents();
                    RequireCheck(form._fullscreen && form.Bounds == screen.Bounds, $"實際螢幕 {screen.DeviceName} 全螢幕邊界 {screen.Bounds}，DPI={form.DeviceDpi}");
                    RunEngineeringDialog(dialog => { RequireCheck(dialog.Bounds == screen.WorkingArea && Screen.FromControl(dialog).DeviceName == screen.DeviceName, $"工程設定跟隨父視窗螢幕 {screen.DeviceName} 展開至完整工作區"); });
                    Snapshot(form, $"screen-{screen.Bounds.X}-{screen.Bounds.Y}-fullscreen");
                }
                form.SetFullscreen(false);
                Rectangle         actualArea  = Screen.FromControl(form).WorkingArea;
                IEnumerable<Size> layoutSizes = new[] { actualArea.Size, new Size((int)(actualArea.Width * .9), (int)(actualArea.Height * .9)), new Size((int)(actualArea.Width * .8), (int)(actualArea.Height * .8)) }.Select(size => new Size(Math.Max(form.MinimumSize.Width, size.Width), Math.Max(form.MinimumSize.Height, size.Height))).Distinct();

                foreach(Size size in layoutSizes)
                {
                    form.WindowState = FormWindowState.Normal;
                    form.Size        = size;

                    foreach(TabPage tab in form._tabs.TabPages)
                    {
                        form._tabs.SelectedTab = tab;
                        Application.DoEvents();
                        RequireCheck(tab.Visible && tab.Width > 0 && tab.Height > 0, $"{size.Width}x{size.Height} {tab.Text} 可切換");

                        if(tab == form._productionPage || tab == form._historyPage)
                        {
                            bool        production     = tab == form._productionPage;
                            ImageCanvas overview       = production ? form._productionImage : form._historyImage;
                            ImageCanvas detailCanvas   = production ? form._productionDetailImage : form._historyDetailImage;
                            Rectangle   overviewBounds = overview.RectangleToScreen(overview.ClientRectangle);
                            Rectangle   detailBounds   = detailCanvas.RectangleToScreen(detailCanvas.ClientRectangle);
                            Rectangle   tabBounds      = tab.RectangleToScreen(tab.ClientRectangle);
                            Control     rightColumn    = production ? form._productionStatusLayout : form._historyListLayout;
                            RequireCheck(overview.Visible && detailCanvas.Visible && overviewBounds.Width >= 200 && detailBounds.Width >= 200 && detailBounds.Height >= 120 && overviewBounds.Right <= detailBounds.Left && tabBounds.Contains(overviewBounds) && tabBounds.Contains(detailBounds) && detailBounds.Right <= rightColumn.PointToScreen(Point.Empty).X && rightColumn.Width >= 350, $"{size.Width}x{size.Height} {tab.Text} 左側雙影像與右欄可完整並排顯示");

                            if(production)
                            {
                                RequireCheck(form._productionActions.Controls.Cast<Control>().All(control => control.Visible && form._productionActions.ClientRectangle.Contains(control.Bounds)) && form._productionResult.Height >= 96                    && form._productionHistoryButton.Visible,                                                                                                                  $"{size.Width}x{size.Height} 右側檢測操作、工件結果及歷史入口完整可見");
                                RequireCheck(form._productionBatchBar.PointToScreen(Point.Empty).Y                                                                                                                                 >= overviewBounds.Bottom && form._productionBatchBar.Controls.Cast<Control>().All(control => control.Visible && form._productionBatchBar.ClientRectangle.Contains(control.Bounds)), $"{size.Width}x{size.Height} 底部批次進度、暫停與停止完整可見");
                            }
                            else
                            {
                                RequireCheck(form._historyRecipeLabel.Top < form._historyRecipe.Bottom && form._historyRequestLabel.Top < form._historyRequest.Bottom && form._historyCameraLabel.Top < form._historyCamera.Bottom && form._historyRecipe.Left >= form._historyRecipeLabel.Right && form._historyRequest.Left >= form._historyRequestLabel.Right && form._historyCamera.Left >= form._historyCameraLabel.Right && form._historyCancelButton.Top < form._historyCamera.Bottom, $"{size.Width}x{size.Height} 歷史查詢欄位與標籤維持同列，操作按鈕無須換行");
                            }
                        }
                        Snapshot(form, $"{size.Width}x{size.Height}-{tab.Name}");
                    }
                    form._tabs.SelectedTab = form._productionPage;
                    Rectangle settingsWorkArea = new(actualArea.Location, size);
                    DialogSizing.WorkingAreaOverride = settingsWorkArea;

                    RunEngineeringDialog(dialog =>
                    {
                        Button close = (Button)dialog.CancelButton!;
                        RequireCheck(settingsWorkArea.Contains(dialog.Bounds) && close.Visible && close.Enabled && dialog.RectangleToScreen(dialog.ClientRectangle).Contains(close.RectangleToScreen(close.ClientRectangle)), $"{size.Width}x{size.Height} 工程設定視窗與返回按鈕完整可見");
                        Control[] clippedToolActions = form._toolActions.Controls.Cast<Control>().Where(control => !control.Visible || !form._toolActions.ClientRectangle.Contains(control.Bounds)).ToArray();

                        if(clippedToolActions.Length > 0)
                        {
                            report.WriteLine($"工具列可用空間 {form._toolActions.ClientRectangle}；" + string.Join(", ", clippedToolActions.Select(control => $"{control.Name} {control.Bounds}")));
                        }
                        RequireCheck(clippedToolActions.Length == 0,                                                                                                                                                                                                                                                                                                                                                                                                $"{size.Width}x{size.Height} 全部工具操作完整可見");
                        RequireCheck(form._engineImageLayout.RectangleToScreen(form._engineImageLayout.ClientRectangle).Right <= form._toolLayout.PointToScreen(Point.Empty).X && form._engineImageLayout.ClientRectangle.Contains(form._engineViews.Bounds) && form._engineViews.DisplayRectangle.Height >= 145 && form._engineImageBar.Controls.Cast<Control>().All(control => control.Visible && form._engineImageBar.ClientRectangle.Contains(control.Bounds)), $"{size.Width}x{size.Height} 工程影像與工具列完整位於左側，流程工具在右");
                        RequireCheck(form._engineeringSetupTabs.TabCount                                                      == 2                                             && form._enginePublished.Visible                                              && form._importRecipeButton.Visible                 && form._exportRecipeButton.Visible && !form._acquisitionRequirementsButton.Visible && form._loadPreviewButton.Visible,                            $"{size.Width}x{size.Height} 配方頁同時提供版本、匯入匯出與試片入口");
                        Snapshot(dialog, $"{size.Width}x{size.Height}-engineering-settings");
                        Rectangle imageArea = form._engineViews.RectangleToScreen(form._engineViews.ClientRectangle);
                        form._engineeringSetupTabs.SelectedIndex = 1;
                        Application.DoEvents();
                        TabPage   acquisitionPage   = form._engineeringSetupTabs.SelectedTab!;
                        Rectangle acquisitionBounds = acquisitionPage.RectangleToScreen(acquisitionPage.ClientRectangle);
                        RequireCheck(form._sourceFlow.Controls.Cast<Control>().Concat(form._transferFlow.Controls.Cast<Control>()).All(control => control.Visible && acquisitionBounds.Contains(control.RectangleToScreen(control.ClientRectangle))) && !form._enginePublished.Visible && form._toolGrid.Visible && form._loadPreviewButton.Visible && form._engineViews.RectangleToScreen(form._engineViews.ClientRectangle) == imageArea, $"{size.Width}x{size.Height} 取像與校正完整顯示，切換頁籤時影像及量測清單仍可操作");
                        Snapshot(dialog, $"{size.Width}x{size.Height}-aoi-acquisition-settings");
                        bool ownedBySettings = false;

                        dialog.BeginInvoke(() =>
                        {
                            if(Application.OpenForms.OfType<AcquisitionRequirementsDialog>().FirstOrDefault() is not { } child)
                            {
                                return;
                            }
                            ownedBySettings    = child.Modal && child.Owner == dialog;
                            child.DialogResult = DialogResult.Cancel;
                        });
                        form._acquisitionRequirementsButton.PerformClick();
                        RequireCheck(ownedBySettings && dialog.Visible, "取像與光源子視窗關閉後回到工程設定");
                        form._engineeringSetupTabs.SelectedIndex = 0;
                    });
                    DialogSizing.WorkingAreaOverride = null;
                }
                Message message = new();
                RequireCheck(form.ProcessCmdKey(ref message, Keys.F11) && form._fullscreen && form.FormBorderStyle == FormBorderStyle.None, "F11 進入全螢幕");
                Snapshot(form, "fullscreen");
                RequireCheck(form.ProcessCmdKey(ref message, Keys.Escape) && !form._fullscreen && form.FormBorderStyle != FormBorderStyle.None, "Esc 還原視窗");
                Rectangle restoredBounds  = form.Bounds;
                Size      restoredMinimum = form.MinimumSize;
                form.SetFullscreen(true);
                RequireCheck(form._previousBounds == restoredBounds, "全螢幕還原位置保留實體螢幕座標");

                // 單螢幕回歸用雙倍 DPI 的保存值驗證換算；實際跨螢幕 DPI 仍另行驗收。
                form._previousDpi         = form.DeviceDpi * 2;
                form._previousMinimumSize = new Size(restoredMinimum.Width * 2, restoredMinimum.Height * 2);
                form.SetFullscreen(false);
                RequireCheck(form.MinimumSize == restoredMinimum && form.Bounds == restoredBounds, "全螢幕還原最小尺寸依目前 DPI 換算且保持實體位置");
                RequireCheck(CapabilitySpecificationDialog.VerifyInputs(),                         "SPC 規格主從編輯、未確認預設及輸入驗證");
                InspectionTool  tool         = new(Guid.NewGuid(), "UI test", ToolKind.Bright, true, null, 40, 4, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
                PublishedRecipe recipe       = form._recipes.Publish(new Recipe(Guid.NewGuid(), 1, "UI Fixture", "UI-001", [tool]), null);
                PublishedRecipe secondRecipe = form._recipes.Publish(recipe.Recipe with { Tools = [tool with { Threshold = 80 }] }, null, "ui-test");
                RecipeReviewDialog.VerifyUi(form._recipes, recipe, secondRecipe);
                RequireCheck(true, "配方版本比較及完整參數關鍵字篩選");
                CalibrationModel     calibrationModel     = new(64, 64, 3, 3, 1, [1, 0, 32, 0, 1, 32, 0, 0, 1], new double[5], 0, new double[5]);
                CalibrationSample[]  calibrationSamples   = Enumerable.Range(0, 5).Select(index => new CalibrationSample($"view-{index}.png", Convert.ToHexString(SHA256.HashData([(byte)index])), 0)).ToArray();
                DateTimeOffset       calibrationNow       = DateTimeOffset.UtcNow;
                CalibrationVersion   publishedCalibration = form._calibrations.Publish(Guid.NewGuid(), "UI 綁定測試", session.Username, calibrationNow.AddMinutes(-1), calibrationNow.AddDays(1), calibrationModel, calibrationSamples, new MetricScale(.5, 5, 10, "UI fixture"), new FixtureFrame(10, 20, "UI fixture"));
                CalibrationReference reference            = new(publishedCalibration.Id, publishedCalibration.Version);
                form.LoadRecipe(recipe.Recipe, null);
                form.ApplyCalibrationBinding(reference, publishedCalibration);
                PublishedRecipe bound = form.Bind(RecipeRepository.CreatePreview(form.Snapshot(), null));
                RequireCheck(bound.Recipe.CalibrationReference == reference && bound.Calibration is { } resolved && resolved.Id == reference.Id && resolved.MetricScale == publishedCalibration.MetricScale && form.SelectedCalibration() == reference, "主畫面校正綁定及預覽快照一致");
                form.ApplyCalibrationBinding(null, null);
                RequireCheck(form.Snapshot().CalibrationReference is null && form.Snapshot().Calibration is null && form.SelectedCalibration() is null, "解除校正同步清除參照及內嵌校正");
                string frames = Path.Combine(root, "Fixtures");
                Directory.CreateDirectory(frames);

                for(int i = 0; i < 2; i++)
                {
                    using Bitmap frame = new(64, 64, PixelFormat.Format24bppRgb);

                    using(Graphics graphics = Graphics.FromImage(frame))
                    {
                        graphics.Clear(Color.Black);

                        if(i == 1)
                        {
                            graphics.FillRectangle(Brushes.White, 12, 12, 8, 8);
                            using SolidBrush gray = new(Color.FromArgb(128, 128, 128));
                            graphics.FillRectangle(gray, 40, 34, 8, 8);
                        }
                    }
                    frame.Save(Path.Combine(frames, $"{i + 1:D2}.png"), ImageFormat.Png);
                }
                form.RefreshRecipes();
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

                RunEngineeringDialog(dialog =>
                {
                    Task preview = form.PreviewSelectedAsync(single: false);
                    RequireCheck(form._previewStop.Enabled && !form._engineeringSettingsButton.Enabled, "預覽期間可在設定視窗取消預覽，不會重開設定入口");
                    PumpUntil(() => preview.IsCompleted);
                    preview.GetAwaiter().GetResult();
                    RequireCheck(form._engineResult.Text.Contains("逐步至", StringComparison.Ordinal) && form._engineResult.Text.Contains("NG", StringComparison.Ordinal) && form._results.Count(new ResultRepository.Filter()).Total == 0, "逐步預覽真實判定且不寫入量產歷史");
                    preview = form.PreviewSelectedAsync(single: true);
                    PumpUntil(() => preview.IsCompleted);
                    preview.GetAwaiter().GetResult();
                    RequireCheck(form._engineResult.Text.Contains("單工具", StringComparison.Ordinal) && form._engineResult.Text.Contains("NG", StringComparison.Ordinal) && form._results.Count(new ResultRepository.Filter()).Total == 0, "單工具預覽真實判定且不寫入量產歷史");
                    form._tools[1] = form._tools[1] with { Kind = ToolKind.BlobAnalysis, Threshold = 120, MaxCount = -1, PreprocessingSteps = [new PreprocessingSettings(PreprocessingKind.Gray, 0, 0, 0)], Advanced = new AdvancedLimits(AdvancedMetric.Count, false, 2, 2, 2) };
                    form.RefreshToolGrid(1);
                    RequireCheck(form._toolPreviewStage.Items.Count == 6, "選取量測工具顯示取像原圖、前處理、遮罩、輪廓及最終結果");
                    form._toolPreviewStage.SelectedItem = form._toolPreviewStage.Items.Cast<ToolPreviewChoice>().Single(choice => choice.Name == "候選輪廓");
                    preview                             = form.PreviewSelectedAsync(single: true);
                    PumpUntil(() => preview.IsCompleted);
                    preview.GetAwaiter().GetResult();
                    RequireCheck(form._engineResult.Text.Contains("候選輪廓", StringComparison.Ordinal) && form._engineResult.Text.Contains("數量", StringComparison.Ordinal) && form._results.Count(new ResultRepository.Filter()).Total == 0, "工程階段預覽顯示候選輪廓與同次量測結果且不寫入量產歷史");
                    Snapshot(dialog, "aoi-settings-preview");
                });
                form._tabs.SelectedTab = form._productionPage;
                Application.DoEvents();
                FolderReplayImageSource source = new(frames);
                Task                    batch  = form.RunProductionAsync(recipe, source, source.Paths.ToArray(), "UI", "UI-VERIFY", TimeSpan.FromSeconds(30));
                form._batchPause.PerformClick();

                void PumpUntil(Func<bool> condition)
                {
                    Stopwatch clock = Stopwatch.StartNew();

                    while(!condition())
                    {
                        if(clock.Elapsed > TimeSpan.FromSeconds(45))
                        {
                            throw new TimeoutException("UI 檢測工作逾時。");
                        }
                        Application.DoEvents();
                        Thread.Sleep(10);
                    }
                }

                PumpUntil(() => form._runtime.State == RuntimeState.Paused || batch.IsCompleted);
                RequireCheck(form._runtime.State == RuntimeState.Paused && form._progress.Value == 1, "量產 UI 暫停於第一筆工件完成後的邊界");
                form._batchPause.PerformClick();
                PumpUntil(() => batch.IsCompleted);
                batch.GetAwaiter().GetResult();
                PumpUntil(() => form._job is null);
                ResultRepository.Aggregate counts = form._results.Count(new ResultRepository.Filter(Lot: "UI-VERIFY"));
                RequireCheck(counts.Total                     == 2                             && counts.OK                                                                         == 1   && counts.NG                                                     == 1   && form._progress.Value                                                      == 2 && form._runtime.State == RuntimeState.Ready && form._productionStatus.Text == "NG" && form._systemStatus.Text.Contains("Runtime：Ready", StringComparison.Ordinal), "量產 UI 繼續、原生 OK/NG、真實紀錄、進度及底部機台狀態");
                RequireCheck(form._productionStatus.BackColor == Color.FromArgb(255, 218, 222) && ContrastRatio(form._productionStatus.ForeColor, form._productionStatus.BackColor) >= 4.5 && ContrastRatio(form._footer.ForeColor, form._footer.BackColor) >= 4.5 && ContrastRatio(form._systemStatus.ForeColor, form._systemStatus.BackColor) >= 4.5,                                                                                                                                                                  "量產 NG 以粉紅底顯示，判定與底部訊息文字對比至少 4.5:1");
                int firstGray = FixtureDetailGray(form._productionDetailImage);
                RequireCheck(form._productionFinding is { Enabled: true, SelectedIndex: 0 } && form._productionFinding.Items.Count == 2 && form._productionFinding.SelectedItem!.ToString()!.Contains("UI test · NG", StringComparison.Ordinal) && firstGray is 128 or 255, "生產 NG 自動定位同疊圖工具的第一個缺陷");
                string firstFinding = form._productionDetailHint.Text;
                form._productionFinding.SelectedIndex = 1;
                typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form._productionFinding, [EventArgs.Empty]);
                int secondGray = FixtureDetailGray(form._productionDetailImage);
                RequireCheck(form._productionDetailHint.Text != firstFinding && form._productionFinding.SelectedItem!.ToString()!.Contains("區域 2", StringComparison.Ordinal) && secondGray is 128 or 255 && secondGray != firstGray, "選取第二個缺陷更新右側局部視窗");
                Snapshot(form, "production-completed");
                form._tabs.SelectedTab = form._historyPage;
                Application.DoEvents();
                RequireCheck(form._historyGrid.Rows.Count == 2, "歷史 UI 顯示兩筆真實工件紀錄");

                RequireCheck(form._historyGrid.Rows.Cast<DataGridViewRow>()
                                 .All(row =>
                                 {
                                     DataGridViewCellStyle style = row.Cells[4].InheritedStyle;
                                     return ContrastRatio(style.ForeColor, style.BackColor) >= 4.5 && ContrastRatio(style.SelectionForeColor, style.SelectionBackColor) >= 4.5;
                                 }), "歷史 OK/NG 判定在一般與選中底色上的文字對比至少 4.5:1");
                form._tabs.SelectedTab = form._productionPage;
                InspectionRecord locatedRecord   = form._history.Single(record => record.RequestId    == form._lastProductionRequestId);
                ToolResult       locatedTool     = locatedRecord.Tools.Single(result => result.ToolId == locatedRecord.OverlayToolId);
                Guid             duplicateToolId = Guid.NewGuid();

                InspectionRecord duplicateNameRecord = locatedRecord with
                {
                    Detail = "UI fixture 疊圖：同名工具。", OverlayToolId = duplicateToolId, Tools =
                    [
                        locatedTool with { Name = "同名工具", Findings = [locatedTool.Findings[0]] },
                        locatedTool with { ToolId = duplicateToolId, Name = "同名工具", Findings = [locatedTool.Findings[1]] },
                    ],
                };
                form._productionView.LoadFindings(duplicateNameRecord, overlay: true);
                Finding identifiedRegion = locatedTool.Findings[1];
                RequireCheck(form._productionFinding is { Enabled: true, SelectedIndex: 0 } && form._productionFinding.Items.Count == 1 && form._productionDetailHint.Text == $"({identifiedRegion.X}, {identifiedRegion.Y}) {identifiedRegion.Width} × {identifiedRegion.Height} px", "同名工具依疊圖 Tool ID 定位至正確缺陷區域");
                form._productionView.LoadFindings(duplicateNameRecord with { OverlayToolId = null }, overlay: true);
                RequireCheck(!form._productionFinding.Enabled && form._productionFinding.Items.Count == 0, "舊紀錄缺疊圖 Tool ID 且工具名稱有歧義時保留手動定位");
                form._productionView.LoadFindings(locatedRecord, overlay: true);
                Guid? productionRequestId = form._lastProductionRequestId;
                RequireCheck(form._productionHistoryButton.Enabled && productionRequestId.HasValue, "可開啟最近已保存結果");
                form._productionHistoryButton.PerformClick();
                PumpUntil(() => form._job is null);
                RequireCheck(form._tabs.SelectedTab == form._historyPage && form._historyGrid.Rows.Count == 1 && form._historyGrid.CurrentRow?.Tag is InspectionRecord opened && opened.RequestId == productionRequestId && form._historyFinding is { Enabled: true, SelectedIndex: 0 }, "生產歷史捷徑按 Request ID 精確選取同一筆並定位疊圖缺陷");
                Snapshot(form, "history-completed");
                RequireCheck(form._originalImageButton.CanSelect, "歷史原圖按鈕可操作");
                form._originalImageButton.PerformClick();
                RequireCheck(form._historyImageTitle.Text == "全圖 · 原始影像" && form._historyImage.DisplaySize == new Size(64, 64), "切換歷史原圖並顯示原尺寸影像");
                RequireCheck(!form._historyFinding.Enabled               && form._historyDetailHint.Text   == "點選左圖放大",         "切換原圖清除疊圖定位");
                RequireCheck(form._historyImage.TryImageToClient(new PointF(15, 15), out PointF manualLocation),                "歷史原圖保有影像座標換算");
                Point manualPoint = Point.Round(manualLocation);
                typeof(Control).GetMethod("OnMouseClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form._historyImage, [new MouseEventArgs(MouseButtons.Left, 1, manualPoint.X, manualPoint.Y, 0)]);
                RequireCheck(form._historyDetailHint.Text.StartsWith("手動放大", StringComparison.Ordinal) && FixtureDetailGray(form._historyDetailImage) == 255, "點擊歷史原圖可手動選取局部");
                Task detail = form.LoadHistoryDetailsAsync(showGolden: false);
                PumpUntil(() => detail.IsCompleted);
                detail.GetAwaiter().GetResult();
                RequireCheck(form._historyDetails.Text.Contains(recipe.Hash, StringComparison.Ordinal) && form._historyDetails.Text.Contains("UI Fixture", StringComparison.Ordinal), "讀取當時鎖定的配方版本與雜湊");
                Task replay = form.ReplayHistoryAsync();
                PumpUntil(() => replay.IsCompleted);
                replay.GetAwaiter().GetResult();
                RequireCheck(form._historyDetails.Text.Contains("離線重檢", StringComparison.Ordinal) && form._results.Count(new ResultRepository.Filter()).Total == 2, "歷史原圖重檢且不修改正式結果");
                CameraSettingsStore settingsStore = new(root);
                settingsStore.Save(new CameraSettings("ui-offline-camera", CameraMode.SimulatorFolder, frames, 30000));
                SimulatorCameraDevice simulator = new(settingsStore.Load()!);

                try
                {
                    form._tabs.SelectedTab = form._productionPage;
                    Task simulatedBatch = form.RunProductionAsync(recipe, simulator, [], "SIM", "UI-SIM", TimeSpan.FromSeconds(30));
                    PumpUntil(() => simulatedBatch.IsCompleted);
                    simulatedBatch.GetAwaiter().GetResult();
                    PumpUntil(() => form._job is null);
                    IReadOnlyList<InspectionRecord> simulated = form._results.Query(new ResultRepository.Filter(Lot: "UI-SIM"));
                    RequireCheck(simulated.Count == 2 && simulated.All(record => record.Frame?.CameraId == "ui-offline-camera") && simulated.Count(record => record.Status == InspectionStatus.OK) == 1 && simulated.Count(record => record.Status == InspectionStatus.NG) == 1 && simulator.State == CameraDeviceState.Disconnected, "依相機設定量產模擬、真實識別、正確判定及斷線");
                }
                finally
                {
                    Task dispose = simulator.DisposeAsync().AsTask();
                    PumpUntil(() => dispose.IsCompleted);
                    dispose.GetAwaiter().GetResult();
                }
                FolderReplayImageSource stopSource   = new(frames);
                Task                    stoppedBatch = form.RunProductionAsync(recipe, stopSource, stopSource.Paths.ToArray(), "STOP", "UI-STOP", TimeSpan.FromSeconds(30));
                form._batchPause.PerformClick();
                PumpUntil(() => form._runtime.State == RuntimeState.Paused || stoppedBatch.IsCompleted);
                RequireCheck(form._runtime.State == RuntimeState.Paused && form._batchStop.CanSelect, "批次在工件邊界暫停時可操作底部停止按鈕");
                form._batchStop.PerformClick();
                PumpUntil(() => stoppedBatch.IsCompleted);
                stoppedBatch.GetAwaiter().GetResult();
                RequireCheck(form._results.Count(new ResultRepository.Filter(Lot: "UI-STOP")).Total == 1 && form._batchInfo.Text.StartsWith("批次已停止", StringComparison.Ordinal) && form._runtime.State == RuntimeState.Ready && form._productionStatus.Text == "OK" && form._productionStatus.BackColor == Color.FromArgb(211, 241, 209), "底部停止按鈕保留已保存的判定且停止下一工件");

                // 以目前實際螢幕工作區走各對話框的正式建構流程。
                Rectangle workArea = Screen.FromControl(form).WorkingArea;
                DialogSizing.WorkingAreaOverride = workArea;
                using QuickSetupWizard wizard = new();
                using ToolEditor       editor = new(tool);
                ToolEditor.VerifyCompositeEditors();
                RequireCheck(true, "環形、雙邊緣、輪廓量測固定編輯器往返");
                ToolEditor.VerifyPositionEditors();
                RequireCheck(true, "定位中心標稱與公差固定編輯器往返");
                ToolEditor.VerifyRegistrationEditor();
                RequireCheck(true, "相位與 ECC 配準固定編輯器往返");
                using ToolEditor featureEditor       = new(tool with { Kind = ToolKind.FeatureLocation, Region = null, Feature = new FeatureLocationLimits(new Roi(0, 0, 64, 64), FeatureDetectorKind.Orb, FeatureMatcherKind.BruteForce, 2000, .8, 18, .5, 3) });
                Roi              firstRegion         = new(5, 6, 18, 20);
                Roi              secondRegion        = new(27, 29, 16, 17);
                int              singleRegionPrompts = 0;

                using ToolEditor singleRegionEditor = new(tool with { Region = firstRegion }, confirmSingleRegion: () =>
                {
                    singleRegionPrompts++;
                    return true;
                });
                form._engineImage.InspectionRegions   = [firstRegion, secondRegion];
                form._engineImage.SelectedRegionIndex = 1;
                using ToolEditor              multiRoiEditor = new(tool with { Region = firstRegion, Regions = [firstRegion, secondRegion] }, selectedRegionIndex: form._engineImage.SelectedRegionIndex);
                using ToolEditor              caliperEditor  = new(tool with { Kind = ToolKind.Caliper, Region = firstRegion });
                using CredentialDialog        credentials    = new("UI test", "isolated", true, true);
                using UserManagementDialog    users          = new(security, session);
                using LogViewer               logs           = new(root, _ => true);
                using CalibrationDialog       calibration    = new(root, session.Username);
                using CameraDialog            camera         = new(root, () => true);
                using AiModelDialog           aiModels       = new(root, session.Username, () => true);
                using OcrDataDialog           ocrData        = new(form._ocrData, session.Username, () => true);
                using PlanarCalibrationDialog planar         = new(new PlanarCalibrationRepository(Path.Combine(root,         "PlanarCalibration")), session.Username, 64, 64, PlanarImagePlane.Raw, "UI fixture", authorized: () => true);
                using RetentionDialog         retention      = new(form._results, new RetentionPolicyStore(Path.Combine(root, "Config")), () => true);
                using MesDialog               mes            = new(root, form._results, () => true, (_,                                                                       _, _) => { });
                using LoopbackDialog          tcp            = new(Path.Combine(root, "Recovery", "TCP"), recipe, form._runtime, TimeSpan.FromSeconds(30), () => true, (_,    _, _) => { }, session.Username);
                using ModbusLoopbackDialog    modbus         = new(Path.Combine(root, "Recovery", "Modbus"), recipe, form._runtime, TimeSpan.FromSeconds(30), () => true, (_, _, _) => { }, session.Username);
                using OpcUaLoopbackDialog     opcUa          = new(Path.Combine(root, "Recovery", "OpcUa"), recipe, form._runtime, TimeSpan.FromSeconds(30), () => true, (_,  _, _) => { }, session.Username);
                using MultiCameraGroupDialog  multiCamera    = new(root, form._recipes, session.Username, () => true, () => true, () => true);
                form._tabs.SelectedTab = form._productionPage;
                Application.DoEvents();
                RequireCheck(form._productionActions.Controls.Contains(form._opcUaButton) && form._productionActions.Controls.Contains(form._multiCameraButton) && form._opcUaButton.Visible && form._multiCameraButton.Visible,   "OPC UA 與多相機群組固定主畫面入口");
                RequireCheck(FindControl<Button>(opcUa, "_start") is { Enabled: false }   && FindControl<Button>(opcUa, "_trigger") is { Enabled: false }       && FindControl<Button>(multiCamera, "_run") is { Enabled: false }, "未設定來源時不可啟動 OPC UA 或多相機檢測");
                QualityStatistics.RecipeKey                 recipeKey         = new(recipe.Recipe.Id, recipe.Recipe.Version, recipe.Hash);
                QualityStatistics.ToolKey                   toolKey           = new(recipeKey, tool.Id, tool.Name);
                QualityStatistics.MeasurementKey            firstMeasurement  = new(toolKey, "A 尺寸", "mm");
                QualityStatistics.MeasurementKey            secondMeasurement = new(toolKey, "B 尺寸", "mm");
                QualityStatistics.CapabilitySpecification[] specifications    = new[] { new QualityStatistics.CapabilitySpecification(firstMeasurement, 5, 15, "同一校正條件", false, false, false, null, SubgroupMode.ByLot) };
                using CapabilitySpecificationDialog         capability        = new([firstMeasurement, secondMeasurement], specifications);
                using QualityReportDialog                   quality           = new(form._results.AnalyzeQuality(new ResultRepository.Filter(), TimeZoneInfo.Local), () => true, spcStore: new SpcSettingsStore(Path.Combine(root, "Config", "Spc")), configureAuthorized: () => true, recipeSpcStore: form._capabilitySpecifications);
                using MaintenanceDialog                     maintenance       = new(() => true, _ => "COMPACT removed=0 retained=0", () => "已保護");

                foreach(Form dialog in new Form[] { wizard, editor, featureEditor, credentials, users, logs, calibration, tcp, modbus, quality, camera, aiModels, ocrData, planar, retention, mes, capability, maintenance, opcUa, multiCamera })
                {
                    dialog.CreateControl();
                    RequireCheck(dialog.Controls.Count > 0,                                          dialog.GetType().Name + " 初始化");
                    RequireCheck(dialog.Width <= workArea.Width && dialog.Height <= workArea.Height, $"{dialog.GetType().Name} 於實際工作區 {workArea.Size} 可完整顯示");
                    RequireCheck(dialog.MaximumSize == workArea.Size,                                dialog.GetType().Name + " 不可放大超過工作區");
                    Snapshot(dialog, dialog.GetType().Name);
                }
                DataRootBackupVerification.VerifyUi(root);
                RequireCheck(true, "完整資料根備份管理視窗");
                form.LoadRecipe(new Recipe(Guid.NewGuid(), 1, "Auto draft", "AUTO", [tool]), null);
                RunEngineeringDialog(_ => form._product.Text = "Auto draft saved");

                RunEngineeringDialog(dialog =>
                {
                    RequireCheck(form._dirty && form._product.Text == "Auto draft saved", "關閉並重開工程設定保留未儲存的編輯");
                    form._autoSaveDraft.Checked = true;
                    form._draftEditTimestamp    = Stopwatch.GetTimestamp() - 11 * Stopwatch.Frequency;
                    bool       childBlockedSave = false;
                    using Form child            = new() { ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent };

                    child.Shown += (_, _) => child.BeginInvoke(() =>
                    {
                        form.TryAutoSaveDraft();
                        childBlockedSave   = form._dirty && form._autoSavePending && !form._recipes.HasDraft(form._recipe.Id);
                        child.DialogResult = DialogResult.Cancel;
                    });
                    child.ShowDialog(dialog);
                    RequireCheck(childBlockedSave, "模態子視窗開啟期間暫緩自動草稿保存");
                    RequireCheck(dialog.CanFocus,  "工程設定已顯示且可編輯，無須取得作業系統前景");
                    form.TryAutoSaveDraft();
                    PublishedRecipe autoDraft = form._recipes.LoadDraft(form._recipe.Id);
                    RequireCheck(autoDraft.Recipe.Product == "Auto draft saved" && !form._dirty && form._draftBaselineHash == autoDraft.Hash && !autoDraft.IsPublished && form._engineeringStatus.Text.Contains("已自動儲存", StringComparison.Ordinal), "工程設定自動草稿原子保存及視窗回饋");
                });

                // The isolated editor fixture intentionally exercises unsaved undo/redo.
                // No user draft is present; close without displaying a discard prompt.
                form._dirty = false;
                Queue<Control>    pendingControls = new(multiRoiEditor.Controls.Cast<Control>());
                ListBox?          regionList      = null;
                NumericUpDown?    regionX         = null, regionY = null, regionWidth = null, regionHeight = null;
                Button?           addRegion       = null;
                Button?           removeRegion    = null;
                Button?           moveRegionUp    = null;
                Button?           moveRegionDown  = null;
                FlowLayoutPanel?  regionActions   = null;
                TableLayoutPanel? regionTable     = null;
                ComboBox?         kindList        = null;

                while(pendingControls.TryDequeue(out Control? control))
                {
                    if(control.Name == "_regionList")
                    {
                        regionList = control as ListBox;
                    }

                    if(control.Name == "_x")
                    {
                        regionX = control as NumericUpDown;
                    }

                    if(control.Name == "_y")
                    {
                        regionY = control as NumericUpDown;
                    }

                    if(control.Name == "_width")
                    {
                        regionWidth = control as NumericUpDown;
                    }

                    if(control.Name == "_height")
                    {
                        regionHeight = control as NumericUpDown;
                    }

                    if(control.Name == "_addRegionButton")
                    {
                        addRegion = control as Button;
                    }

                    if(control.Name == "_removeRegionButton")
                    {
                        removeRegion = control as Button;
                    }

                    if(control.Name == "_moveRegionUpButton")
                    {
                        moveRegionUp = control as Button;
                    }

                    if(control.Name == "_moveRegionDownButton")
                    {
                        moveRegionDown = control as Button;
                    }

                    if(control.Name == "_regionActions")
                    {
                        regionActions = control as FlowLayoutPanel;
                    }

                    if(control.Name == "_kind")
                    {
                        kindList = control as ComboBox;
                    }

                    foreach(Control child in control.Controls)
                    {
                        pendingControls.Enqueue(child);
                    }
                }
                regionTable = regionList?.Parent as TableLayoutPanel;
                TabControl parameterTabs       = FindControl<TabControl>(multiRoiEditor, "_parameterTabs");
                string[]   parameterPageNames  = ["_generalPage", "_roiPage", "_preprocessPage", "_thresholdPage", "_measurementPage"];
                string[]   parameterPageLabels = ["工具基本", "ROI", "影像前處理", "二值化", "量測與判定"];
                RequireCheck(parameterTabs.TabPages.Count == parameterPageNames.Length && parameterTabs.TabPages.Cast<TabPage>().Select(page => page.Name).SequenceEqual(parameterPageNames) && parameterTabs.TabPages.Cast<TabPage>().Select(page => page.Text).SequenceEqual(parameterPageLabels) && parameterTabs.SelectedTab?.Name == "_roiPage"     && FindControl<ComboBox>(parameterTabs.TabPages[0], "_kind") == kindList && FindControl<ListBox>(parameterTabs.TabPages[1], "_regionList") == regionList && FindControl<ComboBox>(parameterTabs.TabPages[2], "_preprocessKind") is not null && FindControl<NumericUpDown>(parameterTabs.TabPages[3], "_threshold") is not null && FindControl<NumericUpDown>(parameterTabs.TabPages[3], "_minArea") is not null && FindControl<NumericUpDown>(parameterTabs.TabPages[4], "_maxCount") is not null,                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                           "ToolEditor 工具基本、ROI、影像前處理、二值化、量測與判定為獨立原生頁籤");
                RequireCheck(regionList is { Items.Count: 2, SelectedIndex: 1 }        && regionX is not null                                                                                && regionX.Value                                                                                                                          == secondRegion.X && addRegion is not null                                                 && removeRegion is not null                                                     && moveRegionUp is not null                                                        && moveRegionDown is not null                                                      && kindList is not null                                                          && regionY is not null && regionWidth is not null && regionHeight is not null && regionActions is not null && regionList.AccessibleName == "ROI 清單（最多 64）" && regionX.AccessibleName == "ROI X (px)" && regionY.AccessibleName == "ROI Y (px)" && regionWidth.AccessibleName == "ROI 寬 (px)" && regionHeight.AccessibleName == "ROI 高 (px)" && regionList.TabIndex < regionX.TabIndex && regionX.TabIndex < regionY.TabIndex && regionY.TabIndex < regionWidth.TabIndex && regionWidth.TabIndex < regionHeight.TabIndex && regionHeight.TabIndex < regionActions.TabIndex && addRegion.TabIndex < removeRegion.TabIndex && removeRegion.TabIndex < moveRegionUp.TabIndex && moveRegionUp.TabIndex < moveRegionDown.TabIndex, "ToolEditor 多 ROI 清單、像素單位、無障礙名稱及 Tab 順序");
                SelectToolPage(multiRoiEditor, "_roiPage");
                DialogSizing.Fit(multiRoiEditor, workArea);
                multiRoiEditor.StartPosition = FormStartPosition.Manual;
                multiRoiEditor.Location      = new Point(SystemInformation.VirtualScreen.Right + 64, SystemInformation.VirtualScreen.Top);
                multiRoiEditor.Show();
                Application.DoEvents();
                multiRoiEditor.PerformLayout();

                Control[] multiRegionControls =
                [
                    regionList!, regionX!, regionY!, regionWidth!, regionHeight!,
                    addRegion!, removeRegion!, moveRegionUp!, moveRegionDown!,
                ];
                RequireCheck(TableContainsControls(regionTable!, multiRegionControls), $"{workArea.Size} Bright 多 ROI 清單、座標及操作按鈕不需捲動即可看到");
                Snapshot(multiRoiEditor, "ToolEditor-ROI");
                NumericUpDown thresholdInput = FindControl<NumericUpDown>(multiRoiEditor, "_threshold");
                SelectToolPage(multiRoiEditor, "_thresholdPage");
                thresholdInput.Value = 73;
                RequireCheck(thresholdInput.Visible && !regionList!.Visible, "ToolEditor 二值化頁只顯示門檻設定，不混入 ROI 控件");
                NumericUpDown minimumAreaInput = FindControl<NumericUpDown>(multiRoiEditor, "_minArea");
                minimumAreaInput.Value = 7;
                Snapshot(multiRoiEditor, "ToolEditor-Threshold");
                NumericUpDown maximumCountInput = FindControl<NumericUpDown>(multiRoiEditor, "_maxCount");
                SelectToolPage(multiRoiEditor, "_measurementPage");
                maximumCountInput.Value = 5;

                foreach(string pageName in parameterPageNames.Concat(parameterPageNames.Reverse()))
                {
                    SelectToolPage(multiRoiEditor, pageName);
                }
                SelectToolPage(multiRoiEditor, "_roiPage");
                RequireCheck(regionList is { Items.Count: 2, SelectedIndex: 1 } && regionX!.Value == secondRegion.X && regionY!.Value == secondRegion.Y && regionWidth!.Value == secondRegion.Width && regionHeight!.Value == secondRegion.Height && thresholdInput.Value == 73 && minimumAreaInput.Value == 7 && maximumCountInput.Value == 5 && TableContainsControls(regionTable!, multiRegionControls), "ToolEditor 反覆切換五個頁籤保留 ROI 選取、座標、二值化及量測參數");

                using(ToolEditor preprocessEditor = new(tool with { Kind = ToolKind.Preprocess, Region = firstRegion, Preprocessing = new PreprocessingSettings(PreprocessingKind.GaussianBlur, 1.25, 0, 5) { ApplyToGolden = true } }))
                {
                    SelectToolPage(preprocessEditor, "_preprocessPage");
                    preprocessEditor.StartPosition = FormStartPosition.Manual;
                    preprocessEditor.Location      = multiRoiEditor.Location;
                    preprocessEditor.Show();
                    Application.DoEvents();
                    ComboBox      preprocessKind      = FindControl<ComboBox>(preprocessEditor, "_preprocessKind");
                    NumericUpDown preprocessParameter = FindControl<NumericUpDown>(preprocessEditor, "_preprocessP1");
                    ComboBox      preprocessKernel    = FindControl<ComboBox>(preprocessEditor, "_preprocessKernel");
                    CheckBox      preprocessGolden    = FindControl<CheckBox>(preprocessEditor, "_preprocessGolden");
                    RequireCheck(preprocessKind.Visible && preprocessParameter.Visible && preprocessKernel.Visible && !FindControl<ListBox>(preprocessEditor, "_regionList").Visible && !FindControl<NumericUpDown>(preprocessEditor, "_threshold").Visible, "ToolEditor 影像前處理參數獨立顯示，不混入 ROI 或二值化控件");
                    preprocessParameter.Value     = 1.75m;
                    preprocessKernel.SelectedItem = 7;
                    Snapshot(preprocessEditor, "ToolEditor-Preprocess");

                    foreach(string pageName in parameterPageNames.Concat(parameterPageNames.Reverse()))
                    {
                        SelectToolPage(preprocessEditor, pageName);
                    }
                    SelectToolPage(preprocessEditor, "_preprocessPage");
                    RequireCheck(Equals(preprocessKind.SelectedItem, PreprocessingKind.GaussianBlur) && preprocessParameter.Value == 1.75m && Equals(preprocessKernel.SelectedItem, 7) && preprocessGolden.Checked, "ToolEditor 反覆切換頁籤保留前處理種類、參數、核大小及基準圖設定");
                    SelectToolPage(preprocessEditor, "_roiPage");
                    FindControl<Button>(preprocessEditor, "_ok").PerformClick();
                    RequireCheck(preprocessEditor.DialogResult == DialogResult.OK && preprocessEditor.Value.Region == firstRegion && preprocessEditor.Value.Preprocessing is { Kind: PreprocessingKind.GaussianBlur, Parameter1: 1.75, Parameter2: 0, Kernel: 7, ApplyToGolden: true }, "ToolEditor 從 ROI 頁確認仍完整輸出隱藏頁籤的前處理參數");
                }
                Queue<Control>    caliperControls       = new(caliperEditor.Controls.Cast<Control>());
                List<Control>     caliperRegionControls = new();
                TableLayoutPanel? caliperTable          = null;

                while(caliperControls.TryDequeue(out Control? control))
                {
                    if(control.Name is "_regionList" or "_x" or "_y" or "_width" or "_height" or "_addRegionButton" or "_removeRegionButton" or "_moveRegionUpButton" or "_moveRegionDownButton")
                    {
                        caliperRegionControls.Add(control);
                    }

                    if(control.Name == "_regionList")
                    {
                        caliperTable = control.Parent as TableLayoutPanel;
                    }

                    foreach(Control child in control.Controls)
                    {
                        caliperControls.Enqueue(child);
                    }
                }
                SelectToolPage(caliperEditor, "_roiPage");
                DialogSizing.Fit(caliperEditor, workArea);
                caliperEditor.StartPosition = FormStartPosition.Manual;
                caliperEditor.Location      = new Point(SystemInformation.VirtualScreen.Right + 64, SystemInformation.VirtualScreen.Top);
                caliperEditor.Show();
                Application.DoEvents();
                caliperEditor.PerformLayout();
                RequireCheck(caliperRegionControls.Count == 9 && TableContainsControls(caliperTable!, caliperRegionControls.ToArray()), $"{workArea.Size} Caliper ROI 清單、座標及操作按鈕不需捲動即可看到");
                caliperEditor.Hide();
                ListBox   singleRegionList = FindControl<ListBox>(singleRegionEditor, "_regionList");
                Button?   singleAddRegion  = FindControl<Button>(singleRegionEditor, "_addRegionButton");
                ComboBox? singleKindList   = FindControl<ComboBox>(singleRegionEditor, "_kind");
                SelectToolPage(singleRegionEditor, "_roiPage");
                RequireCheck(singleRegionList is { Items.Count: 1 } && singleAddRegion?.Enabled == true && singleKindList is not null, "ToolEditor Bright 單 ROI 可新增");
                ListBox  verifiedSingleRegionList = singleRegionList!;
                Button   verifiedSingleAddRegion  = singleAddRegion!;
                ComboBox verifiedSingleKindList   = singleKindList!;
                SelectToolPage(singleRegionEditor, "_generalPage");
                verifiedSingleKindList.SelectedItem = ToolKind.Caliper;
                SelectToolPage(singleRegionEditor, "_roiPage");
                RequireCheck(!verifiedSingleAddRegion.Enabled && verifiedSingleRegionList.Items.Count == 1 && singleRegionPrompts == 0, "ToolEditor Caliper 單 ROI 不詢問且停用新增");
                SelectToolPage(singleRegionEditor, "_generalPage");
                verifiedSingleKindList.SelectedItem = ToolKind.Bright;
                verifiedSingleKindList.SelectedItem = ToolKind.TemplateLocation;
                SelectToolPage(singleRegionEditor, "_roiPage");
                RequireCheck(!verifiedSingleAddRegion.Enabled && verifiedSingleRegionList.Items.Count == 1 && singleRegionPrompts == 0, "ToolEditor TemplateLocation 單 ROI 不詢問且停用新增");
                SelectToolPage(singleRegionEditor, "_generalPage");
                verifiedSingleKindList.SelectedItem = ToolKind.Bright;
                SelectToolPage(singleRegionEditor, "_roiPage");
                RequireCheck(verifiedSingleAddRegion.Enabled && verifiedSingleRegionList.Items.Count == 1 && singleRegionPrompts == 0, "ToolEditor 切回 Bright 復原新增狀態");
                int wholeImagePrompts = 0;

                using ToolEditor wholeImageEditor = new(tool, confirmSingleRegion: () =>
                {
                    wholeImagePrompts++;
                    return true;
                });
                ComboBox wholeKindList   = FindControl<ComboBox>(wholeImageEditor, "_kind");
                ListBox  wholeRegionList = FindControl<ListBox>(wholeImageEditor, "_regionList");
                CheckBox wholeImageCheck = FindControl<CheckBox>(wholeImageEditor, "_wholeImage");
                SelectToolPage(wholeImageEditor, "_generalPage");
                wholeKindList.SelectedItem = ToolKind.Caliper;
                wholeKindList.SelectedItem = ToolKind.TemplateLocation;
                SelectToolPage(wholeImageEditor, "_roiPage");
                RequireCheck(wholeImagePrompts == 0 && wholeImageCheck.Checked && wholeRegionList.Items.Count == 0, "ToolEditor 全圖切換至 Caliper／TemplateLocation 不詢問且保留全圖");

                foreach(ToolKind restrictedKind in new[] { ToolKind.Caliper, ToolKind.TemplateLocation })
                {
                    int yesPrompts = 0;

                    using ToolEditor yesEditor = new(tool with { Region = firstRegion, Regions = [firstRegion, secondRegion] }, selectedRegionIndex: 1, confirmSingleRegion: () =>
                    {
                        yesPrompts++;
                        return true;
                    });
                    ComboBox      yesKind = FindControl<ComboBox>(yesEditor, "_kind");
                    ListBox       yesList = FindControl<ListBox>(yesEditor, "_regionList");
                    NumericUpDown yesX    = FindControl<NumericUpDown>(yesEditor, "_x");
                    SelectToolPage(yesEditor, "_generalPage");
                    yesKind.SelectedItem = restrictedKind;
                    SelectToolPage(yesEditor, "_roiPage");
                    RequireCheck(yesPrompts == 1 && Equals(yesKind.SelectedItem, restrictedKind) && yesList.Items.Count == 1 && yesList.SelectedIndex == 0 && yesX.Value == secondRegion.X, $"ToolEditor {restrictedKind} Yes 保留選取 ROI 並同步清單座標");

                    if(restrictedKind == ToolKind.TemplateLocation)
                    {
                        // 使用保留搜尋 ROI 內的有效模板尺寸，避免預設 64×64 超出檢區。
                        FindControl<NumericUpDown>(yesEditor, "_referenceWidth").Value  = secondRegion.Width;
                        FindControl<NumericUpDown>(yesEditor, "_referenceHeight").Value = secondRegion.Height;
                    }
                    yesEditor.StartPosition = FormStartPosition.Manual;
                    yesEditor.Location      = new Point(SystemInformation.VirtualScreen.Right + 64, SystemInformation.VirtualScreen.Top);
                    yesEditor.Show();
                    Application.DoEvents();
                    FindControl<Button>(yesEditor, "_ok").PerformClick();
                    RequireCheck(yesEditor.DialogResult == DialogResult.OK && yesEditor.Value.Region == secondRegion && yesEditor.Value.Regions is null, $"ToolEditor {restrictedKind} Yes Accept 僅輸出保留 ROI 且 Regions 為 null");
                    yesEditor.Hide();
                    int noPrompts = 0;

                    using ToolEditor noEditor = new(tool with { Region = firstRegion, Regions = [firstRegion, secondRegion] }, selectedRegionIndex: 1, confirmSingleRegion: () =>
                    {
                        noPrompts++;
                        return false;
                    });
                    ComboBox      noKind = FindControl<ComboBox>(noEditor, "_kind");
                    ListBox       noList = FindControl<ListBox>(noEditor, "_regionList");
                    NumericUpDown noX    = FindControl<NumericUpDown>(noEditor, "_x");
                    SelectToolPage(noEditor, "_generalPage");
                    noKind.SelectedItem = restrictedKind;
                    SelectToolPage(noEditor, "_roiPage");
                    RequireCheck(noPrompts == 1 && Equals(noKind.SelectedItem, ToolKind.Bright) && noList.Items.Count == 2 && noList.SelectedIndex == 1 && noX.Value == secondRegion.X, $"ToolEditor {restrictedKind} No 還原原類型並保留多 ROI");
                }
                SelectToolPage(multiRoiEditor, "_roiPage");
                regionList!.SelectedIndex = 1;
                RequireCheck(regionX!.Value == secondRegion.X, "ToolEditor 選取 ROI 時座標欄位同步");
                regionList.SelectedIndex = 0;
                moveRegionDown!.PerformClick();
                RequireCheck(regionList.SelectedIndex == 1 && regionX.Value == firstRegion.X, "ToolEditor 下移 ROI 並同步座標");
                addRegion!.PerformClick();
                RequireCheck(regionList.Items.Count == 3 && regionList.SelectedIndex == 2, "ToolEditor 新增 ROI 並選取新增項目");
                removeRegion!.PerformClick();
                RequireCheck(regionList.Items.Count == 2 && regionList.SelectedIndex == 1, "ToolEditor 刪除 ROI 並選取相鄰項目");
                Snapshot(multiRoiEditor, "ToolEditor-multi-roi-selected-2");
                FindControl<Button>(multiRoiEditor, "_ok").PerformClick();
                RequireCheck(multiRoiEditor.DialogResult == DialogResult.OK && multiRoiEditor.Value.Regions is { Count: 2 } savedRegions && savedRegions[0] == secondRegion && savedRegions[1] == firstRegion && multiRoiEditor.Value.Threshold == 73 && multiRoiEditor.Value.MinArea == 7 && multiRoiEditor.Value.MaxCount == 5, "ToolEditor 從 ROI 頁確認完整保留 ROI 排序及隱藏頁籤的二值化與量測參數");
                multiRoiEditor.Hide();
                form._tools.Clear();
                InspectionTool engineMultiRoiTool = tool with { Name = "UI multi ROI", Region = firstRegion, Regions = [firstRegion, secondRegion] };
                form._tools.Add(engineMultiRoiTool);
                form.RefreshToolGrid(0);
                form._engineImage.SelectedRegionIndex = 1;
                Bitmap engineImage = new(240, 180, PixelFormat.Format24bppRgb);

                using(Graphics graphics = Graphics.FromImage(engineImage))
                {
                    graphics.Clear(Color.FromArgb(44, 55, 67));
                    graphics.FillRectangle(Brushes.SteelBlue, 100, 40, 45, 55);
                }
                form._engineImage.SetImage(engineImage);
                form._engineViews.SelectedTab = form._sourcePage;
                form.WindowState              = FormWindowState.Normal;
                form.Size                     = workArea.Size;

                RunEngineeringDialog(dialog =>
                {
                    RequireCheck(form._engineImage.InspectionRegions.Count == 2 && form._engineImage.SelectedRegionIndex == 1 && Equals(form._toolGrid.Rows[0].Cells[4].Value, "2 個 ROI"), "工程設定重開後保留第 2 個高亮 ROI 與 2 個 ROI 工具摘要");
                    Snapshot(dialog, "actual-screen-engineering-settings-multi-roi");
                });
                RequireCheck(FindControl<TextBox>(maintenance, "_auditProtectionStatus").ReadOnly, "稽核保護狀態唯讀");
                Snapshot(maintenance, "MaintenanceDialog-audit");

                // 上限必須同時約束尺寸與最小尺寸；表單移動後改以其所在螢幕的工作區重新設上限。
                using Form oversized = new() { Size = new Size(1200, 900), MinimumSize = new Size(1100, 800) };
                DialogSizing.Fit(oversized, new Rectangle(0, 0, 1000, 700));
                Size fitted = new(1000 - 48, 700 - 48);
                RequireCheck(oversized.MaximumSize == new Size(1000, 700) && oversized.Size == fitted && oversized.MinimumSize == fitted, "DialogSizing 初始尺寸、最小尺寸與放大上限皆受工作區約束");
                DialogSizing.Cap(oversized, new Rectangle(0, 0, 900, 600));
                RequireCheck(oversized.MaximumSize == new Size(900, 600) && oversized.Size == new Size(900, 600) && oversized.MinimumSize == new Size(900, 600), "DialogSizing 較小工作區同時縮小尺寸與最小尺寸");
                oversized.Location = new Point(5, 5);
                RequireCheck(oversized.MaximumSize == workArea.Size && oversized.Size == new Size(900, 600), "DialogSizing 於表單移動後依工作區重設上限且不放大表單");
                DialogSizing.WorkingAreaOverride = null;

                RunEngineeringDialog(_ =>
                {
                    security.Logout(session);
                    form.CheckSession();
                    RequireCheck(form._session is { Role: SecurityRole.Operator } && !form._engineeringSettingsButton.Visible && form._engineeringDialog.DialogResult == DialogResult.Cancel, "設定中登入失效時切回 user 並關閉工程設定");
                });
                form.Close();
                report.WriteLine("DPI=" + form.DeviceDpi + "; screenshots=" + root);
                report.WriteLine("NOT_RUN Visual Studio Designer、現場螢幕與跨螢幕 DPI 人工驗收、所有人工操作與設備測試");
                return 0;
            }
            catch(Exception ex)
            {
                report.WriteLine("FAIL " + ex);
                return 1;
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
                WindowsFormsSynchronizationContext.AutoInstall = autoInstall;
            }
        }

        /// <summary>切換工具編輯器的實際頁籤並完成版面配置，讓驗證走可見控件的操作流程。</summary>
        private static void SelectToolPage(ToolEditor editor, string pageName)
        {
            TabControl tabs = FindControl<TabControl>(editor, "_parameterTabs");
            tabs.SelectedTab = FindControl<TabPage>(editor, pageName);
            editor.PerformLayout();
            Application.DoEvents();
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
            Queue<Control> pending = new(parent.Controls.Cast<Control>());

            while(pending.TryDequeue(out Control? control))
            {
                if(control.Name == name && control is T match)
                {
                    return match;
                }

                foreach(Control child in control.Controls)
                {
                    pending.Enqueue(child);
                }
            }
            throw new InvalidDataException($"找不到 UI 驗證控件：{name}");
        }
    }
}
