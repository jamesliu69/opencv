namespace VisionPro
{
    internal sealed partial class MainForm
    {
        /// <summary>記住階段選單所屬工具，讓同工具的版面及狀態更新保留選取。</summary>
        private Guid? _previewChoicesTool;

        /// <summary>依所選工具的設定列出可實際取得的前處理、分割及最終結果。</summary>
        private void RefreshToolPreviewChoices(InspectionTool? tool)
        {
            var items = new List<ToolPreviewChoice> { new("最終結果") };

            if(tool is { Enabled: true })
            {
                items.Add(new ToolPreviewChoice("取像原圖", new ToolStagePreview(null, null, Original: true)));

                if(tool.PreprocessingSteps is { } steps)
                {
                    for(int index = 0; index < steps.Length; index++)
                    {
                        items.Add(new ToolPreviewChoice($"前處理 {index + 1} · {PreprocessingRules.Describe(steps[index].Kind).Name}", new ToolStagePreview(index, null)));
                    }
                }

                if(AdvancedToolRules.SupportsSegmentationPreview(tool))
                {
                    items.Add(new ToolPreviewChoice("二值遮罩",   new ToolStagePreview(null, SegmentationPreviewStage.BinaryMask)));
                    items.Add(new ToolPreviewChoice("候選篩選遮罩", new ToolStagePreview(null, SegmentationPreviewStage.FilteredMask)));
                    items.Add(new ToolPreviewChoice("候選輪廓",   new ToolStagePreview(null, SegmentationPreviewStage.FilteredContours)));
                }
            }
            bool sameTool = tool?.Id == _previewChoicesTool;

            if(sameTool && items.SequenceEqual(_toolPreviewStage.Items.Cast<ToolPreviewChoice>()))
            {
                return;
            }
            ToolPreviewChoice? prior = sameTool ? _toolPreviewStage.SelectedItem as ToolPreviewChoice : null;
            _previewChoicesTool = tool?.Id;
            _toolPreviewStage.BeginUpdate();

            try
            {
                _toolPreviewStage.Items.Clear();
                _toolPreviewStage.Items.AddRange(items.ToArray());
                _toolPreviewStage.SelectedIndex = prior is null ? 0 : Math.Max(0, items.IndexOf(prior));
            }
            finally
            {
                _toolPreviewStage.EndUpdate();
            }
        }

        /// <summary>連結階段選單的名稱與 Runtime 預覽要求。</summary>
        private sealed record ToolPreviewChoice(string Name, ToolStagePreview? Stage = null)
        {
            /// <summary>回傳階段下拉選單顯示的名稱。</summary>
            public override string ToString() => Name;
        }
    }
}
