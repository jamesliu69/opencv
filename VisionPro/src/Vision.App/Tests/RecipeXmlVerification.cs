using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace VisionPro
{
    internal static class RecipeXmlVerification
    {
        internal static void Run(string root, byte[] golden, string? schemaPath = null)
        {
            string directory = Path.Combine(root, "recipe-xml-" + Guid.NewGuid().ToString("N"));
            var    repo      = new RecipeRepository(directory);
            InspectionTool Tool(ToolKind kind) => new(Guid.NewGuid(), kind.ToString(), kind, true, null, 10, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var timestamp = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.FromHours(8));

            var recipe = new Recipe(Guid.NewGuid(), 1, "產品 <A> & B\r\n測試", " \t ", [
                Tool(ToolKind.Bright),
                Tool(ToolKind.Dark),
                Tool(ToolKind.GoldenDifference) with { Region = new Roi(0, 0, 2, 2), Alignment = AlignmentMode.Translation },
                Tool(ToolKind.ImageQuality) with { Quality = new QualityLimits(16, 1.25, 65535, 2.5, 3.125) },
                Tool(ToolKind.QrCode) with { Qr = new QrLimits(1, 3, "文字 < & \"\r\n\t") },
                Tool(ToolKind.TemplateLocation) with { Template = new TemplateLimits(new Roi(0, 0, 3, 3), 0.75, 0.125) },
                Tool(ToolKind.Caliper) with { Caliper = new CaliperLimits(CaliperAxis.Vertical, EdgePolarity.Falling, 12.5, true, 1.25, 3.75) },
            ]) { CreatedBy = "", CreatedAt = timestamp, ModifiedBy = "工程師", ModifiedAt = timestamp.AddMinutes(5) };
            var originalCulture = CultureInfo.CurrentCulture;

            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                repo.SaveDraft(recipe, golden);
                var draft = repo.LoadDraft(recipe.Id);
                Require(draft.Recipe.Tools.SequenceEqual(recipe.Tools) && draft.Recipe with { Tools = recipe.Tools } == recipe && draft.Recipe.CreatedAt!.Value.Offset == timestamp.Offset && draft.GoldenSample!.SequenceEqual(golden), "全部 XML 工具、特殊字元或時區未能往返");
                string draftPath = Path.Combine(directory, "drafts", $"{recipe.Id:N}.xml");
                byte[] original  = File.ReadAllBytes(draftPath);
                var    doc       = XDocument.Load(draftPath, LoadOptions.PreserveWhitespace);

                if(schemaPath is not null)
                {
                    var       schemas = new XmlSchemaSet { XmlResolver = null };
                    using var reader  = XmlReader.Create(schemaPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                    schemas.Add(null, reader);
                    schemas.Compile();
                    doc.Validate(schemas, null);
                }
                Require(doc.Root!.Element("Payload")!.Element("Recipe")!.Element("Tools")!.Elements("Tool").Count() == 7, "XML 參數不是可直接讀取的結構");
                repo.SaveDraft(recipe with { Product = "新版本" }, golden);
                Require(File.ReadAllBytes(draftPath + ".bak").SequenceEqual(original), "草稿覆寫未保存上一版本");
                Require(repo.ListDrafts().Count == 1,                                  "備份誤列為配方");
                var v1 = repo.Publish(recipe,                          golden);
                var v2 = repo.Publish(recipe with { Product = "新版本" }, golden);
                Require(v1.Recipe.Version == 1 && v2.Recipe.Version == 2 && v1.Hash != v2.Hash && repo.ListPublished().Count == 2 && repo.LoadPublished(recipe.Id, 1).Hash == v1.Hash, "XML 發布歷史或不可變版本失敗");
                RecipeRepository.VerifySnapshot(v1, true);
                var preview = RecipeRepository.CreatePreview(v1.Recipe, golden);
                Require(preview.Hash == v1.Hash && !ReferenceEquals(preview.Recipe.Tools, recipe.Tools) && !ReferenceEquals(preview.GoldenSample, golden), "快照雜湊或深複製失敗");
                preview.GoldenSample![0] ^= 1;
                ExpectFailure(() => RecipeRepository.VerifySnapshot(preview, false));
                string export  = Path.Combine(directory, "export.vrecipe");
                var    package = new RecipePackage(repo, new AiModelRepository(Path.Combine(directory, "AI")));
                package.ExportPublished(recipe.Id, 1, export, "QA", _ => "Self-authored fixture; commercial use and redistribution permitted.");
                var imported = package.ImportDraft(export, "匯入者", _ => true);
                Require(imported.Recipe.Id != recipe.Id && !imported.Recipe.Tools.Select(t => t.Id).Intersect(recipe.Tools.Select(t => t.Id)).Any() && imported.GoldenSample!.SequenceEqual(golden), "XML 匯出匯入未保留資源或未隔離識別碼");
                var restored = repo.RestoreDraft(recipe.Id, 1, "還原者", true);
                Require(restored.Recipe.Product == recipe.Product && restored.Hash != v1.Hash, "發布版本還原草稿失敗");
                string publishedPath  = Path.Combine(directory, "published", $"{recipe.Id:N}", "00000001.xml");
                byte[] publishedBytes = File.ReadAllBytes(publishedPath);

                try
                {
                    var tampered = XDocument.Load(publishedPath, LoadOptions.PreserveWhitespace).Root!;
                    var payload  = tampered.Element("Payload")!;
                    payload.Element("Recipe")!.Element("Product")!.Value = "竄改";
                    File.WriteAllBytes(publishedPath, RecipeXml.Serialize(tampered));
                    ExpectFailure(() => repo.LoadPublished(recipe.Id, 1));

                    // 即使重新計算雜湊，未知欄位、缺少必要欄位與不標準值仍必須拒絕。
                    foreach(Action<XElement> mutate in new Action<XElement>[] { r => r.Add(new XElement("Unknown", "x")), r => r.Element("Product")!.Remove(), r => r.Add(new XElement("Product", "duplicate")), r => r.Element("Version")!.Value = "01", r => r.Element("Version")!.Value = "2" })
                    {
                        tampered = XElement.Parse(Encoding.UTF8.GetString(publishedBytes), LoadOptions.PreserveWhitespace);
                        payload  = tampered.Element("Payload")!;
                        mutate(payload.Element("Recipe")!);
                        tampered.SetAttributeValue("sha256", Convert.ToHexString(SHA256.HashData(RecipeXml.Serialize(payload))));
                        File.WriteAllBytes(publishedPath, RecipeXml.Serialize(tampered));
                        ExpectFailure(() => repo.LoadPublished(recipe.Id, 1));
                    }
                    File.WriteAllText(publishedPath, "<!DOCTYPE RecipeEnvelope [<!ENTITY x SYSTEM 'file:///C:/Windows/win.ini'>]><RecipeEnvelope sha256='x'>&x;</RecipeEnvelope>");
                    ExpectFailure(() => repo.LoadPublished(recipe.Id, 1));
                    File.WriteAllText(publishedPath, "<RecipeEnvelope>");
                    ExpectFailure(() => repo.LoadPublished(recipe.Id, 1));
                }
                finally
                {
                    File.WriteAllBytes(publishedPath, publishedBytes);
                }
                RecipeRepository.VerifySnapshot(repo.LoadPublished(recipe.Id, 1), true);
            }
            finally
            {
                CultureInfo.CurrentCulture = originalCulture;
            }
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void ExpectFailure(Action action)
        {
            try
            {
                action();
            }
            catch(InvalidDataException)
            {
                return;
            }
            throw new InvalidOperationException("無效配方未被 XML 完整性驗證拒絕。");
        }
    }
}
