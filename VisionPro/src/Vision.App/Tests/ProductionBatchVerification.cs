using System.Text;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>以真實 Runtime 與檔案結果驗證開結批、取消、故障、重試及完整性。</summary>
    internal static class ProductionBatchVerification
    {
        /// <summary>在獨立資料根建立批次 fixture，逐項核對計畫、結果與結批摘要。</summary>
        internal static void Run(string parent) => Task.Run(() => RunAsync(parent)).GetAwaiter().GetResult();

        /// <summary>覆蓋完整批次、部分停止、未完成與 ERROR 的計數及重新載入。</summary>
        private static async Task RunAsync(string parent)
        {
            string root = Path.Combine(parent, "production-batch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var    results = new ResultRepository(Path.Combine(root, "Results"));
            var    recipes = new RecipeRepository(Path.Combine(root, "Recipes"));
            var    runtime = new Runtime(results);
            var    batches = new ProductionBatchRepository(root, results);
            var    tool    = new InspectionTool(Guid.NewGuid(), "亮區", ToolKind.Bright, true, null, 200, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var    recipe  = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "開結批", "BATCH", [tool]), null);
            string good    = Path.Combine(root, "good.pgm"), bad = Path.Combine(root, "bad.pgm");
            File.WriteAllBytes(good, Encoding.ASCII.GetBytes("P5\n8 8\n255\n").Concat(new byte[64]).ToArray());
            File.WriteAllBytes(bad,  Encoding.ASCII.GetBytes("P5\n8 8\n255\n").Concat(Enumerable.Repeat((byte)255, 64)).ToArray());
            var complete = batches.Begin(recipe, "LOT-1", "QA", "batch-camera", [good, bad], "B");
            Check(complete.Workpieces.Select(item => item.RequestId).Distinct().Count() == 2 && complete.Workpieces[0].Serial == "B-000001", "開批工件識別及序號");

            foreach(var item in complete.Workpieces)
                await Inspect(item, "LOT-1");
            var summary = batches.Close(complete.Id, ProductionBatchRepository.State.Completed);
            Check(summary.Counts == new ResultRepository.Aggregate(1, 1, 0, 0, 0) && summary.Missing == 0 && summary.Counts.Yield == 0.5 && summary.MeanCycleMs > 0, "完整批次良率與週期");
            var reopened = new ProductionBatchRepository(root, new ResultRepository(Path.Combine(root, "Results")));
            Check(reopened.LoadClosed(complete.Id).Counts == summary.Counts && reopened.Close(complete.Id, ProductionBatchRepository.State.Completed).ClosedUtc == summary.ClosedUtc, "重啟及重試不重複計數");
            Reject(() => reopened.Close(complete.Id, ProductionBatchRepository.State.Stopped), "結批狀態不可改寫");
            var partial = batches.Begin(recipe, "LOT-1", "QA", "batch-camera", [good, bad], "B");
            await Inspect(partial.Workpieces[0], "LOT-1");
            Reject(() => batches.Close(partial.Id, ProductionBatchRepository.State.Completed), "缺件不得正常結批");
            var stopped = batches.Close(partial.Id, ProductionBatchRepository.State.Stopped);
            Check(stopped.Counts.OK == 1 && stopped.Counts.NG == 0 && stopped.Missing == 1 && stopped.Counts.Yield == 1, "同批號多批執行保持獨立，缺件不當 NG");
            var empty = batches.Begin(recipe, "LOT-2", "QA", "batch-camera", [good], "");
            Check(reopened.LoadPlan(empty.Id).Workpieces.Single().RequestId == empty.Workpieces.Single().RequestId, "中斷開批計畫可重新載入");
            var cancelled = batches.Close(empty.Id, ProductionBatchRepository.State.Stopped);
            Check(cancelled.Counts.Total == 0 && cancelled.Missing == 1 && cancelled.Counts.Yield is null && cancelled.MeanCycleMs is null, "取像前停止不產生良率或週期");
            string missing = Path.Combine(root, "missing.pgm");
            var    fault   = batches.Begin(recipe, "LOT-ERROR", "QA", "batch-camera", [missing], "ERROR");
            await Inspect(fault.Workpieces.Single(), "LOT-ERROR");
            var failed = batches.Close(fault.Id, ProductionBatchRepository.State.Faulted);
            Check(failed.Counts.ERROR == 1 && failed.Missing == 0 && failed.Counts.Yield is null && failed.MeanCycleMs is null, "已保存 ERROR 與未完成分開且不計良率週期");
            ProductionBatchRepository.ValidateArchive(root);
            var duplicateNames = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "同名疊圖", "OVERLAY", [tool, tool with { Id = Guid.NewGuid(), Threshold = 255 }]), null);

            using(var overlay = await runtime.InspectAsync(duplicateNames, bad, "OVERLAY", "OVERLAY", TimeSpan.FromSeconds(10), CancellationToken.None, render: true, actor: "QA"))
            {
                var saved = results.Query(new ResultRepository.Filter(RequestId: overlay.Record.RequestId), 1).Single();
                Check(saved.OverlayToolId == tool.Id && saved.Tools.Count(result => result.Name == tool.Name) == 2, "同名工具仍保留實際失敗疊圖來源 ID");
                var xml = ResultFileCodec.Encode(new ResultFileCodec.Stored(saved, "fixture", saved.CameraId!, "fixture", null, null, null));
                Check(ResultFileCodec.Decode(xml).Record.OverlayToolId == tool.Id, "疊圖來源 XML 往返");
                xml.Element("OverlayToolId")!.Remove();
                Check(ResultFileCodec.Decode(xml).Record.OverlayToolId is null, "舊 XML 缺可選來源 ID 仍可讀取");
                Reject(() => ResultFileCodec.ValidateFrame(saved with { OverlayToolId = Guid.NewGuid() }), "不存在的疊圖工具不可保存");
                Reject(() => ResultFileCodec.ValidateFrame(saved with { OverlayToolId = Guid.Empty }),     "空疊圖工具不可保存");
                xml.Add(new XElement("OverlayToolId", tool.Id.ToString("N")), new XElement("OverlayToolId", tool.Id.ToString("N")));
                Reject(() => ResultFileCodec.Decode(xml), "重複來源 ID 節點不得忽略");
            }
            ProductionBatchRepository.Plan wrong = batches.Begin(recipe, "EXPECTED", "QA", "batch-camera", [good], "MISMATCH");
            await Inspect(wrong.Workpieces.Single(), "OTHER");
            Reject(() => batches.Close(wrong.Id, ProductionBatchRepository.State.Completed), "拒絕不符開批計畫的結果");
            string closure = Path.Combine(root, "ProductionBatches", complete.Id.ToString("N"), "Closure.xml");
            File.WriteAllText(closure, File.ReadAllText(closure).Replace("<OK>1</OK>", "<OK>9</OK>"), new UTF8Encoding(false));
            Reject(() => batches.LoadClosed(complete.Id), "拒絕被修改的結批摘要");

            /// <summary>依開批 RequestId 走正式 Runtime 保存單件結果。</summary>
            async Task Inspect(ProductionBatchRepository.Workpiece item, string lot)
            {
                using InspectionOutput output = await runtime.InspectAsync(recipe, new FileImageSource(item.Source, "batch-camera"), item.Source, item.Serial, lot, TimeSpan.FromSeconds(10), CancellationToken.None, render: false, actor: "QA", requestId: item.RequestId);
                Check(results.Query(new ResultRepository.Filter(RequestId: item.RequestId), 1).Count == 1, "工件先保存再結批");
            }
        }

        /// <summary>在批次真值不符時回報具體失敗。</summary>
        private static void Check(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException("開結批驗證：" + message);
            }
        }

        /// <summary>確認不完整、衝突或竄改資料會被拒絕。</summary>
        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception error) when(error is InvalidDataException or InvalidOperationException)
            {
                return;
            }
            throw new InvalidDataException("開結批錯誤未被拒絕：" + message);
        }
    }
}
