using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>保存開批計畫與不可覆寫的結批摘要，僅以已提交結果計算產量及週期。</summary>
    internal sealed class ProductionBatchRepository
    {
        /// <summary>限制外部 XML 的載入大小，避免無界配置。</summary>
        private const    long             MaximumDocumentBytes = 64 * 1024 * 1024;
        /// <summary>提供精確 RequestId 的已提交結果與完整性驗證。</summary>
        private readonly ResultRepository _results;

        /// <summary>批次檔案根目錄；與逐件 Results 分開，納入完整資料根備份。</summary>
        private readonly string _root;

        /// <summary>繫結資料根與既有逐件結果存放區。</summary>
        internal ProductionBatchRepository(string dataRoot, ResultRepository results) => (_root, _results) = (Path.Combine(Path.GetFullPath(dataRoot), "ProductionBatches"), results);

        /// <summary>先保存所有 RequestId，再允許呼叫端依此計畫逐件檢測。</summary>
        internal Plan Begin(PublishedRecipe recipe, string lot, string actor, string cameraId, string[] files, string serialPrefix)
        {
            RecipeRepository.VerifySnapshot(recipe, true);
            ArgumentNullException.ThrowIfNull(lot);
            ArgumentException.ThrowIfNullOrWhiteSpace(actor);
            ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);
            ArgumentNullException.ThrowIfNull(files);

            if(files.Length == 0)
            {
                throw new ArgumentException("開批需要至少一件工件。", nameof(files));
            }
            var items = files.Select((file, index) => new Workpiece(Guid.NewGuid(), string.IsNullOrEmpty(serialPrefix) ? Path.GetFileNameWithoutExtension(file) : files.Length == 1 ? serialPrefix : $"{serialPrefix}-{index + 1:D6}", Path.GetFullPath(file))).ToArray();

            if(items.Any(item => string.IsNullOrWhiteSpace(item.Serial)))
            {
                throw new ArgumentException("工件序號不可為空。", nameof(files));
            }
            var    plan      = new Plan(Guid.NewGuid(), DateTimeOffset.UtcNow, recipe.Recipe.Id, recipe.Recipe.Version, recipe.Hash, lot, actor, cameraId, items);
            string directory = DirectoryFor(plan.Id);
            Directory.CreateDirectory(directory);
            Write(Path.Combine(directory, "Plan.xml"), new XElement("ProductionBatch", new XAttribute("format", 1), new XAttribute("id", plan.Id), new XAttribute("startedUtc", plan.StartedUtc.ToString("O")), new XAttribute("recipeId", plan.RecipeId), new XAttribute("recipeVersion", plan.RecipeVersion), new XAttribute("recipeHash", plan.RecipeHash), new XElement("Lot", lot), new XElement("Actor", actor), new XElement("Camera", cameraId), new XElement("Workpieces", items.Select(item => new XElement("Workpiece", new XAttribute("requestId", item.RequestId), new XElement("Serial", item.Serial), new XElement("Source", item.Source))))));
            return plan;
        }

        /// <summary>重讀磁碟計畫，核對已提交結果後寫入結批；相同結批重試回傳既有摘要。</summary>
        internal Summary Close(Guid id, State state)
        {
            if(!Enum.IsDefined(state))
            {
                throw new ArgumentOutOfRangeException(nameof(state));
            }
            string    directory = DirectoryFor(id);
            using var lease     = new FileStream(Path.Combine(directory, "Batch.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var       plan      = LoadPlan(id);
            string    path      = Path.Combine(directory, "Closure.xml");

            if(File.Exists(path))
            {
                var saved = LoadClosed(id);

                if(saved.State != state)
                {
                    throw new InvalidOperationException("已結批狀態不可變更。");
                }
                return saved;
            }
            var records = ReadCommitted(plan);
            var summary = Summarize(plan, state, DateTimeOffset.UtcNow, records);

            if(state == State.Completed && (summary.Missing != 0 || records.Any(record => record.Status is not (InspectionStatus.OK or InspectionStatus.NG))))
            {
                throw new InvalidOperationException("缺少已保存結果或含檢測錯誤，不能標示正常結批。");
            }
            Write(path, Closure(summary));
            return summary;
        }

        /// <summary>載入並驗證開批計畫；沒有 Closure.xml 的計畫保留為尚未結批證據。</summary>
        internal Plan LoadPlan(Guid id)
        {
            var node = Read(Path.Combine(DirectoryFor(id), "Plan.xml"));

            if(node.Name != "ProductionBatch" || (int?)node.Attribute("format") != 1 || (Guid?)node.Attribute("id") != id)
            {
                throw new InvalidDataException("開批識別或格式不符。");
            }
            var plan = new Plan(id, DateTimeOffset.Parse((string)node.Attribute("startedUtc")!, CultureInfo.InvariantCulture), (Guid)node.Attribute("recipeId")!, (int)node.Attribute("recipeVersion")!, (string)node.Attribute("recipeHash")!, (string)node.Element("Lot")!, (string)node.Element("Actor")!, (string)node.Element("Camera")!, node.Element("Workpieces")!.Elements("Workpiece").Select(item => new Workpiece((Guid)item.Attribute("requestId")!, (string)item.Element("Serial")!, (string)item.Element("Source")!)).ToArray());

            if(plan.StartedUtc == default(DateTimeOffset) || plan.RecipeId == Guid.Empty || plan.RecipeVersion < 1 || plan.RecipeHash is null || plan.RecipeHash.Length != 64 || !plan.RecipeHash.All(Uri.IsHexDigit) || plan.Lot is null || string.IsNullOrWhiteSpace(plan.Actor) || string.IsNullOrWhiteSpace(plan.CameraId) || plan.Workpieces.Length == 0 || plan.Workpieces.Select(item => item.RequestId).Distinct().Count() != plan.Workpieces.Length || plan.Workpieces.Any(item => item.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(item.Serial) || string.IsNullOrWhiteSpace(item.Source)))
            {
                throw new InvalidDataException("開批計畫內容無效。");
            }
            return plan;
        }

        /// <summary>重新核對結批摘要與逐件保存結果，拒絕遺失、置換或被修改的統計。</summary>
        internal Summary LoadClosed(Guid id)
        {
            Plan     plan = LoadPlan(id);
            XElement node = Read(Path.Combine(DirectoryFor(id), "Closure.xml"));

            if(node.Name != "ProductionBatchClosure" || (Guid?)node.Attribute("id") != id || !Enum.TryParse<State>((string?)node.Attribute("state"), out State state) || !Enum.IsDefined(state))
            {
                throw new InvalidDataException("結批識別或狀態無效。");
            }
            Summary summary = Summarize(plan, state, DateTimeOffset.Parse((string)node.Attribute("closedUtc")!, CultureInfo.InvariantCulture), ReadCommitted(plan));

            if(summary.ClosedUtc < plan.StartedUtc || state == State.Completed && (summary.Missing != 0 || summary.Counts.ERROR + summary.Counts.TIMEOUT + summary.Counts.NOT_INSPECTED != 0) || !XNode.DeepEquals(node, Closure(summary)))
            {
                throw new InvalidDataException("結批摘要與已保存工件不符。");
            }
            return summary;
        }

        /// <summary>逐件驗證配方、批號、序號、操作者與相機，未提交的 RequestId 不計入完成。</summary>
        private InspectionRecord[] ReadCommitted(Plan plan)
        {
            List<InspectionRecord> records = new();

            foreach(Workpiece item in plan.Workpieces)
            {
                InspectionRecord? record = _results.Query(new ResultRepository.Filter(RequestId: item.RequestId), 1).SingleOrDefault();

                if(record is null)
                {
                    continue;
                }

                if(record.RecipeId != plan.RecipeId || record.RecipeVersion != plan.RecipeVersion || record.RecipeHash != plan.RecipeHash || record.Lot != plan.Lot || record.Serial != item.Serial || record.Actor != plan.Actor || record.CameraId != plan.CameraId || !string.Equals(record.Source, item.Source, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("批次工件與已保存結果識別不符。");
                }
                records.Add(record);
            }
            return records.ToArray();
        }

        /// <summary>以已保存狀態及 Runtime 週期建立統計，良率排除錯誤、逾時與未檢測。</summary>
        private static Summary Summarize(Plan plan, State state, DateTimeOffset closed, InspectionRecord[] records)
        {
            InspectionRecord[] judged = records.Where(record => record.Status is InspectionStatus.OK or InspectionStatus.NG).ToArray();
            return new Summary(plan, state, closed, new ResultRepository.Aggregate(records.LongCount(record => record.Status == InspectionStatus.OK), records.LongCount(record => record.Status == InspectionStatus.NG), records.LongCount(record => record.Status == InspectionStatus.ERROR), records.LongCount(record => record.Status == InspectionStatus.TIMEOUT), records.LongCount(record => record.Status == InspectionStatus.NOT_INSPECTED)), plan.Workpieces.Length - records.Length, judged.Length == 0 ? null : judged.Average(record => record.ElapsedMs));
        }

        /// <summary>建立可被逐件結果重算比對的結批 XML。</summary>
        private static XElement Closure(Summary value) => new("ProductionBatchClosure", new XAttribute("id", value.Plan.Id), new XAttribute("state", value.State), new XAttribute("closedUtc", value.ClosedUtc.ToString("O")), new XElement("OK", value.Counts.OK), new XElement("NG", value.Counts.NG), new XElement("ERROR", value.Counts.ERROR), new XElement("TIMEOUT", value.Counts.TIMEOUT), new XElement("NOT_INSPECTED", value.Counts.NOT_INSPECTED), new XElement("Missing", value.Missing), new XElement("Yield", value.Counts.Yield?.ToString("R", CultureInfo.InvariantCulture)), new XElement("MeanCycleMs", value.MeanCycleMs?.ToString("R", CultureInfo.InvariantCulture)));

        /// <summary>將有效批次識別解析至固定資料目錄。</summary>
        private string DirectoryFor(Guid id) => id == Guid.Empty ? throw new ArgumentException("批次識別不可為空。") : Path.Combine(_root, id.ToString("N"));

        /// <summary>以 SHA-256 envelope 及既有原子寫入保存不可覆寫文件。</summary>
        private static void Write(string path, XElement payload)
        {
            byte[] bytes    = ResultFileCodec.Utf8.GetBytes(payload.ToString(SaveOptions.DisableFormatting));
            byte[] envelope = ResultFileCodec.Utf8.GetBytes(new XElement("ProductionBatchEnvelope", new XAttribute("sha256", ResultFileCodec.Hash(bytes)), payload).ToString(SaveOptions.DisableFormatting));

            if(envelope.Length > MaximumDocumentBytes)
            {
                throw new InvalidDataException("批次文件過大。");
            }
            RecipeRepository.WriteAtomic(path, envelope, replace: false);
        }

        /// <summary>限制大小、禁止 DTD，並驗證批次 XML 的 SHA-256。</summary>
        private static XElement Read(string path)
        {
            using FileStream stream = File.OpenRead(path);

            if(stream.Length is <= 0 or > MaximumDocumentBytes)
            {
                throw new InvalidDataException("批次文件大小無效。");
            }
            using XmlReader reader   = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumDocumentBytes });
            XElement        envelope = XElement.Load(reader, LoadOptions.PreserveWhitespace);
            XElement        payload  = envelope.Elements().Single();

            if(envelope.Name != "ProductionBatchEnvelope" || (string?)envelope.Attribute("sha256") != ResultFileCodec.Hash(ResultFileCodec.Utf8.GetBytes(payload.ToString(SaveOptions.DisableFormatting))))
            {
                throw new InvalidDataException("批次文件 SHA-256 不符。");
            }
            return payload;
        }

        /// <summary>供完整備份驗證每份開批及已存在的結批摘要。</summary>
        internal static void ValidateArchive(string dataRoot)
        {
            string root = Path.Combine(dataRoot, "ProductionBatches");

            if(!Directory.Exists(root))
            {
                return;
            }
            ProductionBatchRepository repository = new(dataRoot, new ResultRepository(Path.Combine(dataRoot, "Results")));

            if(Directory.EnumerateFiles(root).Any())
            {
                throw new InvalidDataException("批次備份根目錄含未知檔案。");
            }

            foreach(string directory in Directory.EnumerateDirectories(root))
            {
                if(!Guid.TryParseExact(Path.GetFileName(directory), "N", out Guid id) || id == Guid.Empty)
                {
                    throw new InvalidDataException("批次備份目錄識別無效。");
                }

                if(Directory.EnumerateDirectories(directory).Any() || Directory.EnumerateFiles(directory).Any(path => Path.GetFileName(path) is not ("Plan.xml" or "Closure.xml" or "Batch.lock")))
                {
                    throw new InvalidDataException("批次備份含未知檔案。");
                }
                _ = repository.LoadPlan(id);

                if(File.Exists(Path.Combine(directory, "Closure.xml")))
                {
                    _ = repository.LoadClosed(id);
                }
            }
        }

        /// <summary>區分正常完成、操作停止與執行故障；缺少結批檔表示批次尚未結束。</summary>
        internal enum State
        {
            Completed,
            Stopped,
            Faulted,
        }

        /// <summary>開批時固定的工件識別、序號及來源。</summary>
        internal sealed record Workpiece(Guid RequestId, string Serial, string Source);

        /// <summary>保存批次、配方、操作者與預定工件的不可變磁碟計畫。</summary>
        internal sealed record Plan(Guid Id, DateTimeOffset StartedUtc, Guid RecipeId, int RecipeVersion, string RecipeHash, string Lot, string Actor, string CameraId, Workpiece[] Workpieces);

        /// <summary>由保存結果重建批次統計；未保存的工件獨立列為未完成。</summary>
        internal sealed record Summary(Plan Plan, State State, DateTimeOffset ClosedUtc, ResultRepository.Aggregate Counts, int Missing, double? MeanCycleMs)
        {
            /// <summary>顯示已結束批次的識別、產量、良率及已保存工件平均週期。</summary>
            internal string Display { get => $"批次 {Plan.Id.ToString("N")[..8]} · {Counts.Total}/{Plan.Workpieces.Length}" + $" · OK {Counts.OK} / NG {Counts.NG} / 錯誤 {Counts.ERROR + Counts.TIMEOUT + Counts.NOT_INSPECTED}" + $" · 良率 {(Counts.Yield is { } yield ? yield.ToString("P2", CultureInfo.CurrentCulture) : "—")}" + $" · 平均週期 {(MeanCycleMs is { } ms ? ms.ToString("F2", CultureInfo.CurrentCulture) + " ms" : "—")}"; }
        }
    }
}
