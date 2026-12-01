namespace VisionPro
{
    internal sealed partial class FlowEditorDialog : Form
    {
        private readonly InspectionTool[] _nodes;
        private readonly Recipe           _original;
        private          bool             _loading;
        private          int              _selected = -1;

        internal FlowEditorDialog(Recipe recipe)
        {
            _original = Value = recipe;
            _nodes    = recipe.FlowParallelism.HasValue ? recipe.Tools.ToArray() : FlowRules.FromLinear(recipe.Tools);
            InitializeComponent();
            _dag.Checked    = recipe.FlowParallelism.HasValue;
            _parallel.Value = recipe.FlowParallelism ?? 1;
            _condition.Items.AddRange(Enum.GetValues<FlowCondition>().Cast<object>().ToArray());

            foreach(var tool in _nodes)
                _tools.Items.Add(new Choice(tool.Id, tool.Name + (tool.Enabled ? "" : "（停用）")));
            _tools.SelectedIndex = _nodes.Length == 0 ? -1 : 0;
            UpdateMode();
        }

        internal Recipe Value { get; private set; }

        private void ModeChanged(object? sender, EventArgs e) => UpdateMode();

        private void UpdateMode()
        {
            _parallel.Enabled  = _dag.Checked;
            _tools.Enabled     = _dag.Checked;
            _nodePanel.Enabled = _dag.Checked && _selected >= 0;
        }

        private void SelectedChanged(object? sender, EventArgs e)
        {
            if(_loading)
            {
                return;
            }
            StoreNode();
            _selected = _tools.SelectedIndex;
            _loading  = true;

            try
            {
                _dependencies.Items.Clear();
                _image.Items.Clear();
                _fixture.Items.Clear();
                _gate.Items.Clear();
                _image.Items.Add(new Choice(null,   "原始／已校正影像"));
                _fixture.Items.Add(new Choice(null, "不使用 Fixture"));
                _gate.Items.Add(new Choice(null,    "不使用分支"));

                if(_selected < 0)
                {
                    return;
                }
                var tool = _nodes[_selected];
                var node = tool.Flow!;

                foreach(var other in _nodes.Where(t => t.Id != tool.Id))
                {
                    var choice = new Choice(other.Id, other.Name + (other.Enabled ? "" : "（停用）"));
                    _dependencies.Items.Add(choice, node.Dependencies.Contains(other.Id));

                    if(other.Kind == ToolKind.Preprocess)
                    {
                        _image.Items.Add(choice);
                    }

                    if(other.Template?.EstablishFixture == true)
                    {
                        _fixture.Items.Add(choice);
                    }

                    if(other.Kind != ToolKind.Preprocess)
                    {
                        _gate.Items.Add(choice);
                    }
                }
                Select(_image,   node.ImageInput);
                Select(_fixture, node.FixtureInput);
                Select(_gate,    node.ConditionInput);
                _condition.SelectedItem = node.Condition;
                _group.Text             = node.Group;
                _fixture.Enabled        = tool.UseFixture;
                _gate.Enabled           = node.Condition != FlowCondition.Always;
                _selectedHint.Text      = tool.UseFixture ? "此工具已啟用 Fixture，必須選擇有效的平移定位來源。" : "輸入與分支來源會自動列入必要依賴；不執行的必要依賴會拒絕判定。";
            }
            finally
            {
                _loading = false;
                UpdateMode();
            }
        }

        private static void Select(ComboBox combo, Guid? id)
        {
            combo.SelectedIndex = 0;

            for(int i = 0; i < combo.Items.Count; i++)
                if(combo.Items[i] is Choice choice && choice.Id == id)
                {
                    combo.SelectedIndex = i;
                    return;
                }
        }

        private static Guid? SelectedId(ComboBox combo) => (combo.SelectedItem as Choice)?.Id;

        private void ConditionChanged(object? sender, EventArgs e)
        {
            _gate.Enabled = _condition.SelectedItem is FlowCondition.OnOk or FlowCondition.OnNg;

            if(!_loading && !_gate.Enabled)
            {
                _gate.SelectedIndex = 0;
            }
        }

        private void StoreNode()
        {
            if(_loading || _selected < 0)
            {
                return;
            }
            var   tool         = _nodes[_selected];
            Guid? image        = SelectedId(_image);
            Guid? fixture      = tool.UseFixture ? SelectedId(_fixture) : null;
            var   condition    = _condition.SelectedItem is FlowCondition mode ? mode : FlowCondition.Always;
            Guid? gate         = condition == FlowCondition.Always ? null : SelectedId(_gate);
            var   dependencies = _dependencies.CheckedItems.Cast<Choice>().Select(c => c.Id!.Value).Concat(new[] { image, fixture, gate }.Where(id => id.HasValue).Select(id => id!.Value)).Distinct().ToArray();
            _nodes[_selected] = tool with { Flow = new FlowNode(dependencies, image, fixture, condition, gate, _group.Text.Trim()) };
        }

        private Recipe Build()
        {
            StoreNode();
            var next = _dag.Checked ? _original with { FlowParallelism = (int)_parallel.Value, Tools = _nodes.ToArray() } : _original with { FlowParallelism = null, Tools = _nodes.Select(t => t with { Flow = null }).ToArray() };
            FlowRules.Validate(next, false);
            return next;
        }

        private void Accept(object? sender, EventArgs e)
        {
            try
            {
                Value        = Build();
                DialogResult = DialogResult.OK;
            }
            catch(ArgumentException error)
            {
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        internal static void VerifyUi()
        {
            var       a      = new InspectionTool(Guid.NewGuid(), "原圖判定", ToolKind.Bright, true, null, 100, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var       b      = a with { Id = Guid.NewGuid(), Name = "分支判定" };
            var       recipe = new Recipe(Guid.NewGuid(), 1, "DAG UI", "", [a, b]);
            using var dialog = new FlowEditorDialog(recipe);
            dialog.CreateControl();
            dialog._dag.Checked            = true;
            dialog._parallel.Value         = 2;
            dialog._tools.SelectedIndex    = 1;
            dialog._condition.SelectedItem = FlowCondition.OnNg;
            Select(dialog._gate, a.Id);
            dialog._group.Text = "複檢";
            var next = dialog.Build();

            if(next.FlowParallelism != 2 || next.Tools[1].Flow?.ConditionInput != a.Id || next.Tools[1].Flow?.Group != "複檢" || next.Tools[1].Flow?.Condition != FlowCondition.OnNg)
            {
                throw new InvalidDataException("DAG 固定設定視窗未保留分支或群組。");
            }
            dialog._dag.Checked = false;
            var linear = dialog.Build();

            if(linear.FlowParallelism.HasValue || linear.Tools.Any(t => t.Flow is not null))
            {
                throw new InvalidDataException("DAG 切換線性未清除節點設定。");
            }
        }

        private sealed record Choice(Guid? Id, string Name)
        {
            public override string ToString() => Name;
        }
    }
}
