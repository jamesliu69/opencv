using System;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using VisionPro.Security;
using VisionPro.UI;

namespace VisionPro;

internal sealed partial class MainForm
{
    /// <summary>提供工作台固定文案，動態工具與選取狀態仍由既有配方及工具表格管理。</summary>
    private readonly ComponentResourceManager _workspaceResources = new(typeof(MainForm));
    /// <summary>避免樹狀導覽與工具表格互相回寫同一次選取事件。</summary>
    private bool _syncingWorkspace;
    /// <summary>等待工具表格重建完成，才把實際選取移交給屬性編輯器。</summary>
    private bool _refreshingWorkspaceTools;
    /// <summary>保存目前工程草稿的最近一次預覽結果，供選取工具顯示實測值。</summary>
    private InspectionRecord? _workspacePreviewRecord;

    /// <summary>以工具 Guid 重建專案導覽，節點僅參照既有工具，不保存第二份配方資料。</summary>
    private void RefreshWorkspaceTree()
    {
        _syncingWorkspace = true;
        _workspaceTree.BeginUpdate();
        try
        {
            _workspaceTree.Nodes.Clear();
            var project = _workspaceTree.Nodes.Add("project", "");
            var recipe = project.Nodes.Add("recipe", "");
            project.Nodes.Add("source", "");
            project.Nodes.Add("calibration", "");
            var flow = recipe.Nodes.Add("flow", _toolTitle.Text);
            for (int index = 0; index < _tools.Count; index++)
            {
                var tool = _tools[index];
                var node = flow.Nodes.Add(tool.Id.ToString("N"), $"{index + 1:00}  {tool.Name}");
                node.Tag = tool.Id;
                node.ForeColor = tool.Enabled ? _workspaceTree.ForeColor : Color.FromArgb(133, 148, 163);
            }
            project.Expand();
            recipe.Expand();
            flow.Expand();
            SyncWorkspaceLabels();
        }
        finally
        {
            _workspaceTree.EndUpdate();
            _syncingWorkspace = false;
        }
        SyncWorkspaceSelection();
    }

    /// <summary>從目前表單值更新專案、版本、來源與校正節點，呈現實際離線狀態。</summary>
    private void SyncWorkspaceLabels()
    {
        if (_workspaceTree.Nodes.Count == 0) return;
        var project = _workspaceTree.Nodes[0];
        project.Text = string.IsNullOrWhiteSpace(_product.Text)
            ? _workspaceResources.GetString("_workspaceUnnamedProject.Text")! : _product.Text.Trim();
        project.Nodes["recipe"]!.Text = _version.Text;
        project.Nodes["source"]!.Text = _previewSource is null
            ? _workspaceResources.GetString("_workspaceOfflineSource.Text")! : Path.GetFileName(_previewSource);
        project.Nodes["calibration"]!.Text = string.Format(CultureInfo.CurrentCulture,
            _workspaceResources.GetString("_workspaceCalibration.Format")!, _calibrationReference.Text);
    }

    /// <summary>讓專案樹與右側摘要跟隨既有工具表格的選取及顯示值。</summary>
    private void SyncWorkspaceSelection()
    {
        if (_syncingWorkspace) return;
        _syncingWorkspace = true;
        try
        {
            SyncWorkspaceLabels();
            int index = SelectedToolIndex();
            bool selected = index >= 0 && index < _tools.Count;
            _workspaceSelectedTool.Text = selected ? _tools[index].Name :
                _workspaceResources.GetString("_workspaceNoTool.Text");
            _workspacePropertiesTitle.Visible = !selected;
            _workspaceToolSummary.Visible = !selected;
            _workspaceToolSummary.Text = _workspaceResources.GetString("_workspaceEmptySummary.Text");
            SyncWorkspaceInspector(selected ? _tools[index] : null);
            UpdateWorkspaceMeasurement(selected ? _tools[index] : null);
            if (selected)
            {
                var node = _workspaceTree.Nodes.Find(_tools[index].Id.ToString("N"), true).FirstOrDefault();
                if (node is not null && _workspaceTree.SelectedNode != node)
                {
                    _workspaceTree.SelectedNode = node;
                    node.EnsureVisible();
                }
            }
        }
        finally { _syncingWorkspace = false; }
    }

    /// <summary>將導覽所選工具 Guid 解析回原有工具索引，沿用畫布與編輯流程。</summary>
    private void WorkspaceTree_AfterSelect(object? sender, TreeViewEventArgs e)
    {
        if (_syncingWorkspace || e.Node?.Tag is not Guid id) return;
        int index = _tools.FindIndex(tool => tool.Id == id);
        if (index >= 0 && index < _toolGrid.Rows.Count)
            _toolGrid.CurrentCell = _toolGrid.Rows[index].Cells[0];
    }

    /// <summary>把新選單與快捷鍵的可用狀態同步到原有按鈕，沿用角色、授權與忙碌門控。</summary>
    private void SyncWorkspaceCommands()
    {
        _workspaceMenu.Enabled = _session is not null;
        foreach (Control control in _workspaceActions.Controls)
            if (control.Tag is Button source) control.Enabled = source.Enabled;
        foreach (ToolStripMenuItem menu in _workspaceMenu.Items)
            foreach (ToolStripItem item in menu.DropDownItems)
                if (item.Tag is Button source)
                {
                    item.Enabled = source.Enabled;
                    item.Visible = source != _usersButton || _usersButton.Visible;
                }
        _workspacePreviewButton.Enabled = _previewThroughButton.Enabled;
    }

    /// <summary>取消目前工程預覽工作，沿用既有取消來源而不建立新的執行狀態。</summary>
    private void WorkspaceStop_Click(object? sender, EventArgs e) => _job?.Cancel();

    /// <summary>將右欄套用的工具寫回目前配方，保留既有復原與草稿流程。</summary>
    private void ApplyWorkspaceTool()
    {
        Require(SecurityPermission.EditRecipes);
        int index = SelectedToolIndex();
        if (_job is not null || index < 0 || _workspaceInspector.Value is not { } updated ||
            _tools[index].Id != updated.Id || _tools[index] == updated) return;
        RememberToolEdit();
        _tools[index] = updated;
        int selectedRegion = Math.Max(0, _workspaceInspector.SelectedRegionIndex);
        RefreshToolGrid(index);
        _engineImage.SelectedRegionIndex = selectedRegion;
        MarkDirty();
    }

    /// <summary>預覽、儲存和其他編輯入口共用右欄驗證，無效輸入留在原欄位。</summary>
    private void ApplyPendingWorkspaceTool()
    {
        if (!_workspaceInspector.IsDirty) return;
        Require(SecurityPermission.EditRecipes);
        if (!_workspaceInspector.TryApply(out string? error)) throw new InvalidOperationException(error);
        ApplyWorkspaceTool();
    }

    /// <summary>在切換到其他工具前確認是否捨棄右欄尚未套用的欄位。</summary>
    private void WorkspaceToolSelectionChanged(object? sender, EventArgs e)
    {
        if (_refreshingWorkspaceTools) return;
        int index = SelectedToolIndex();
        if (_workspaceInspector.IsDirty && _workspaceInspector.Value is { } current &&
            index >= 0 && index < _tools.Count && _tools[index].Id != current.Id)
        {
            int previous = _tools.FindIndex(tool => tool.Id == current.Id);
            if (previous >= 0 && MessageBox.Show(this, _workspaceResources.GetString("_workspaceDiscardTool.Text"),
                _workspacePropertiesTitle.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                _toolGrid.CurrentCell = _toolGrid.Rows[previous].Cells[0];
                return;
            }
        }
        ShowSelectedRegion();
    }

    /// <summary>顯示同一工具快照並同步 ROI；忙碌或權限變更時保留畫面但停用編輯。</summary>
    private void SyncWorkspaceInspector(InspectionTool? tool, bool reload = false)
    {
        _workspaceInspector.Visible = tool is not null;
        if (tool is null)
        {
            _workspaceInspector.ClearBinding();
            return;
        }
        if (reload || !ReferenceEquals(_workspaceInspector.Value, tool))
        {
            var session = _session;
            _workspaceInspector.Bind(tool, _dataRoot, session?.Username,
                () => ReferenceEquals(_session, session) && _job is null &&
                    _license.Allows(LicenseFeature.EditRecipes) &&
                    _security.IsAuthorized(session, SecurityPermission.EditRecipes),
                _engineImage.SelectedRegionIndex);
        }
        _workspaceInspector.Enabled = _editToolButton.Enabled;
    }

    /// <summary>顯示目前所選工具在最近一次工程預覽中的真實量測值及判定。</summary>
    private void UpdateWorkspaceMeasurement(InspectionTool? tool)
    {
        var result = _workspacePreviewRecord?.Tools.FirstOrDefault(item => item.ToolId == tool?.Id);
        var measurement = result?.Measurements?.FirstOrDefault(item => item.LowerLimit.HasValue || item.UpperLimit.HasValue)
            ?? result?.Measurements?.FirstOrDefault();
        _workspaceMeasurement.Text = measurement is { Value: double value }
            ? $"{measurement.Name}  {value:0.###} {measurement.Unit}  ·  {measurement.Result}"
            : result is not null ? result.Status.ToString() : _workspaceResources.GetString("_workspaceNoMeasurement.Text");
        _workspaceMeasurement.ForeColor = WorkspaceStatusStyle(measurement?.Result ?? result?.Status
            ?? InspectionStatus.NOT_INSPECTED).Text;
    }

    /// <summary>配方或來源變更時移除已不適用的畫面及預覽判定。</summary>
    private void ClearWorkspacePreview()
    {
        _workspacePreviewRecord = null;
        ShowWorkspaceSteps(_workspaceSteps, null);
        _previewImage.SetImage(null);
        _engineResult.Clear();
        UpdateWorkspaceMeasurement(null);
    }

    /// <summary>開啟左側配方選擇，讓使用者沿用既有草稿與已發布版本載入入口。</summary>
    private void WorkspaceOpen_Click(object? sender, EventArgs e) => Safe(() =>
    {
        Require(SecurityPermission.View);
        Require(SecurityPermission.EditRecipes);
        _tabs.SelectedTab = _enginePage;
        _workspaceNavigation.SelectedTab = _workspaceRecipePage;
        _drafts.Focus();
    });

    /// <summary>沿用帳號管理的權限檢查與對話框，結束後重新確認目前工作階段。</summary>
    private void WorkspaceUsers_Click(object? sender, EventArgs e) => Safe(() =>
    {
        Require(SecurityPermission.ManageUsers);
        SecurityDialogs.ManageUsers(this, _security, _session!);
        CheckSession();
    });

    /// <summary>延用原生展開圖示，只繪製流程節點的可讀選取背景與文字。</summary>
    private void WorkspaceTree_DrawNode(object? sender, DrawTreeNodeEventArgs e)
    {
        if (e.Node is not { } node) return;
        bool selected = (e.State & TreeNodeStates.Selected) != 0;
        using var surface = new SolidBrush(selected ? Color.FromArgb(48, 76, 104) : _workspaceTree.BackColor);
        var bounds = new Rectangle(e.Bounds.X, e.Bounds.Y, _workspaceTree.ClientSize.Width - e.Bounds.X, e.Bounds.Height);
        e.Graphics.FillRectangle(surface, bounds);
        var text = node.ForeColor.IsEmpty ? _workspaceTree.ForeColor : node.ForeColor;
        TextRenderer.DrawText(e.Graphics, node.Text, node.NodeFont ?? _workspaceTree.Font, bounds, text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    /// <summary>讓原生選單下拉區沿用工作台的深色背景與選取顏色。</summary>
    private sealed class WorkspaceMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Color.FromArgb(35, 47, 61);
        public override Color MenuStripGradientBegin => Color.FromArgb(31, 42, 55);
        public override Color MenuStripGradientEnd => MenuStripGradientBegin;
        public override Color ToolStripGradientBegin => ToolStripDropDownBackground;
        public override Color ToolStripGradientMiddle => ToolStripDropDownBackground;
        public override Color ToolStripGradientEnd => ToolStripDropDownBackground;
        public override Color ImageMarginGradientBegin => ToolStripDropDownBackground;
        public override Color ImageMarginGradientMiddle => ToolStripDropDownBackground;
        public override Color ImageMarginGradientEnd => ToolStripDropDownBackground;
        public override Color MenuItemSelected => Color.FromArgb(48, 76, 104);
        public override Color MenuItemSelectedGradientBegin => MenuItemSelected;
        public override Color MenuItemSelectedGradientEnd => MenuItemSelected;
        public override Color MenuItemPressedGradientBegin => MenuItemSelected;
        public override Color MenuItemPressedGradientMiddle => MenuItemSelected;
        public override Color MenuItemPressedGradientEnd => MenuItemSelected;
        public override Color MenuItemBorder => Color.FromArgb(67, 91, 116);
        public override Color MenuBorder => MenuItemBorder;
    }
}
