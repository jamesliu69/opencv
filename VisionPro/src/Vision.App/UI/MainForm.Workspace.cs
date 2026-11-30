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
            _workspaceToolSummary.Text = selected ? string.Format(CultureInfo.CurrentCulture,
                _workspaceResources.GetString("_workspaceToolSummary.Format")!,
                _toolGrid.Rows[index].Cells[2].Value, _toolGrid.Rows[index].Cells[3].Value,
                _toolGrid.Rows[index].Cells[4].Value, _tools[index].Id) :
                _workspaceResources.GetString("_workspaceEmptySummary.Text");
            _workspaceEditButton.Enabled = selected && _editToolButton.Enabled;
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
        _workspaceEditButton.Enabled = SelectedToolIndex() >= 0 && _editToolButton.Enabled;
    }

    /// <summary>取消目前工程預覽工作，沿用既有取消來源而不建立新的執行狀態。</summary>
    private void WorkspaceStop_Click(object? sender, EventArgs e) => _job?.Cancel();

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

    /// <summary>繪製工作模式與影像分頁，使選取狀態在深色工作台保持清楚。</summary>
    private void WorkspaceTabs_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (sender is not TabControl tabs || e.Index < 0) return;
        bool selected = tabs.SelectedIndex == e.Index;
        using var background = new SolidBrush(selected ? Color.FromArgb(48, 76, 104) : Color.FromArgb(35, 47, 61));
        e.Graphics.FillRectangle(background, e.Bounds);
        TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, e.Font, e.Bounds,
            Color.FromArgb(229, 236, 243), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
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
