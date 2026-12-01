using System.Globalization;
using System.Reflection;
using System.Xml;
using static VisionPro.QualityStatistics;

namespace VisionPro
{
    internal static class SpcSettingsVerification
    {
        internal static void Run(string root)
        {
            string         path          = Path.Combine(root, "spc-settings-" + Guid.NewGuid().ToString("N"));
            var            store         = new SpcSettingsStore(path);
            var            key           = new MeasurementKey(new ToolKey(new RecipeKey(Guid.NewGuid(), 1, "hash1"), Guid.NewGuid(), "長度工具\r\n<測試>"), "長度", "mm");
            DateTimeOffset start         = new(2026, 11, 29, 8, 0, 0, TimeSpan.FromHours(8));
            var            records       = Enumerable.Range(0, 200).Select(i => Record(key, start.AddMinutes(i), i)).ToArray();
            var            groups        = records.Select((r, i) => (r.RequestId, Group: $"G{i / 4:D2}")).ToDictionary(x => x.RequestId, x => x.Group);
            var            specification = new CapabilitySpecification(key, 5.25, 15.75, "同一校正工站\r\n每組 4 件，批次確認 & 實際工件指派。", true, true, true, groups, SubgroupMode.Explicit);
            Require(store.Load(key) is null, "新 SPC 特徵應沒有設定");
            var culture = CultureInfo.CurrentCulture;

            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                var saved  = store.Save(specification, null);
                var loaded = new SpcSettingsStore(path).Load(key)!;
                Require(saved.Revision == loaded.Revision && loaded.Specification.Key == key && loaded.Specification.LowerLimit == 5.25 && loaded.Specification.UpperLimit == 15.75 && loaded.Specification.MeasurementConditions == specification.MeasurementConditions && loaded.Specification.Subgroups!.OrderBy(x => x.Key).SequenceEqual(groups.OrderBy(x => x.Key)), "SPC XML 往返或數值/文字/識別遺失");
                string actual = Directory.GetFiles(path, "*.xml").Single();
                Require(File.ReadAllText(actual).Contains("5.25"), "XML 非 InvariantCulture");
                var v2        = key with { Tool = key.Tool with { Recipe = key.Tool.Recipe with { RecipeVersion = 2 } } };
                var otherUnit = key with { Unit = "px" };
                var otherHash = key with { Tool = key.Tool with { Recipe = key.Tool.Recipe with { RecipeHash = "hash2" } } };
                Require(store.Load(v2) is null && store.Load(otherUnit) is null && store.Load(otherHash) is null, "SPC 設定跨版本、單位或雜湊誤用");
                store.Save(specification with { Key = v2 }, null);
                var filtered = Analyze(records.Take(100), TimeZoneInfo.Utc);
                Require(filtered.SpcSamples[key].Count == 100 && filtered.SpcSamples[key].First().Serial == "SN0", "篩選快照缺少原始 RequestId/量測值/序號");
                var report = store.Apply(filtered);
                Require(report.Measurements.Count == 1 && report.Capabilities.Count == 1 && report.Capabilities.Single().Cpk is not null && report.Capabilities.Single().SubgroupCount == 25 && report.Totals.Total == 100, "完整子組篩選未正確套用 SPC 或混入其他 Recipe");
                var split = store.Apply(Analyze(records.Where((_, i) => i % 4 < 2), TimeZoneInfo.Utc));
                Require(split.Capabilities.Single().Cpk is null && split.Capabilities.Single().UnavailableReason!.Contains("切割", StringComparison.Ordinal), "篩選切割合理子組仍產生能力指標");
                var empty = store.Apply(Analyze([], TimeZoneInfo.Utc));
                Require(empty.Capabilities.Count == 0, "空篩選被其他特徵設定污染");
                var missing = store.Apply(Analyze(records.Take(100).Append(Record(key, start.AddDays(1), 200)), TimeZoneInfo.Utc));
                Require(missing.Capabilities.Single().UnavailableReason!.Contains("子組", StringComparison.Ordinal), "尚未指派新工件被自動分組");
                Reject(() => store.Save(specification with { LowerLimit = 20 },                                                             loaded.Revision));
                Reject(() => store.Save(specification with { UpperLimit = double.NaN },                                                     loaded.Revision));
                Reject(() => store.Save(specification with { MeasurementConditions = "" },                                                  loaded.Revision));
                Reject(() => store.Save(specification with { Subgroups = records.Take(11).ToDictionary(x => x.RequestId, _ => "too big") }, loaded.Revision));
                var updated = store.Save(specification with { ProcessStable = false }, loaded.Revision);
                Reject(() => store.Save(specification, loaded.Revision)); // optimistic concurrency
                Require(updated.Revision != loaded.Revision && Directory.GetFiles(path, "*.xml.bak").Length == 1 && store.Apply(filtered).Capabilities.Single().Cpk is null, "修訂、備份或確認狀態未正確保存");
                byte[] original = File.ReadAllBytes(actual);

                try
                {
                    File.WriteAllText(actual, File.ReadAllText(actual).Replace("5.25", "5.5", StringComparison.Ordinal));
                    Reject(() => store.Load(key));
                    File.WriteAllText(actual, "<!DOCTYPE SpcSettings [<!ENTITY ext SYSTEM 'file:///C:/Windows/win.ini'>]><SpcSettings>&ext;</SpcSettings>");
                    Reject(() => store.Load(key));
                }
                finally
                {
                    File.WriteAllBytes(actual, original);
                }
                Require(store.Load(key)!.Revision == updated.Revision, "還原設定讀取錯誤");
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }
            Console.WriteLine("PASS SPC settings: XML integrity, exact identity, revisions, filtered subgroup completeness, missing groups, validation");
        }

        // STA 初始化，不顯示實際視窗；檢查固定控件與資料繪製。
        internal static void VerifyUi(string root)
        {
            var  key     = new MeasurementKey(new ToolKey(new RecipeKey(Guid.NewGuid(), 1, "test-hash"), Guid.NewGuid(), "工具"), "長度", "mm");
            var  report  = Analyze([Record(key, DateTimeOffset.UtcNow, 0), Record(key, DateTimeOffset.UtcNow.AddMinutes(1), 1)], TimeZoneInfo.Utc);
            var  store   = new SpcSettingsStore(Path.Combine(root, "spc-ui-" + Guid.NewGuid().ToString("N")));
            Guid outside = Guid.NewGuid();
            store.Save(new CapabilitySpecification(key, 5, 15, "既有量測條件", false, false, false, new Dictionary<Guid, string> { [outside] = "outside" }, SubgroupMode.Explicit), null);
            using var dialog = new SpcSettingsDialog(key, report.SpcSamples[key], store, () => true, null);
            dialog.CreateControl();
            dialog.PerformLayout();
            var grid = (DataGridView)dialog.Controls.Find("_samplesGrid", true).Single();
            Require(grid.RowCount == 2 && Equals(grid.Rows[0].Cells[1].Value, "SN0"), "SPC 工件表未呈現快照");

            using(var bitmap = new Bitmap(dialog.Width, dialog.Height))
                dialog.DrawToBitmap(bitmap, dialog.ClientRectangle);
            grid.ClearSelection();
            grid.Rows[0].Selected                                = true;
            grid.Rows[1].Selected                                = true;
            dialog.Controls.Find("_groupId", true).Single().Text = "group1";
            InvokeClick(dialog, "AssignClicked");
            Require(Equals(grid.Rows[0].Cells[4].Value, "group1") && Equals(grid.Rows[1].Cells[4].Value, "group1"), "實際設定視窗未指派選取工件");
            ((CheckBox)dialog.Controls.Find("_confirmed",    true).Single()).Checked = true;
            ((CheckBox)dialog.Controls.Find("_stable",       true).Single()).Checked = true;
            ((CheckBox)dialog.Controls.Find("_distribution", true).Single()).Checked = true;
            InvokeClick(dialog, "SaveClicked");
            var settings = store.Load(key)!.Specification;
            Require(dialog.Saved && settings.Subgroups!.Count == 3 && settings.Subgroups[outside] == "outside" && report.SpcSamples[key].All(x => settings.Subgroups[x.RequestId] == "group1") && settings.ConditionsConfirmed && settings.ProcessStable && settings.DistributionSuitable, "實際 UI 儲存遺失既有篩選外指派或確認狀態");
            using var reportDialog = new QualityReportDialog(store.Apply(report), () => true, spcStore: store, configureAuthorized: () => false);
            reportDialog.CreateControl();
            reportDialog.PerformLayout();
            var tabs = (TabControl)reportDialog.Controls.Find("_tabs", true).Single();
            tabs.SelectedIndex = 3;
            var button = (Button)reportDialog.Controls.Find("_configureSpc", true).Single();
            Require(!button.Enabled, "View-only 角色可設定 SPC");
            using var editableReport = new QualityReportDialog(store.Apply(report), () => true, spcStore: store, configureAuthorized: () => true);
            editableReport.CreateControl();
            editableReport.PerformLayout();
            ((TabControl)editableReport.Controls.Find("_tabs",                                 true).Single()).SelectedIndex = 3;
            var capabilityGrid = (DataGridView)editableReport.Controls.Find("_capabilityGrid", true).Single();
            capabilityGrid.CurrentCell = capabilityGrid.Rows[0].Cells[3];
            Require(editableReport.Controls.Find("_configureSpc", true).Single().Enabled, "授權工程師無法開啟設定");
            QualityStatisticsVerification.VerifyTrendUi();
            Reject(() => new SpcSettingsDialog(key, report.SpcSamples[key], store, () => false, null));
            Console.WriteLine("PASS SPC settings UI: STA initialization, virtual sample grid, draw, configuration permission");
        }

        private static void InvokeClick(Form dialog, string method) => dialog.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, [null, EventArgs.Empty]);

        private static InspectionRecord Record(MeasurementKey key, DateTimeOffset time, int i) => new(Guid.NewGuid(), $"SN{i}", "LOT", time, key.Tool.Recipe.RecipeId, key.Tool.Recipe.RecipeVersion, key.Tool.Recipe.RecipeHash, "offline.png", "", InspectionStatus.OK, 1, "", [new ToolResult(key.Tool.ToolId, key.Tool.ToolName, InspectionStatus.OK, 1, "", []) { Measurements = [new ImageMeasurement(key.Measurement, i % 4 < 2 ? 9 : 11, key.Unit)] }]);

        private static void Reject(Action action)
        {
            try
            {
                action();
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or InvalidOperationException or XmlException or UnauthorizedAccessException)
            {
                return;
            }
            throw new InvalidOperationException("無效 SPC 操作未拒絕。");
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}
