using System.Text;

namespace VisionPro
{
    internal static class FlowVerification
    {
        /// <summary>驗證 DAG 分支隔離、結果保存及實際疊圖來源工具識別。</summary>
        internal static void Run(string parent)
        {
            string root = Path.Combine(parent, "dag-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string    source = Path.Combine(root, "part.pgm");
            const int width  = 64, height = 64;
            byte[]    pixels = Enumerable.Repeat((byte)100, width * height).ToArray();
            File.WriteAllBytes(source, Encoding.ASCII.GetBytes($"P5\n{width} {height}\n255\n").Concat(pixels).ToArray());
            var repository = new RecipeRepository(Path.Combine(root, "Recipes"));
            var results    = new ResultRepository(Path.Combine(root, "Results"));
            var runtime    = new Runtime(results);
            InspectionTool Bright(string name,        int   threshold,    int           maxCount  = 0)                                                                                => new(Guid.NewGuid(), name, ToolKind.Bright, true, null, threshold, 1, 0, maxCount, -1, AlignmentMode.Fixed, Morphology.None, 3);
            FlowNode       Node(Guid[]?  deps = null, Guid? image = null, FlowCondition condition = FlowCondition.Always, Guid? gate = null, Guid? fixture = null, string group = "") => new(deps ?? [], image, fixture, condition, gate, group);
            var raw  = Bright("原圖", 150) with { Flow = Node(group: "主檢") };
            var prep = Bright("增亮", 0) with { Kind = ToolKind.Preprocess, Preprocessing = new PreprocessingSettings(PreprocessingKind.BrightnessContrast, 1, 100, 0), Flow = Node(group: "前處理") };

            // Separate branches must see different true pixel values.
            var bright = Bright("增亮判定",  150, 1) with { MinCount = 1, Flow = Node([prep.Id], image: prep.Id,                group: "主檢") };
            var ok     = Bright("OK 分支", 150) with { Flow = Node([raw.Id],                   condition: FlowCondition.OnOk, gate: raw.Id, group: "分支") };
            var ng     = Bright("NG 分支", 150) with { Flow = Node([raw.Id],                   condition: FlowCondition.OnNg, gate: raw.Id, group: "分支") };

            // List order deliberately differs from dependency order.
            var recipe   = new Recipe(Guid.NewGuid(), 1, "DAG", "", [bright, ok, ng, prep, raw]) { FlowParallelism = 4 };
            var snapshot = repository.Publish(recipe, null);
            var restored = repository.LoadPublished(recipe.Id, snapshot.Recipe.Version);
            Require(restored.Recipe.FlowParallelism == 4 && restored.Recipe.Tools[0].Flow!.ImageInput == prep.Id && restored.Recipe.Tools[0].Flow!.Dependencies.SequenceEqual([prep.Id]), "DAG XML roundtrip");
            AdvancedPipelineVerification.ValidateSchema(Path.Combine(root, "Recipes", "published", recipe.Id.ToString("N"), "00000001.xml"));

            using(var output = Inspect(restored, "DAG-OK"))
            {
                Require(output.Record.Status == InspectionStatus.OK && output.Overlay is not null && output.Record.Tools.Select(x => x.ToolId).SequenceEqual(recipe.Tools.Select(t => t.Id)), "DAG pass and deterministic persisted row order");
                var byId = output.Record.Tools.ToDictionary(x => x.ToolId);
                Require(byId[raw.Id].Status == InspectionStatus.OK && byId[raw.Id].Findings.Length == 0 && byId[bright.Id].Status == InspectionStatus.OK && byId[bright.Id].Findings.Single().Area == width * height, "Independent native stage truth");
                Require(byId[ok.Id].Status  == InspectionStatus.OK && byId[ng.Id].Status           == InspectionStatus.NOT_INSPECTED,                                                                                 "Conditional branches");
                var stored = results.Query(new ResultRepository.Filter(RequestId: output.Record.RequestId)).Single();
                Require(stored.Tools.Select(x => x.Status).SequenceEqual(output.Record.Tools.Select(x => x.Status)) && stored.OverlayToolId == output.Record.OverlayToolId && stored.OverlayToolId.HasValue && output.Record.Detail.EndsWith($" 疊圖：{recipe.Tools.Single(tool => tool.Id == stored.OverlayToolId).Name}。", StringComparison.Ordinal), "DAG persisted results");
            }
            var ancestors = FlowRules.PreviewThrough(recipe, bright.Id);
            Require(ancestors.Select(t => t.Id).ToHashSet().SetEquals([prep.Id, bright.Id]), "Dependency preview closure");

            using(var preview = runtime.InspectAsync(RecipeRepository.CreatePreview(recipe with { Tools = ancestors }, null), source, "PREVIEW", "", TimeSpan.FromSeconds(30), CancellationToken.None, persist: false, render: true, renderToolId: bright.Id).GetAwaiter().GetResult())
            {
                Require(preview.Record.Status == InspectionStatus.OK && preview.DisplayProcessed && preview.DisplayImage is not null && NativePixelAccess.Read(preview.DisplayImage, 0, 0).MonoDn == 200, "Actual selected stage display");
            }
            var copy = repository.CopyDraft(recipe, null, "tester", "Copy");
            Require(copy.Recipe.Tools.Zip(recipe.Tools).All(x => x.First.Id != x.Second.Id) && copy.Recipe.Tools[0].Flow!.ImageInput == copy.Recipe.Tools[3].Id && copy.Recipe.Tools[1].Flow!.ConditionInput == copy.Recipe.Tools[4].Id, "Copied dependency identities");

            // A valid NG branch cannot flip a prior failed judgment.
            var rejectRaw = raw with { Threshold = 50 };
            var rejected  = repository.Publish(recipe with { Tools = [bright, ok, ng, prep, rejectRaw] }, null);

            using(var output = Inspect(rejected, "DAG-NG"))
            {
                Require(output.Record.Status == InspectionStatus.NG && output.Record.Tools.Single(x => x.ToolId == ng.Id).Status == InspectionStatus.OK && output.Record.Tools.Single(x => x.ToolId == ok.Id).Status == InspectionStatus.NOT_INSPECTED, "NG branch cannot mask failure");
            }

            // A skipped branch is not a usable prerequisite of an unconditional tool.
            var needed       = Bright("必要分支依賴", 150) with { Flow = Node([ng.Id]) };
            var invalidInput = repository.Publish(recipe with { Tools = [bright, ok, ng, prep, raw, needed] }, null);

            using(var output = Inspect(invalidInput, "DAG-ERROR"))
                Require(output.Record.Status == InspectionStatus.ERROR && output.Record.Tools.Single(x => x.ToolId == needed.Id).Status == InspectionStatus.ERROR, "Skipped necessary dependency must fail closed");
            Reject(recipe with { Tools = [bright, ok, ng, prep, raw with { Flow = Node([ok.Id]) }] });
            Reject(recipe with { Tools = [bright with { Flow = Node([], prep.Id) }, ok, ng, prep, raw] });
            Reject(recipe with { Tools = [bright, ok, ng, prep with { Enabled = false }, raw] });
            Reject(recipe with { FlowParallelism = 5 });
            Reject(recipe with { Tools = [bright, ok, ng, prep, raw with { Flow = Node([Guid.NewGuid()]) }] });
            Reject(recipe with { Tools = [bright, ok, ng, prep, raw with { Flow = null }] });
            var cycleFirst  = Bright("循環 A", 150);
            var cycleSecond = Bright("循環 B", 150);
            Reject(new Recipe(Guid.NewGuid(), 1, "DAG 循環", "", [cycleFirst with { Flow = Node([cycleSecond.Id]) }, cycleSecond with { Flow = Node([cycleFirst.Id]) }]) { FlowParallelism = 2 });
            var selfDependent = Bright("自我依賴", 150);
            Reject(new Recipe(Guid.NewGuid(), 1, "DAG 自我依賴", "", [selfDependent with { Flow = Node([selfDependent.Id]) }]) { FlowParallelism = 1 });

            using(var canceled = new CancellationTokenSource())
            {
                canceled.Cancel();
                using var output = runtime.InspectAsync(snapshot, source, "CANCELED", "DAG", TimeSpan.FromSeconds(30), canceled.Token).GetAwaiter().GetResult();
                Require(output.Record.Status == InspectionStatus.NOT_INSPECTED && runtime.State == RuntimeState.Ready, "DAG cancellation and readiness");
            }

            using(var output = Inspect(snapshot, "DAG-RECOVERY"))
                Require(output.Record.Status == InspectionStatus.OK, "No stale result or busy state");
            InspectionOutput Inspect(PublishedRecipe item, string serial) => runtime.InspectAsync(item, source, serial, "DAG", TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();

            void Reject(Recipe value)
            {
                try
                {
                    repository.Publish(value, null);
                }
                catch(ArgumentException)
                {
                    return;
                }
                throw new InvalidDataException("Invalid DAG accepted.");
            }
        }

        private static void Require(bool value, string message)
        {
            if(!value)
            {
                throw new InvalidDataException("DAG: " + message);
            }
        }
    }
}
