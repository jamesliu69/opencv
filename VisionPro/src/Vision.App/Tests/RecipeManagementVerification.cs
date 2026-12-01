using System.Text;

namespace VisionPro
{
    internal static class RecipeManagementVerification
    {
        internal static void Run(string parent)
        {
            string root   = Path.Combine(parent, "recipe-management-" + Guid.NewGuid().ToString("N"));
            var    repo   = new RecipeRepository(root);
            var    tool   = new InspectionTool(Guid.NewGuid(), "threshold", ToolKind.Bright, true, new Roi(1, 2, 10, 12), 40, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var    recipe = new Recipe(Guid.NewGuid(), 1, "Recipe comparison", "TEST", [tool]);
            var    saved  = repo.SaveDraftChecked(recipe, null, null);
            Require(repo.HasDraft(recipe.Id) && saved.Recipe.PublishedAt is null, "Initial autosave");
            Reject(() => repo.SaveDraftChecked(recipe with { Product = "Other unsaved draft" }, null, null));
            Require(repo.LoadDraft(recipe.Id).Hash == saved.Hash, "Existing draft silently overwritten");
            var modified = recipe with { Tools = [tool with { Threshold = 80 }] };
            var next     = repo.SaveDraftChecked(modified, null, saved.Hash);
            Reject(() => repo.SaveDraftChecked(recipe, null, saved.Hash));
            Require(repo.LoadDraft(recipe.Id).Hash == next.Hash, "Stale draft silently overwritten");
            var first  = repo.Publish(recipe,   null, "publisher1");
            var second = repo.Publish(modified, null, "publisher2");
            Require(first.Recipe.PublishedAt.HasValue && first.Recipe.PublishedBy == "publisher1" && second.Recipe.PublishedAt.HasValue && second.Recipe.PublishedBy == "publisher2", "Publisher metadata");
            Require(repo.ListVersions(recipe.Id).Select(x => x.Version).SequenceEqual([2, 1]),                                                                                        "Version ordering");
            Require(repo.LoadPublished(recipe.Id, 1).Hash == first.Hash && repo.LoadPublished(recipe.Id, 2).Hash == second.Hash,                                                      "Published snapshots");
            var diffs = RecipeReviewService.Compare(first, second);
            Require(diffs.Any(f => f.Parameter.Contains("門檻") && f.Before == "40" && f.After == "80") && diffs.Any(f => f.Parameter == "發佈者" && f.Before == "publisher1" && f.After == "publisher2") && RecipeReviewService.Describe(first).Contains("矩形 ROI"), "Actual field comparison");
            var copy = repo.CopyDraft(second.Recipe, null, "copier", "Copied product");
            Require(!copy.IsPublished && copy.Recipe.Id != recipe.Id && copy.Recipe.Tools.Single().Id != tool.Id && copy.Recipe.Tools.Single().Threshold == 80 && copy.Recipe.PublishedAt is null && copy.Recipe.PublishedBy is null && copy.Recipe.CreatedBy == "copier", "Independent draft copy");
            Reject(() => RecipeReviewService.Compare(first, repo.Publish(copy.Recipe, null, "copier")));
            var restored = repo.RestoreDraft(recipe.Id, 1, "restorer", true);
            Require(restored.Recipe.PublishedAt is null && restored.Recipe.PublishedBy is null && restored.Recipe.Tools.Single().Threshold == 40 && repo.LoadPublished(recipe.Id, 2).Hash == second.Hash, "Restoring draft changed published version");
            AdvancedPipelineVerification.ValidateSchema(Path.Combine(root, "published", recipe.Id.ToString("N"), "00000002.xml"));
        }

        internal static void RunCapacity(string parent)
        {
            string root     = Path.Combine(parent, "capacity-runtime-" + Guid.NewGuid().ToString("N"));
            long?  free     = 1;
            var    settings = new StorageMaintenanceSettings(128, 64, false, "", 24, 15);
            var    results  = new ResultRepository(Path.Combine(root, "Results"), () => settings, _ => free);
            var    recipes  = new RecipeRepository(Path.Combine(root, "Recipes"));
            var    tool     = new InspectionTool(Guid.NewGuid(), "capacity", ToolKind.Bright, true, null, 40, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var    recipe   = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "Capacity", "", [tool]), null, "QA");
            var    runtime  = new Runtime(results);
            string source   = Path.Combine(root, "source.pgm");
            File.WriteAllBytes(source, [.. Encoding.ASCII.GetBytes("P5\n2 2\n255\n"), 0, 0, 0, 0]);
            int accepted = 0;

            try
            {
                using var output = runtime.InspectAsync(recipe, source, "LOW", "", TimeSpan.FromSeconds(5), CancellationToken.None).GetAwaiter().GetResult();
                accepted++;
            }
            catch(InvalidOperationException)
            {
            }
            Require(accepted == 0 && runtime.State == RuntimeState.Faulted && results.Count(new ResultRepository.Filter()).Total == 0, "Low disk admission failed closed");
            Reject(runtime.Recover);
            free = 256L * StorageMaintenanceSettings.MiB;
            runtime.Recover();
            using InspectionOutput good = runtime.InspectAsync(recipe, source, "READY", "", TimeSpan.FromSeconds(5), CancellationToken.None).GetAwaiter().GetResult();
            Require(good.Record.Status == InspectionStatus.OK && results.Count(new ResultRepository.Filter()).Total == 1, "Runtime capacity recovery failed");
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException(message);
            }
        }

        private static void Reject(Action action)
        {
            try
            {
                action();
            }
            catch(Exception error) when(error is InvalidOperationException or ArgumentException or IOException)
            {
                return;
            }
            throw new InvalidDataException("Invalid operation accepted.");
        }
    }
}
