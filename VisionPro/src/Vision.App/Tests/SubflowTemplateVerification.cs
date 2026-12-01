using System.Reflection;
using System.Text;
using System.Xml.Linq;

namespace VisionPro
{
    internal static class SubflowTemplateVerification
    {
        internal static void Run(string parent)
        {
            string root = Path.Combine(parent, "subflow-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);

            try
            {
                const int w      = 64,              h      = 64, dx = 7, dy = 5;
                byte[]    golden = new byte[w * h], pixels = new byte[w * h];
                var       rng    = new Random(57);

                for(int y = 0; y < 5; y++)
                    for(int x = 0; x < 5; x++)
                    {
                        byte v = (byte)rng.Next(20, 230);
                        golden[(4 + y)      * w + 4 + x]      = v;
                        pixels[(4 + y + dy) * w + 4 + x + dx] = v;
                    }

                for(int y = 0; y < 4; y++)
                    for(int x = 0; x < 4; x++)
                        pixels[(40 + y + dy) * w + 40 + x + dx] = 20;
                byte[] Encode(byte[] samples) => [.. Encoding.ASCII.GetBytes("P5\n64 64\n255\n"), .. samples];
                byte[] goldenBytes = Encode(golden);
                string imagePath   = Path.Combine(root, "fixture.pgm");
                File.WriteAllBytes(imagePath, Encode(pixels));
                InspectionTool Bright(string name,                int   threshold,    int   min     = 0,    int           max       = 0,                    Roi?  roi  = null)                              => new(Guid.NewGuid(), name, ToolKind.Bright, true, roi, threshold, 1, min, max, -1, AlignmentMode.Fixed, Morphology.None, 3);
                FlowNode       Node(Guid[]?  dependencies = null, Guid? image = null, Guid? fixture = null, FlowCondition condition = FlowCondition.Always, Guid? gate = null, string group = "inspection") => new(dependencies ?? [], image, fixture, condition, gate, group);
                var prep    = Bright("Preprocess",             0) with { Kind = ToolKind.Preprocess, Preprocessing = new PreprocessingSettings(PreprocessingKind.BrightnessContrast, 1, 100, 0), Flow = Node(group: "preprocess") };
                var locate  = Bright("Fixture",                0,   roi: new Roi(0,   0,  32, 32)) with { Kind = ToolKind.TemplateLocation, Template = new TemplateLimits(new Roi(4, 4, 5, 5), .95, .03) { EstablishFixture = true }, Flow = Node(group: "fixture") };
                var judge   = Bright("Shifted stage judgment", 110, 1, 1, new Roi(40, 40, 4,  4)) with { UseFixture = true, Flow = Node([prep.Id, locate.Id], prep.Id,                       locate.Id) };
                var ok      = Bright("OK branch",              250) with { Flow = Node([judge.Id],                                                            condition: FlowCondition.OnOk, gate: judge.Id) };
                var ng      = Bright("NG branch",              250) with { Flow = Node([judge.Id],                                                            condition: FlowCondition.OnNg, gate: judge.Id) };
                var outside = Bright("Outside group",          250) with { Flow = Node(group: "outside") };
                var source  = new Recipe(Guid.NewGuid(), 1, "Source", "", [judge, ng, locate, prep, ok, outside]) { FlowParallelism = 3, Acquisition = new AcquisitionRequirement(null, w, h, FramePixelFormat.Mono8) };
                var ids     = new[] { judge.Id, ng.Id, locate.Id, prep.Id, ok.Id };
                var service = new SubflowTemplateService(root);
                Reject(() => service.Save(source, goldenBytes, [judge.Id],         "Open",      "QA"));
                Reject(() => service.Save(source, goldenBytes, [Guid.NewGuid()],   "Unknown",   "QA"));
                Reject(() => service.Save(source, goldenBytes, [prep.Id, prep.Id], "Duplicate", "QA"));
                Reject(() => service.Save(source, goldenBytes, ids,                "Denied",    "QA", () => false));
                Require(!Directory.Exists(Path.Combine(root, "Subflows")), "failed saves did not create library");
                var template = service.Save(source, goldenBytes, ids, "Translated inspection", "QA");
                Require(template.GoldenSha256 == ResultFileCodec.Hash(goldenBytes) && template.Definition.Tools.Length == 5 && template.Definition.Tools.Select(t => t.Id).SequenceEqual(ids) && service.List().Single().Sha256 == template.Sha256, "immutable closed template canonical roundtrip");
                string file     = Path.Combine(root, "Subflows", template.Id.ToString("N") + ".xml");
                byte[] original = File.ReadAllBytes(file);
                string xml      = File.ReadAllText(file);
                Require(!xml.Contains(root, StringComparison.OrdinalIgnoreCase) && !xml.Contains("<GoldenSample>") && !xml.Contains("<Acquisition>"), "template stores resource identities, not paths or golden bytes");
                var targetTool = Bright("Target existing", 250) with { Flow = Node() };
                var target     = new Recipe(Guid.NewGuid(), 1, "Target", "", [targetTool]) { FlowParallelism = 2, Acquisition = source.Acquisition };
                Reject(() => service.Insert(target,                                                                            null,                    template.Id));
                Reject(() => service.Insert(target,                                                                            Encode(new byte[w * h]), template.Id));
                Reject(() => service.Insert(target with { Acquisition = null },                                                goldenBytes,             template.Id));
                Reject(() => service.Insert(target with { FlowParallelism = null, Tools = [targetTool with { Flow = null }] }, goldenBytes,             template.Id));
                Reject(() => service.Insert(target,                                                                            goldenBytes,             template.Id, new string('0', 64)));
                var expanded = service.Insert(target,   goldenBytes, template.Id, template.Sha256);
                var repeated = service.Insert(expanded, goldenBytes, template.Id);
                var first    = expanded.Tools.Skip(1).ToArray();
                var second   = repeated.Tools.Skip(6).ToArray();
                Require(target.Tools.Length == 1 && expanded.Tools.Length == 6 && repeated.Tools.Length == 11 && expanded.FlowParallelism == 2 && expanded.Tools[0].Id == targetTool.Id && repeated.Tools.Select(t => t.Id).Distinct().Count() == 11 && first.All(t => !ids.Contains(t.Id)) && second.All(t => !ids.Contains(t.Id)), "fresh insertion IDs and no modification of target/source");

                void CheckMapping(InspectionTool[] copy)
                {
                    var map = template.Definition.Tools.Zip(copy).ToDictionary(x => x.First.Id, x => x.Second.Id);
                    Guid? Map(Guid? id) => id.HasValue ? map[id.Value] : null;

                    foreach((InspectionTool a, InspectionTool b) in template.Definition.Tools.Zip(copy))
                    {
                        Require(a.Name == b.Name && a.Kind == b.Kind && a.Flow!.Dependencies.Select(id => map[id]).SequenceEqual(b.Flow!.Dependencies) && Map(a.Flow.ImageInput) == b.Flow.ImageInput && Map(a.Flow.FixtureInput) == b.Flow.FixtureInput && Map(a.Flow.ConditionInput) == b.Flow.ConditionInput && a.Flow.Condition == b.Flow.Condition && a.Flow.Group != b.Flow.Group, "all DAG IDs remapped");
                    }
                    Require(copy[0].Flow!.Group == copy[1].Flow!.Group && copy[0].Flow!.Group == copy[4].Flow!.Group && copy[0].Flow!.Group != copy[2].Flow!.Group, "group partition preserved");
                }

                CheckMapping(first);
                CheckMapping(second);
                Require(!first.Select(t => t.Flow!.Group).Intersect(second.Select(t => t.Flow!.Group)).Any() && !first.Any(t => t.Flow!.Group == targetTool.Flow!.Group), "group namespace isolated");

                // Tampering and unknown fields are rejected even if an attacker
                // recomputes the unkeyed SHA envelope.
                File.WriteAllText(file, xml.Replace("Translated inspection", "Changed"));
                Reject(() => service.Load(template.Id));
                File.WriteAllBytes(file, original);
                XElement envelope = XElement.Parse(xml);
                envelope.Element("Subflow")!.Add(new XElement("ExternalPath", "C:\\temp\\model.onnx"));
                envelope.SetAttributeValue("sha256", ResultFileCodec.Hash(RecipeXml.Serialize(envelope.Element("Subflow")!)));
                File.WriteAllBytes(file, RecipeXml.Serialize(envelope));
                Reject(() => service.Load(template.Id));
                File.WriteAllText(file, "<!DOCTYPE SubflowEnvelope [<!ENTITY bad SYSTEM 'file:///C:/Windows/win.ini'>]><SubflowEnvelope>&bad;</SubflowEnvelope>");
                Reject(() => service.Load(template.Id));
                File.WriteAllBytes(file, original);
                Require(service.Load(template.Id).Sha256 == template.Sha256, "restored canonical template");
                RecipeRepository recipes   = new(Path.Combine(root, "Recipes"));
                PublishedRecipe  published = recipes.Publish(repeated, goldenBytes, "QA");

                // Remove only the isolated test template. Runtime has no dependency
                // on the library or mutable source recipe after normal publication.
                File.Delete(file);
                ResultRepository results = new(Path.Combine(root, "Results"));
                Runtime          runtime = new(results);

                using(InspectionOutput run = runtime.InspectAsync(recipes.LoadPublished(published.Recipe.Id, published.Recipe.Version), imagePath, "SUBFLOW", "QA", TimeSpan.FromSeconds(10), CancellationToken.None, persist: true, render: false).GetAwaiter().GetResult())
                {
                    Require(run.Record.Status == InspectionStatus.OK && run.Record.Tools.Length == 11, "expanded DAG runtime OK");

                    foreach(InspectionTool[] copy in new[] { first, second })
                    {
                        Dictionary<Guid, ToolResult> byId = run.Record.Tools.ToDictionary(t => t.ToolId);
                        Require(byId[copy[0].Id].Status == InspectionStatus.OK && byId[copy[0].Id].Findings.Single().Area == 16 && byId[copy[1].Id].Status == InspectionStatus.NOT_INSPECTED && byId[copy[4].Id].Status == InspectionStatus.OK && byId[copy[2].Id].Measurements!.Single(m => m.Name == "Fixture X 位移").Value == dx && byId[copy[2].Id].Measurements!.Single(m => m.Name == "Fixture Y 位移").Value == dy, "actual fixture shift, explicit image stage, conditional branches");
                    }
                    Require(results.Query(new ResultRepository.Filter(RequestId: run.Record.RequestId)).Single().Tools.Length == 11, "actual persisted expanded DAG result");
                }
                VerifyModelResources(root, service);
                Console.WriteLine("PASS Subflow: closed selection, canonical SHA XML, exact resource context, repeated remap, real Runtime fixture/stage/branch, no external template dependency");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void VerifyModelResources(string root, SubflowTemplateService service)
        {
            AiModelRepository models = new(Path.Combine(root, "AI"));
            string            path   = Path.Combine(root, "anomaly.onnx");
            File.WriteAllBytes(path, AiVerification.AnomalyModel());
            AiModelSettings settings = new("pixels", "scores", 2, 1, 1, 1f / 255, -.5f, AiOutputKind.AnomalyScore, "normal\nanomaly") { TaskKind = AiTaskKind.AnomalyDetection };
            AiModelVersion  model    = models.Import(Guid.NewGuid(), "fixture", "QA", "Self-authored", path, settings);
            InspectionTool  ai       = new(Guid.NewGuid(), "AI", ToolKind.AiAnomalyDetection, true, null, 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Flow = new FlowNode([], null, null, FlowCondition.Always, null, "AI"), Ai = new AiInspectionLimits(model.Id, model.Version, model.ManifestSha256, 0, 0) { MaximumAnomalyScore = .25 } };
            Recipe          source   = new(Guid.NewGuid(), 1, "AI", "", [ai]) { FlowParallelism                                                                            = 1 };
            Recipe          target   = new(Guid.NewGuid(), 1, "AI target", "", []);
            SubflowTemplate saved    = service.Save(source, null, [ai.Id], "AI pinned", "QA");
            Require(service.Insert(target, null, saved.Id).Tools.Single().Ai == ai.Ai, "exact AI pin preserved");
            string binary = Path.Combine(root, "AI", model.Id.ToString("N"), "00000001", "model.onnx");
            File.Move(binary, binary + ".held");

            try
            {
                Reject(() => service.Insert(target, null, saved.Id));
            }
            finally
            {
                File.Move(binary + ".held", binary);
            }
            InspectionTool bad = ai with { Ai = ai.Ai! with { ManifestSha256 = new string('0', 64) } };
            Reject(() => service.Save(source with { Tools = [bad] }, null, [bad.Id], "Bad AI pin", "QA"));
        }

        internal static void VerifyUi(string root)
        {
            InspectionTool              tool    = new(Guid.NewGuid(), "UI test", ToolKind.Bright, true, null, 100, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3) { Flow = new FlowNode([], null, null, FlowCondition.Always, null, "UI") };
            Recipe                      recipe  = new(Guid.NewGuid(), 1, "UI", "", [tool]) { FlowParallelism                                                                    = 1 };
            string                      uiRoot  = Path.Combine(root, "subflow-ui-" + Guid.NewGuid().ToString("N"));
            SubflowTemplateService      service = new(uiRoot);
            SubflowTemplate             saved   = service.Save(recipe, null, [tool.Id], "UI fixture", "QA");
            using SubflowTemplateDialog dialog  = new(uiRoot, recipe, null, "QA", () => true);
            dialog.CreateControl();
            dialog.PerformLayout();
            CheckedListBox tools = (CheckedListBox)dialog.Controls.Find("_tools", true).Single();
            Require(tools.Items.Count == 1 && dialog.Controls.Find("_save",       true).Single().Enabled, "fixed tool checklist");
            dialog.GetType().GetMethod("SelectAllClicked", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, [null, EventArgs.Empty]);
            Require(tools.CheckedItems.Count == 1, "select all");
            dialog.GetType().GetMethod("FillTemplates", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, [service.List(), saved.Id]);
            Require(dialog.Controls.Find("_insert", true).Single().Enabled && dialog.Controls.Find("_details", true).Single().Text.Contains(saved.Sha256), "template selection and SHA evidence");
            using Bitmap bitmap = new(dialog.Width, dialog.Height);
            dialog.DrawToBitmap(bitmap, dialog.ClientRectangle);
            Reject(() => new SubflowTemplateDialog(uiRoot, recipe, null, "QA", () => false));
            Console.WriteLine("PASS Subflow UI: fixed Designer controls, selection, template evidence, authorization");
        }

        private static void Reject(Action action)
        {
            try
            {
                action();
            }
            catch(Exception e) when(e is ArgumentException or InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                return;
            }
            throw new InvalidOperationException("Invalid subflow operation accepted.");
        }

        private static void Require(bool ok, string message)
        {
            if(!ok)
            {
                throw new InvalidDataException("Subflow verification: " + message);
            }
        }
    }
}
