using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace VisionPro
{
    internal static class RoiPipelineVerification
    {
        internal static void Run(string parent)
        {
            string root = Path.Combine(parent, "roi-pipeline-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            const int width     = 64, height = 64;
            string    source    = Path.Combine(root, "candidate.pgm");
            byte[]    pixels    = Enumerable.Repeat((byte)200, width * height).ToArray();
            byte[]    candidate = Encode(pixels), golden = Encode(new byte[width * height]);
            File.WriteAllBytes(source, candidate);

            RoiShape[] shapes =
            [
                new(RoiShapeKind.Rectangle, false, 8.5, 8.5, 6, 6, 0) { Locked = true },
                new(RoiShapeKind.Circle, false, 26, 26, 4, 0, 0),
                new(RoiShapeKind.Point, true, 26, 26, 0, 0, 0),
                new(RoiShapeKind.Polygon, false, 0, 0, 0, 0, 0, [new RoiVertex(40, 40), new RoiVertex(42, 40), new RoiVertex(40, 42)]),
            ];
            InspectionTool   tool    = new(Guid.NewGuid(), "多形狀", ToolKind.Bright, true, null, 128, 1, 3, 3, -1, AlignmentMode.Fixed, Morphology.None, 3) { Shapes = shapes };
            RecipeRepository repo    = new(Path.Combine(root, "Recipes"));
            ResultRepository results = new(Path.Combine(root, "Results"));
            Runtime          runtime = new(results);
            Recipe           recipe  = new(Guid.NewGuid(), 1, "ROI fixture", "MASK", [tool]);
            repo.SaveDraft(recipe, null);
            PublishedRecipe draft = repo.LoadDraft(recipe.Id);
            Require(draft.Recipe.Tools[0].Shapes is { Length: 4 } read && read[0].Locked && read[2].Exclude && read[3].Points!.SequenceEqual(shapes[3].Points!), "draft shape fields");
            PublishedRecipe published  = repo.Publish(draft.Recipe, null);
            string          recipePath = Path.Combine(root, "Recipes", "published", recipe.Id.ToString("N"), "00000001.xml");
            XmlSchemaSet    schema     = new() { XmlResolver = null };

            using(XmlReader reader = XmlReader.Create(Path.Combine(AppContext.BaseDirectory, "recipe-schema.xsd"), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            {
                schema.Add(null, reader);
            }
            schema.Compile();
            XDocument.Load(recipePath).Validate(schema, null);
            using InspectionOutput output = Inspect(published, "MASK-BRIGHT");
            Require(output.Record.Status == InspectionStatus.OK && output.Record.Tools[0].ToolVersion            == "ABI2/Bright/Mask1" && output.Record.Tools[0].Findings.Select(f => f.Area).Order().SequenceEqual([6, 12, 36]), "true union-minus-exclusion area");
            Require(output.DisplayImage is { } native           && NativePixelAccess.Read(native, 26, 26).MonoDn == 200                 && output.Overlay is not null,                                                             "native source retained independently of mask/overlay");
            InspectionRecord stored = results.Query(new ResultRepository.Filter(RequestId: output.Record.RequestId)).Single();
            Require(stored.Tools[0].Findings.SequenceEqual(output.Record.Tools[0].Findings) && results.ReadSource(stored.RequestId)!.SequenceEqual(candidate) && stored.SourceHash == ResultFileCodec.Hash(candidate), "XML/result/raw roundtrip");
            PublishedRecipe        difference = repo.Publish(recipe with { Tools = [tool with { Kind = ToolKind.GoldenDifference, MaxCount = 2, MinCount = 0 }] }, golden);
            using InspectionOutput ng         = Inspect(difference, "MASK-GOLDEN");
            Require(ng.Record.Status == InspectionStatus.NG && ng.Record.Tools[0].Findings.Select(f => f.Area).Order().SequenceEqual([6, 12, 36]), "golden mask NG with true areas");

            // Full-image source with no geometric shape allows publishing without knowing
            // candidate dimensions; a structurally valid but out-of-frame shape must fail closed at acquisition.
            PublishedRecipe        invalid = repo.Publish(recipe with { Tools = [tool with { Shapes = [new RoiShape(RoiShapeKind.Circle, false, 60, 60, 16, 0, 0)] }] }, null);
            using InspectionOutput failed  = Inspect(invalid, "MASK-OUTSIDE");
            Require(failed.Record.Status == InspectionStatus.ERROR && failed.Overlay is null && failed.DisplayImage is null, "actual image bounds fail closed");
            Reject(() => repo.SaveDraft(recipe with { Tools = [tool with { Region = new Roi(0, 0, 10, 10) }] },                                          null));
            Reject(() => repo.SaveDraft(recipe with { Tools = [tool with { UseFixture = true }] },                                                       null));
            Reject(() => repo.SaveDraft(recipe with { Tools = [tool with { Kind = ToolKind.GoldenDifference, Alignment = AlignmentMode.Translation }] }, golden));
            Reject(() => repo.SaveDraft(recipe with { Tools = [tool with { Kind = ToolKind.QrCode, Qr = new QrLimits(1, 1, "") }] },                     null));
            Reject(() => repo.SaveDraft(recipe with { Tools = [tool with { Shapes = [shapes[2]] }] },                                                    null));
            Reject(() => repo.SaveDraft(recipe with { Tools = [tool with { Shapes = [] }] },                                                             null));
            RecipePackage package = new(repo, new AiModelRepository(Path.Combine(root, "AI")));
            string        archive = Path.Combine(root, "shapes.vrecipe");
            package.ExportPublished(published.Recipe.Id, published.Recipe.Version, archive, "QA", _ => "Self-authored inspection fixture; commercial use and redistribution permitted.");
            PublishedRecipe imported = package.ImportDraft(archive, "QA", _ => true);
            Require(imported.Recipe.Id != recipe.Id && imported.Recipe.Tools[0].Shapes![3].Points!.SequenceEqual(shapes[3].Points!) && imported.Recipe.Tools[0].Shapes![0].Locked, "portable mask recipe");
            InspectionTool         prep    = tool with { Id = Guid.NewGuid(), Name = "前處理 1", Kind = ToolKind.Preprocess, Shapes = null, Preprocessing = new PreprocessingSettings(PreprocessingKind.BrightnessContrast, 1, 10, 0) };
            InspectionTool         prep2   = prep with { Id = Guid.NewGuid(), Name = "前處理 2" };
            PublishedRecipe        preview = RecipeRepository.CreatePreview(recipe with { Tools = [prep, prep2] }, null);
            using InspectionOutput stage   = runtime.InspectAsync(preview, source, "PREVIEW", "", TimeSpan.FromSeconds(10), CancellationToken.None, persist: false, render: true, renderToolId: prep.Id).GetAwaiter().GetResult();
            Require(stage.Record.Status == InspectionStatus.NOT_INSPECTED && stage.DisplayProcessed && stage.DisplayImage is { } display && NativePixelAccess.Read(display, 0, 0).MonoDn == 210 && results.Count(new ResultRepository.Filter()).Total == 3, "selected preprocessing stage uses actual native data without committing");
            Console.WriteLine("PASS geometric ROI pipeline: true areas 6/12/36, XML/XSD/package, fail closed, raw and stage pixels.");
            byte[]           Encode(byte[]           values)              => [.. Encoding.ASCII.GetBytes($"P5\n{width} {height}\n255\n"), .. values];
            InspectionOutput Inspect(PublishedRecipe item, string serial) => runtime.InspectAsync(item, source, serial, "MASK", TimeSpan.FromSeconds(10), CancellationToken.None).GetAwaiter().GetResult();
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
            catch(Exception error) when(error is ArgumentException or InvalidDataException)
            {
                return;
            }
            throw new InvalidDataException("Invalid ROI configuration accepted.");
        }
    }

    internal sealed partial class RoiEditorDialog
    {
        internal static void VerifyUi()
        {
            using VisionImage     image  = NativeInspector.FromSamples(new byte[80 * 60], 80, 60, 80, PixelFormatKind.Mono8);
            using RoiEditorDialog editor = new(image, new Roi(10, 10, 10, 10), null);
            editor.CreateControl();

            void Require(bool condition, string detail)
            {
                if(!condition)
                {
                    throw new InvalidDataException(detail);
                }
            }

            editor._kind.SelectedItem = RoiShapeKind.Circle;
            editor._x.Value           = 30;
            editor._y.Value           = 20;
            editor._width.Value       = 10;
            editor.AddShape();
            Require(editor._shapes.Count == 2 && editor._shapes[1].Kind == RoiShapeKind.Circle, "ROI add circle");
            editor.RefreshShapes([0, 1]);
            editor._moveX.Value  = 3;
            editor._moveY.Value  = 2;
            editor._scale.Value  = 1;
            editor._rotate.Value = 30;
            editor.TransformSelected();
            Require(editor._shapes[0].Kind == RoiShapeKind.RotatedRectangle && editor._shapes[0].AngleDegrees == 30 && editor._shapes[1].X == 33 && editor._shapes[1].Y == 22, "ROI group move/rotate");
            editor.SetLocked(true);
            Require(editor._shapes.All(s => s.Locked), "ROI group lock");

            try
            {
                editor.TransformSelected();
                throw new InvalidDataException("locked ROI changed");
            }
            catch(InvalidOperationException)
            {
            }
            editor.CopySelected();
            Require(editor._shapes.Count == 4 && editor._shapes.Skip(2).All(s => !s.Locked), "ROI copy independently unlocks copies");
            editor.Restore(editor._undo, editor._redo);
            Require(editor._shapes.Count == 2 && editor._shapes.All(s => s.Locked), "ROI undo");
            editor.Restore(editor._redo, editor._undo);
            Require(editor._shapes.Count == 4, "ROI redo");
            editor.RefreshShapes([2, 3]);
            editor.DeleteSelected();
            Require(editor._shapes.Count == 2, "ROI group delete");
            editor.RefreshShapes([1]);
            editor.SetLocked(false);
            editor._exclude.Checked = true;
            editor.ApplyShape();
            Require(editor._shapes[1].Exclude, "ROI exclusion");
            editor.Accept();
            Require(editor.DialogResult == DialogResult.OK && editor.Result is { Length: 2 } && editor.Result[0].Locked && editor.Result[1].Exclude, "ROI editor confirmed data");
            using Bitmap bitmap = new(editor.Width, editor.Height);
            editor.DrawToBitmap(bitmap, editor.ClientRectangle);
            Console.WriteLine("PASS ROI editor multi-select, rotation/translation, lock/copy/undo/redo/exclusion and fixed controls.");
        }
    }
}
