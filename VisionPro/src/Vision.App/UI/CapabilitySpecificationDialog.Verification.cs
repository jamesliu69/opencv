namespace VisionPro
{
    internal sealed partial class CapabilitySpecificationDialog
    {
        /// <summary>不顯示視窗地驗證主從編輯、未勾選預設、回傳與非法規格拒絕。</summary>
        internal static bool VerifyInputs()
        {
            var       recipe  = new QualityStatistics.RecipeKey(Guid.NewGuid(), 1, "ui-test-hash");
            var       first   = new QualityStatistics.MeasurementKey(new QualityStatistics.ToolKey(recipe, Guid.NewGuid(), "量測工具 A"), "長度", "mm");
            var       second  = new QualityStatistics.MeasurementKey(new QualityStatistics.ToolKey(recipe, Guid.NewGuid(), "量測工具 B"), "寬度", "mm");
            var       current = new QualityStatistics.CapabilitySpecification(first, 5, 15, "同一校正條件", false, false, false, null, SubgroupMode.ByLot);
            using var dialog  = new CapabilitySpecificationDialog([first, second], [current]);
            var       widths  = dialog.MeasurementListWidths();
            Require(widths.ColumnsWidth              <= widths.VisibleWidth,                                           "量測清單出現水平捲軸。");
            Require(dialog._measurements.Items.Count == 2,                                                             "量測清單未依傳入項目建立。");
            Require(dialog._ok.Text.Length > 0 && dialog._measurementColumn.Text.Length > 0 && dialog.Text.Length > 0, "SPC 對話框 .resx 資源未載入。");
            dialog.LoadEditor(first);
            dialog._lowerLimit.Text = "6";
            dialog._upperLimit.Text = "14";
            dialog.SaveCurrentEditor();
            dialog.LoadEditor(second);
            Require(dialog._lowerLimit.Text.Length == 0 && dialog._upperLimit.Text.Length == 0 && !dialog._conditionsConfirmed.Checked && !dialog._processStable.Checked && !dialog._distributionSuitable.Checked && dialog._noSubgroups.Checked, "新量測項目應使用獨立欄位狀態且確認旗標預設未勾選。");
            dialog._lowerLimit.Text              = "7";
            dialog._upperLimit.Text              = "13";
            dialog._conditions.Text              = "固定條件";
            dialog._conditionsConfirmed.Checked  = true;
            dialog._processStable.Checked        = true;
            dialog._distributionSuitable.Checked = true;
            dialog.SaveCurrentEditor();
            dialog.LoadEditor(first);
            Require(dialog._lowerLimit.Text == "6"                                              && dialog._upperLimit.Text == "14" && !dialog._conditionsConfirmed.Checked                       && dialog._byLot.Checked,                                                                                                              "切換量測項目後應還原各自的規格與確認狀態。");
            Require(dialog.TryBuildSpecifications(out var specifications, out var _, out var _) && specifications.Count    == 2    && specifications.Single(x => x.Key == first).LowerLimit == 6 && !specifications.Single(x => x.Key == first).ConditionsConfirmed && specifications.Single(x => x.Key == second).ConditionsConfirmed, "編輯器未回傳所有量測項目或狀態錯置。");
            dialog._lowerLimit.Text = "15";
            dialog._upperLimit.Text = "5";
            Require(!dialog.TryBuildSpecifications(out var _, out var _, out var _), "LSL 大於 USL 未被拒絕。");
            return true;
        }

        /// <summary>回報量測清單的欄寬與可視寬度，供 UI 驗證確認不出現水平捲軸。</summary>
        internal (int ColumnsWidth, int VisibleWidth) MeasurementListWidths() => (_measurementColumn.Width, _measurements.ClientSize.Width);

        /// <summary>在任一編輯狀態驗證失敗時提供具體差異。</summary>
        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}
