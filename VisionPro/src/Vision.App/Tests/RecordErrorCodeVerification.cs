using Microsoft.VisualBasic.FileIO;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>驗證錯誤代碼分類、正式結果往返與舊格式 XML／CSV 位元組相容性。</summary>
    internal static class RecordErrorCodeVerification
    {
        /// <summary>透過 Runtime、ResultRepository 與正式匯出路徑驗證 ErrorCode。</summary>
        internal static void Run(string parent)
        {
            string work = Path.Combine(parent, "record-error-code-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            VerifyLegacyFormat(work);

            string goodPath = Path.Combine(work, "good.pgm");
            string ngPath   = Path.Combine(work, "ng.pgm");
            string badPath  = Path.Combine(work, "bad.bin");
            File.WriteAllBytes(goodPath, [.. "P5\n4 2\n255\n"u8, 0, 0, 0, 0, 0, 0, 0, 0]);
            File.WriteAllBytes(ngPath,   [.. "P5\n4 2\n255\n"u8, 0, 0, 0, 0, 0, 255, 0, 0]);
            File.WriteAllBytes(badPath,  [0x41, 0x42, 0x43]);

            var recipes = new RecipeRepository(Path.Combine(work, "Recipes"));
            var results = new ResultRepository(Path.Combine(work, "Results"));
            var tool    = new InspectionTool(Guid.NewGuid(), "亮區", ToolKind.Bright, true, null, 128, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var normal  = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "ErrorCode", "EC", [tool with { Enabled = false }, tool with { Id = Guid.NewGuid(), Name = "啟用判定" }]), null);
            var invalid = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "ToolError", "TE", [tool with { Region = new Roi(60, 60, 8, 8) }]), null);
            var prep    = normal with { Recipe = normal.Recipe with { Product = "篡改快照" } };
            var runtime = new Runtime(results);

            InspectionRecord toolError = Inspect(runtime, invalid, goodPath, "TOOL-ERROR");
            InspectionRecord timeout   = Inspect(runtime, normal, goodPath, "TIMEOUT", timeout: TimeSpan.FromTicks(1));
            using CancellationTokenSource cancelled = new();
            cancelled.Cancel();
            InspectionRecord cancellation = Inspect(runtime, normal, goodPath, "CANCELLED", cancellation: cancelled.Token);
            InspectionRecord acquisition  = Inspect(runtime, normal, badPath,  "ACQUISITION");
            InspectionRecord recipeError = Inspect(runtime, prep,    goodPath, "RECIPE-ERROR");
            InspectionRecord diskSpace   = Inspect(new Runtime(results, freeBytes: () => 0), normal, goodPath, "DISK-SPACE");
            int capacityReads = 0;
            InspectionRecord internalError = Inspect(new Runtime(results, freeBytes: () => Interlocked.Increment(ref capacityReads) == 1 ? throw new InvalidOperationException("容量讀取測試故障。") : 1L << 40), normal, goodPath, "INTERNAL-ERROR");
            InspectionRecord ok          = Inspect(runtime, normal, goodPath, "NORMAL-OK");
            InspectionRecord ng          = Inspect(runtime, normal, ngPath,   "NORMAL-NG");

            IReadOnlyList<(InspectionRecord Record, string Code, InspectionStatus Status, string Classification)> failures =
            [
                (toolError,     "TOOL_ERROR",        InspectionStatus.ERROR,         "工具步驟例外或失敗結果"),
                (timeout,       "TIMEOUT",           InspectionStatus.TIMEOUT,       "超過檢測時限"),
                (cancellation,  "CANCELLED",         InspectionStatus.NOT_INSPECTED, "呼叫端取消"),
                (acquisition,   "ACQUISITION_ERROR", InspectionStatus.ERROR,         "影像來源解碼失敗"),
                (recipeError,   "RECIPE_ERROR",      InspectionStatus.ERROR,         "工具執行前配方快照驗證失敗"),
                (diskSpace,     "DISK_SPACE",        InspectionStatus.ERROR,         "取像前容量不足"),
                (internalError, "INTERNAL_ERROR",    InspectionStatus.ERROR,         "未分類的 Runtime 例外"),
            ];
            foreach(var item in failures)
            {
                Require(item.Record.Status == item.Status, $"{item.Classification} 狀態錯誤：{item.Record.Status}");
                Require(ErrorCode(item.Record) == item.Code, $"{item.Classification} 應為 {item.Code}，實際為 {ErrorCode(item.Record) ?? "(null)"}。");
            }
            Require(typeof(InspectionRecord).GetProperty("ErrorCode") is not null && typeof(ToolResult).GetProperty("ErrorCode") is not null, "InspectionRecord 或 ToolResult 缺少 ErrorCode 屬性。");
            Require(ErrorCode(toolError.Tools.Single()) == "TOOL_ERROR", "工具步驟錯誤未保留 TOOL_ERROR。");
            Require(cancellation.Tools.All(row => row.Status == InspectionStatus.NOT_INSPECTED && ErrorCode(row) is null), "取消後未執行的工具不得取得錯誤代碼。");
            Require(ErrorCode(ok) is null && ErrorCode(ng) is null && ok.Status == InspectionStatus.OK && ng.Status == InspectionStatus.NG, "正常 OK／NG 紀錄不得包含 ErrorCode。");
            Require(ok.Tools[0].Status == InspectionStatus.NOT_INSPECTED && ErrorCode(ok.Tools[0]) is null, "未執行工具的 ErrorCode 必須為 null。");

            List<(InspectionRecord Record, string Code)> all = failures.Select(item => (item.Record, item.Code)).ToList();
            all.Add((ok, ""));
            all.Add((ng, ""));

            foreach(var item in all)
            {
                VerifyPersisted(results, Path.Combine(work, "Results"), item.Record, item.Code);
            }
            results.CheckHealth();
            ResultRepository reopened = new(Path.Combine(work, "Results"));
            reopened.CheckHealth();
            string export = Path.Combine(work, "export.csv");
            reopened.ExportCsv(export);

            foreach(var item in failures)
            {
                string[] row = ReadCsvRow(export, item.Record.RequestId.ToString("N"), hasHeader: true);
                Require(row[13] == item.Code, $"ExportCsv 未輸出 {item.Code}。");
            }
            Console.WriteLine($"PASS RecordErrorCodeVerification: {failures.Count} 分類、OK/NG 相容性、舊 XML／CSV 與匯出");
        }

        /// <summary>建立並讀回不含 ErrorCode 的固定舊格式 XML，核對 XML 位元組與 CSV 基線列。</summary>
        private static void VerifyLegacyFormat(string root)
        {
            Guid request = Guid.ParseExact("00000000000000000000000000000001", "N");
            var record = new InspectionRecord(request, "LEGACY-001", "LOT-01", new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero), Guid.ParseExact("00000000000000000000000000000002", "N"), 1, "recipe-hash", "legacy-source", "", InspectionStatus.ERROR, 1.25, "legacy detail", [])
            {
                Actor    = "fixture-actor",
                CameraId = "fixture-camera",
                TriggerId = Guid.ParseExact("00000000000000000000000000000003", "N"),
            };
            var stored = new ResultFileCodec.Stored(record, "fixture-machine", "fixture-camera", "VisionPro-ABI-2", null, null, null);
            XElement encoded = ResultFileCodec.Encode(stored);
            Require(encoded.Element("ErrorCode") is null && encoded.Element("Tools")!.Elements("Tool").All(tool => tool.Element("ErrorCode") is null), "舊格式 fixture 不應含 ErrorCode 節點。");
            string path = Path.Combine(root, "legacy-record.xml");
            ResultFileCodec.WriteXml(path, encoded);
            Require(ResultFileCodec.Hash(File.ReadAllBytes(path)) == "E1E74CBFDF94C30650EF159D2E4276D6331E5254BDD3E7D6C6B0AE4A13ACCC25", "舊格式 Record.xml 位元組與修改前基線不同。");
            ResultFileCodec.Stored loaded = ResultFileCodec.Decode(ResultFileCodec.ReadXml(path));
            const string expected = "\"00000000000000000000000000000001\",\"2024-01-02T03:04:05.0000000+00:00\",\"LEGACY-001\",\"LOT-01\",\"fixture-camera\",\"\",\"00000000000000000000000000000001\",\"00000000000000000000000000000002\",\"1\",\"recipe-hash\",\"ERROR\",\"1.25\",\"0\",\"\",\"\",\"legacy detail\",\"fixture-actor\",\"fixture-machine\",\"VisionPro-ABI-2\",\"legacy-source\",\"\",\"00000000000000000000000000000003\",\"\",\"\",\"\",\"\",\"\"";
            Require(ResultFileCodec.InspectionRow(loaded, "legacy") == expected, "舊格式 Record.xml 重算的 CSV 列與基線位元組不同。");
        }

        /// <summary>以正式 Runtime API 執行一次檢測並回傳已提交紀錄。</summary>
        private static InspectionRecord Inspect(Runtime runtime, PublishedRecipe recipe, string source, string serial, TimeSpan? timeout = null, CancellationToken cancellation = default(CancellationToken))
        {
            using InspectionOutput output = runtime.InspectAsync(recipe, source, serial, "ERROR-CODE", timeout ?? TimeSpan.FromSeconds(10), cancellation, requestId: Guid.NewGuid()).GetAwaiter().GetResult();
            return output.Record;
        }

        /// <summary>核對已提交 XML、逐筆與每日 CSV、解碼模型及工具錯誤代碼。</summary>
        private static void VerifyPersisted(ResultRepository results, string root, InspectionRecord expected, string code)
        {
            InspectionRecord loaded = results.Query(new ResultRepository.Filter(RequestId: expected.RequestId), 1).Single();
            Require(ErrorCode(loaded) == (code.Length == 0 ? null : code), "查詢結果的 ErrorCode 不一致。");
            string directory = FindRecordDirectory(root, expected.RequestId);
            XElement xml = ResultFileCodec.ReadXml(Path.Combine(directory, "Record.xml"));
            Require(xml.Element("ErrorCode")?.Value == (code.Length == 0 ? null : code), "Record.xml ErrorCode 不一致。");

            if(code.Length > 0)
            {
                string[] children = xml.Elements().Select(element => element.Name.LocalName).ToArray();
                Require(Array.IndexOf(children, "ErrorCode") == Array.IndexOf(children, "Detail") + 1, "Record.xml 的 ErrorCode 位置不符合格式約定。");
            }
            foreach(ToolResult tool in expected.Tools)
            {
                XElement node = xml.Element("Tools")!.Elements("Tool").Single(element => (string?)element.Attribute("id") == tool.ToolId.ToString("N"));
                Require(node.Element("ErrorCode")?.Value == ErrorCode(tool), "工具 XML ErrorCode 不一致。");

                if(ErrorCode(tool) is not null)
                {
                    string[] children = node.Elements().Select(element => element.Name.LocalName).ToArray();
                    Require(Array.IndexOf(children, "ErrorCode") == Array.IndexOf(children, "Detail") + 1, "Tool XML 的 ErrorCode 位置不符合格式約定。");
                }
            }
            string[] localRow = ReadCsvRow(Path.Combine(directory, "Inspection.csv"), expected.RequestId.ToString("N"), hasHeader: false);
            Require(localRow[13] == code, "逐筆 Inspection.csv ErrorCode 不一致。");
            string statusDirectory = Directory.GetParent(directory)!.FullName;
            string dayDirectory    = Directory.GetParent(statusDirectory)!.FullName;
            string[] dailyRow = ReadCsvRow(Path.Combine(dayDirectory, "Inspection.csv"), expected.RequestId.ToString("N"), hasHeader: true);
            Require(dailyRow[13] == code, "每日 Inspection.csv ErrorCode 不一致。");
        }

        /// <summary>讀取已提交結果目錄，並以 RequestId 精確定位檢測資料夾。</summary>
        private static string FindRecordDirectory(string root, Guid requestId)
        {
            return Directory.EnumerateFiles(root, "Record.xml", System.IO.SearchOption.AllDirectories)
                            .Select(path => Path.GetDirectoryName(path) ?? throw new InvalidDataException("Record.xml 缺少父目錄。"))
                            .Single(path => Path.GetFileName(path).EndsWith(requestId.ToString("N"), StringComparison.Ordinal));
        }

        /// <summary>以 CSV parser 讀取指定 RequestId 的完整資料列。</summary>
        private static string[] ReadCsvRow(string path, string requestId, bool hasHeader)
        {
            using TextFieldParser parser = new(path, ResultFileCodec.Utf8);
            parser.SetDelimiters(",");
            string[]? header = hasHeader ? parser.ReadFields() : null;
            int requestColumn = hasHeader ? Array.IndexOf(header!, "RequestId") : 0;

            while(!parser.EndOfData)
            {
                string[] row = parser.ReadFields()!;

                if(row[requestColumn] == requestId)
                {
                    return row;
                }
            }
            throw new InvalidDataException("CSV 缺少 RequestId：" + requestId);
        }

        /// <summary>以反射讀取欄位，讓此驗證在新增模型屬性前仍可先執行基線檢查。</summary>
        private static string? ErrorCode(object value) => value.GetType().GetProperty("ErrorCode")?.GetValue(value) as string;

        /// <summary>驗證條件不符時中止本次結果回歸。</summary>
        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException("Record error code: " + message);
            }
        }
    }
}
