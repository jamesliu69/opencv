using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace VisionPro
{
    internal sealed record RecipeReviewField(string      Key,     string Section,   string  Parameter, string  Value);
    internal sealed record RecipeReviewDifference(string Section, string Parameter, string? Before,    string? After);

    /// <summary>Read-only review of canonical immutable parameters; no raw Base64 images or executable settings.</summary>
    internal static class RecipeReviewService
    {
        private static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Id"]               = "識別碼", ["Version"]              = "版本", ["Product"]                 = "產品", ["PartNumber"]            = "料號", ["CreatedBy"]                   = "建立者", ["CreatedAt"]               = "建立時間", ["ModifiedBy"]                        = "修改者", ["ModifiedAt"]              = "修改時間", ["PublishedBy"]            = "發佈者", ["PublishedAt"]        = "發佈時間",
            ["Name"]             = "名稱", ["Kind"]                  = "種類", ["Enabled"]                 = "啟用", ["Region"]                = "矩形 ROI", ["Shapes"]                  = "幾何 ROI", ["Shape"]                = "形狀", ["Points"]                              = "頂點", ["Point"]                    = "點", ["Exclude"]                   = "排除", ["Locked"]              = "鎖定",
            ["X"]                = "X", ["Y"]                      = "Y", ["Width"]                    = "寬度", ["Height"]                = "高度", ["AngleDegrees"]                = "角度 (°)", ["Threshold"]            = "門檻 (DN)", ["MinArea"]                        = "最小面積", ["MinCount"]               = "最少數量", ["MaxCount"]               = "最多數量", ["MaxItemArea"]       = "最大物件面積",
            ["Alignment"]        = "配準", ["Morphology"]            = "形態學", ["KernelSize"]             = "核大小", ["UseFixture"]           = "使用 Fixture", ["Quality"]             = "影像品質", ["Qr"]                     = "QR", ["Template"]                            = "模板定位", ["ReferenceRegion"]        = "基準圖檢區", ["MinimumScore"]          = "最低相似度", ["MinimumPeakGap"]   = "最低次佳分差",
            ["EstablishFixture"] = "建立 Fixture", ["Pattern"]       = "多角度比例定位", ["Caliper"]            = "邊緣量測", ["Advanced"]            = "進階量測", ["Preprocessing"]             = "前處理", ["PreprocessingSteps"]      = "工具前處理序列", ["Step"]                           = "步驟", ["AutomaticRoi"]             = "自動 ROI", ["CandidateMaximumArea"] = "候選最大面積", ["Ai"]              = "AI 推論",
            ["Barcode"]          = "條碼", ["Ocr"]                   = "OCR / OCV", ["ExpectedText"]     = "精確比對文字", ["MinimumConfidence"] = "最低信心", ["ModelId"]                   = "模型 ID", ["ModelVersion"]          = "模型版本", ["ManifestSha256"]                    = "Manifest SHA-256", ["DataSha256"] = "資料 SHA-256", ["Calibration"]      = "內參校正", ["PlanarCalibration"] = "平面校正",
            ["Payload"]          = "快照", ["Nominal"]               = "標稱值", ["Minimum"]                = "下限", ["Maximum"]               = "上限", ["Metric"]                      = "量測項目", ["Parameter1"]             = "參數 1", ["Parameter2"]                        = "參數 2", ["ApplyToGolden"]          = "基準圖同步處理", ["CreatedUtc"]          = "建立 UTC", ["ExpiresUtc"]      = "到期 UTC",
            ["Actor"]            = "操作者", ["CameraMatrix"]         = "相機矩陣", ["Distortion"]            = "畸變係數", ["Samples"]             = "校正樣本", ["Board"]                     = "標準板", ["RmsPx"]                   = "重投影 RMS (px)", ["Plane"]                     = "校正影像平面", ["Acquisition"]          = "取像規格", ["CameraId"]               = "邏輯相機識別", ["PixelFormat"]     = "像素格式",
            ["Lighting"]         = "手動光源宣告", ["SetupNotes"]        = "設定說明（人工確認）", ["FlowParallelism"] = "DAG 最大平行數", ["Flow"]           = "流程節點", ["Dependencies"]              = "必要依賴", ["ImageInput"]             = "影像來源", ["FixtureInput"]                      = "Fixture 來源", ["Condition"]        = "執行條件", ["ConditionInput"]         = "判定來源", ["Group"]             = "工具群組",
            ["Feature"]          = "特徵定位", ["MaximumAnomalyScore"] = "異常分數上限", ["Composite"]           = "複合量測", ["World"]               = "世界座標", ["Edges"]                     = "雙邊緣", ["SecondRegion"]            = "第二檢區", ["MaximumRmsPx"]                      = "最大擬合 RMS (px)", ["Position"]      = "中心位置允收", ["NominalX"]             = "標稱 X (px)", ["NominalY"]     = "標稱 Y (px)",
            ["ToleranceX"]       = "公差 ±X (px)", ["ToleranceY"]    = "公差 ±Y (px)", ["Registration"]    = "相位／ECC 配準", ["MaximumShiftPx"] = "搜尋位移上限 (px)", ["MinimumCorrelation"] = "最低相關係數", ["MinimumPhaseResponse"] = "最低 Phase response", ["AcceptedMaximumShift"] = "中心位移允收 (px)",
        };

        internal static IReadOnlyList<RecipeReviewField> Fields(PublishedRecipe snapshot)
        {
            RecipeRepository.VerifySnapshot(snapshot, production: true);
            var root   = RecipeXml.CreatePayload(snapshot.Recipe, null).Element("Recipe")!;
            var fields = new List<RecipeReviewField> { new("meta/hash", "配方", "快照 SHA-256", snapshot.Hash), new("meta/golden", "配方", "標準樣本", snapshot.GoldenSample is { } golden ? $"{golden.LongLength:N0} bytes · SHA-256 {ResultFileCodec.Hash(golden)}" : "未設定") };

            foreach(var element in root.Elements().Where(e => e.Name != "Tools"))
            {
                string section = element.Name.LocalName is "Calibration" or "PlanarCalibration" ? Label(element.Name.LocalName) : "配方";
                Add(element, "recipe/" + element.Name.LocalName, section, Label(element.Name.LocalName), fields);
            }
            int index = 0;

            foreach(var element in root.Element("Tools")!.Elements("Tool"))
            {
                var    tool    = snapshot.Recipe.Tools[index];
                string key     = "tool/" + tool.Id.ToString("N");
                string section = $"工具 {tool.Name} ({tool.Id.ToString("N")[..8]})";
                fields.Add(new RecipeReviewField(key + "/order", section, "執行順序", (++index).ToString(CultureInfo.InvariantCulture)));

                foreach(XElement child in element.Elements())
                {
                    Add(child, key + "/" + child.Name.LocalName, section, Label(child.Name.LocalName), fields);
                }
            }
            return fields.AsReadOnly();
        }

        internal static IReadOnlyList<RecipeReviewDifference> Compare(PublishedRecipe before, PublishedRecipe after)
        {
            if(before.Recipe.Id != after.Recipe.Id)
            {
                throw new ArgumentException("請比較同一 Recipe ID 的不同不可變版本。");
            }
            IReadOnlyList<RecipeReviewField>      oldFields   = Fields(before);
            IReadOnlyList<RecipeReviewField>      newFields   = Fields(after);
            Dictionary<string, RecipeReviewField> oldMap      = oldFields.ToDictionary(x => x.Key, StringComparer.Ordinal);
            Dictionary<string, RecipeReviewField> newMap      = newFields.ToDictionary(x => x.Key, StringComparer.Ordinal);
            List<RecipeReviewDifference>          differences = new();

            foreach(string key in oldFields.Select(x => x.Key).Concat(newFields.Select(x => x.Key)).Distinct(StringComparer.Ordinal))
            {
                oldMap.TryGetValue(key, out RecipeReviewField? left);
                newMap.TryGetValue(key, out RecipeReviewField? right);

                if(left?.Value == right?.Value && left is null == right is null)
                {
                    continue;
                }
                RecipeReviewField field = right ?? left!;
                differences.Add(new RecipeReviewDifference(field.Section, field.Parameter, left?.Value, right?.Value));
            }
            return differences.AsReadOnly();
        }

        internal static string Describe(PublishedRecipe snapshot, int maximumCharacters = 256 * 1024)
        {
            IReadOnlyList<RecipeReviewField> fields  = Fields(snapshot);
            StringBuilder                    text    = new();
            string?                          section = null;
            int                              count   = 0;

            foreach(RecipeReviewField field in fields)
            {
                if(text.Length + field.Value.Length + field.Parameter.Length + field.Section.Length + 100 > maximumCharacters)
                {
                    text.AppendLine($"… 另有 {fields.Count - count:N0} 個欄位，請使用「完整參數」檢視器。");
                    break;
                }

                if(section != field.Section)
                {
                    section = field.Section;
                    text.AppendLine().AppendLine("【" + section + "】");
                }
                text.AppendLine(field.Parameter + "：" + field.Value);
                count++;
            }
            return text.ToString();
        }

        private static string Label(string value) => Labels.TryGetValue(value, out string? text) ? text : value;

        private static void Add(XElement element, string key, string section, string parameter, List<RecipeReviewField> fields)
        {
            foreach(XAttribute attribute in element.Attributes())
            {
                fields.Add(new RecipeReviewField(key + "/@" + attribute.Name.LocalName, section, parameter + " / " + Label(attribute.Name.LocalName), attribute.Value));
            }

            if(!element.HasElements)
            {
                string value = element.Value;

                if(element.Name == "Kind" && Enum.TryParse<ToolKind>(value, false, out ToolKind kind) && Enum.IsDefined(kind))
                {
                    value += " (" + ToolEditor.DisplayKind(kind) + ")";
                }
                fields.Add(new RecipeReviewField(key, section, parameter, value));
                return;
            }
            Dictionary<string, int> counts  = element.Elements().GroupBy(e => e.Name.LocalName).ToDictionary(g => g.Key, g => g.Count());
            Dictionary<string, int> indices = new(StringComparer.Ordinal);

            foreach(XElement child in element.Elements())
            {
                string name = child.Name.LocalName;
                int    i    = indices.TryGetValue(name, out int n) ? n : 0;
                indices[name] = i + 1;
                string suffix = counts[name] > 1 ? $" [{i + 1}]" : "";
                Add(child, key + "/" + name + ":" + i, section, parameter + " / " + Label(name) + suffix, fields);
            }
        }
    }
}
