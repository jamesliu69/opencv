namespace VisionPro
{
    /// <summary>Explicit DAG, no implicit execution-order or image-input inference at runtime.</summary>
    internal static class FlowRules
    {
        internal static void Validate(Recipe recipe, bool requireJudgment)
        {
            if(recipe.FlowParallelism is null)
            {
                if(recipe.Tools.Any(t => t.Flow is not null))
                {
                    throw new ArgumentException("線性流程不可保存 DAG 節點設定。");
                }
                return;
            }

            if(recipe.FlowParallelism is < 1 or > 4)
            {
                throw new ArgumentException("DAG 平行工具數必須介於 1 至 4。");
            }
            var byId = recipe.Tools.ToDictionary(t => t.Id);

            foreach(var tool in recipe.Tools)
            {
                var node = tool.Flow ?? throw new ArgumentException($"工具「{tool.Name}」缺少 DAG 節點設定。");
                void Fail(string reason) => throw new ArgumentException($"DAG 工具「{tool.Name}」：{reason}");

                if(node.Dependencies is null || node.Group is null || node.Group.Length > 64 || node.Group.Any(char.IsControl) || !Enum.IsDefined(node.Condition))
                {
                    Fail("節點設定無效。");
                }
                var deps = node.Dependencies!;

                if(deps.Length > 255 || deps.Distinct().Count() != deps.Length || deps.Any(id => id == tool.Id || !byId.ContainsKey(id)))
                {
                    Fail("依賴不存在、重複或指向自身。");
                }

                if(tool.Enabled && deps.Any(id => !byId[id].Enabled))
                {
                    Fail("啟用工具不可依賴停用工具。");
                }

                if(node.ImageInput is { } image && (!deps.Contains(image) || byId[image].Kind != ToolKind.Preprocess))
                {
                    Fail("影像輸入必須為已列為依賴的前處理工具。");
                }

                if(tool.UseFixture != node.FixtureInput.HasValue || (node.FixtureInput is { } fixture && (!deps.Contains(fixture) || byId[fixture].Kind != ToolKind.TemplateLocation || byId[fixture].Template?.EstablishFixture != true || byId[fixture].Template!.Pattern is { IsTranslationOnly: false })))
                {
                    Fail("Fixture 必須指向已列為依賴且建立整像素平移座標的模板定位。");
                }

                if((node.Condition == FlowCondition.Always) != !node.ConditionInput.HasValue || (node.ConditionInput is { } condition && (!deps.Contains(condition) || byId[condition].Kind == ToolKind.Preprocess)))
                {
                    Fail("分支必須以已列為依賴的判定工具 OK 或 NG 為條件。");
                }
            }
            var pending   = new HashSet<Guid>(byId.Keys);
            var completed = new HashSet<Guid>();

            while(pending.Count > 0)
            {
                var ready = recipe.Tools.Where(t => pending.Contains(t.Id) && t.Flow!.Dependencies.All(completed.Contains)).ToArray();

                if(ready.Length == 0)
                {
                    throw new ArgumentException("DAG 不允許循環依賴。");
                }

                foreach(var tool in ready)
                {
                    pending.Remove(tool.Id);
                    completed.Add(tool.Id);
                }
            }

            if(requireJudgment && !recipe.Tools.Any(t => t.Enabled && t.Kind != ToolKind.Preprocess && t.Flow!.Condition == FlowCondition.Always))
            {
                throw new ArgumentException("DAG 至少需要一個無條件啟用的檢測判定工具。");
            }
        }

        /// <summary>Convert current linear semantics to explicit nodes without changing image/fixture selection.</summary>
        internal static InspectionTool[] FromLinear(InspectionTool[] tools)
        {
            Guid? previous = null, image = null, fixture = null;
            var   nodes    = new List<InspectionTool>(tools.Length);

            foreach(var tool in tools)
            {
                var deps = new[] { previous, image, tool.UseFixture ? fixture : null }.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
                nodes.Add(tool with { Flow = new FlowNode(deps, image, tool.UseFixture ? fixture : null, FlowCondition.Always, null, "") });

                if(!tool.Enabled)
                {
                    continue;
                }
                previous = tool.Id;

                if(tool.Kind == ToolKind.Preprocess)
                {
                    image = tool.Id;
                }

                if(tool.Template?.EstablishFixture == true)
                {
                    fixture = tool.Id;
                }
            }
            return nodes.ToArray();
        }

        internal static InspectionTool[] PreviewThrough(Recipe recipe, Guid target)
        {
            Validate(recipe, false);
            var byId   = recipe.Tools.ToDictionary(t => t.Id);
            var needed = new HashSet<Guid>();

            void Include(Guid id)
            {
                if(!needed.Add(id))
                {
                    return;
                }

                foreach(Guid dependency in byId[id].Flow!.Dependencies)
                    Include(dependency);
            }

            Include(target);
            return recipe.Tools.Where(t => needed.Contains(t.Id)).ToArray();
        }
    }
}
