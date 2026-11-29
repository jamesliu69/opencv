using Microsoft.VisualBasic.FileIO;

namespace VisionPro;

/// <summary>驗證 SPC 規格 XML、安全邊界、能力指標前提與子組資料流。</summary>
internal static class CapabilitySpecificationVerification
{
    /// <summary>執行多 Recipe 原子保存、namespace 拒絕、並行寫入及能力分析驗證。</summary>
    internal static void Run(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Directory.CreateDirectory(root);
        VerifyMultiRecipeAtomicSave(root);
        VerifySpecificationXml(root);
        VerifyConcurrentSave(root);
        VerifySubgroupAnalysis(root);
    }

    /// <summary>以第二個目的檔的 Windows 分享鎖驗證多 Recipe 失敗復原及重試。</summary>
    private static void VerifyMultiRecipeAtomicSave(string root)
    {
        string dataRoot = Path.Combine(root, "atomic-save");
        var store = new CapabilitySpecificationStore(dataRoot);
        Guid firstRecipeId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        Guid secondRecipeId = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var firstKey = Key(new(firstRecipeId, 1, "atomic-first"), "Atomic first");
        var secondKey = Key(new(secondRecipeId, 1, "atomic-second"), "Atomic second");
        var previousSecond = new QualityStatistics.CapabilitySpecification(
            secondKey, 1, 10, "原始規格", false, false, false, null, SubgroupMode.ByLot);
        var newFirst = new QualityStatistics.CapabilitySpecification(
            firstKey, 2, 12, "更新第一份", false, false, false, null, SubgroupMode.ByLot);
        var newSecond = new QualityStatistics.CapabilitySpecification(
            secondKey, 3, 13, "更新第二份", false, false, false, null, SubgroupMode.ByLot);
        store.Save([previousSecond]);

        string directory = Path.Combine(dataRoot, "Config", "Specifications");
        string firstPath = Path.Combine(directory, firstRecipeId.ToString("N") + ".xml");
        string secondPath = Path.Combine(directory, secondRecipeId.ToString("N") + ".xml");
        byte[] previousSecondBytes = File.ReadAllBytes(secondPath);
        Require(!File.Exists(firstPath), "多 Recipe 原子保存 fixture 的第一個目標檔應不存在。");
        Exception? saveFailure = null;
        using (new FileStream(secondPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { store.Save([newFirst, newSecond]); }
            catch (Exception ex) { saveFailure = ex; }
            Require(saveFailure is IOException, "鎖住第二個 Recipe 目標時 Save 應回報提交失敗。");
            Require(!File.Exists(firstPath) &&
                File.ReadAllBytes(secondPath).AsSpan().SequenceEqual(previousSecondBytes),
                "多 Recipe 原子保存失敗後，原先不存在的檔案必須仍不存在且既有檔案位元組不變。");
            Require(!Directory.EnumerateFiles(directory).Any(path =>
                    path.EndsWith(".spc-tmp", StringComparison.Ordinal) ||
                    path.EndsWith(".spc-rollback-tmp", StringComparison.Ordinal)),
                "多 Recipe 保存失敗後不應殘留暫存檔。");
        }

        store.Save([newFirst, newSecond]);
        var loaded = store.LoadForRecipes([firstRecipeId, secondRecipeId]);
        Require(File.Exists(firstPath) && File.Exists(secondPath) &&
            loaded.SequenceEqual([newFirst, newSecond]),
            "釋放第二個目標檔後重試應完整保存並讀回兩份新規格。");
    }

    /// <summary>驗證兩個並行 Save 僅能留下其中一組完整的 Recipe 規格。</summary>
    private static void VerifyConcurrentSave(string root)
    {
        string dataRoot = Path.Combine(root, "concurrent-save");
        var store = new CapabilitySpecificationStore(dataRoot);
        Guid firstRecipeId = Guid.Parse("00000000-0000-0000-0000-000000000011");
        Guid secondRecipeId = Guid.Parse("00000000-0000-0000-0000-000000000012");
        var firstKey = Key(new(firstRecipeId, 1, "concurrent-first"), "Concurrent first");
        var secondKey = Key(new(secondRecipeId, 1, "concurrent-second"), "Concurrent second");
        QualityStatistics.CapabilitySpecification[] firstSet =
        [
            new(firstKey, 2, 12, "並行版本 A-1", false, false, false, null, SubgroupMode.ByLot),
            new(secondKey, 3, 13, "並行版本 A-2", false, false, false, null, SubgroupMode.ByLot)
        ];
        QualityStatistics.CapabilitySpecification[] secondSet =
        [
            new(firstKey, 4, 14, "並行版本 B-1", false, false, false, null, SubgroupMode.ByLot),
            new(secondKey, 5, 15, "並行版本 B-2", false, false, false, null, SubgroupMode.ByLot)
        ];

        using var start = new Barrier(2);
        Exception?[] failures = new Exception?[2];
        Task[] saves =
        [
            Task.Run(() => SaveAfterSignal(new CapabilitySpecificationStore(dataRoot), firstSet, 0)),
            Task.Run(() => SaveAfterSignal(new CapabilitySpecificationStore(dataRoot), secondSet, 1))
        ];
        Task.WaitAll(saves);

        // 等待兩個呼叫都抵達屏障後再各自儲存，確保測試涵蓋同時競爭鎖的情況。
        void SaveAfterSignal(CapabilitySpecificationStore target,
            IReadOnlyList<QualityStatistics.CapabilitySpecification> specifications, int index)
        {
            start.SignalAndWait();
            try { target.Save(specifications); }
            catch (Exception ex) { failures[index] = ex; }
        }

        Require(failures.All(failure => failure is null ||
                failure is IOException && failure.Message.Contains("保存鎖等待逾時", StringComparison.Ordinal)),
            "並行 Save 只能成功或因保存鎖逾時拒絕，不應因其他錯誤失敗。");
        var loaded = store.LoadForRecipes([firstRecipeId, secondRecipeId]);
        Require(loaded.SequenceEqual(firstSet) || loaded.SequenceEqual(secondSet),
            "並行 Save 不得留下兩組規格混雜的檔案。");
    }

    /// <summary>驗證各子組方式可往返，並拒絕非法上下限、DTD、損壞 XML 與窗口。</summary>
    private static void VerifySpecificationXml(string root)
    {
        var store = new CapabilitySpecificationStore(root);
        var recipe = new QualityStatistics.RecipeKey(Guid.NewGuid(), 3, "recipe-hash");
        var noneKey = Key(recipe, "None");
        var lotKey = Key(recipe, "Lot");
        var windowKey = Key(recipe, "Window");
        var anchor = new DateTimeOffset(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
        QualityStatistics.CapabilitySpecification[] specifications =
        [
            new(noneKey, 0, 10, "常溫校正條件", false, false, false, null),
            new(lotKey, 1.25, null, "Lot 批次條件", true, false, true, null,
                SubgroupMode.ByLot),
            new(windowKey, null, 8.5, "時間窗條件", false, true, false, null,
                SubgroupMode.ByTimeWindow, 15, anchor)
        ];
        store.Save(specifications);
        var loaded = store.Load(recipe.RecipeId).OrderBy(x => x.Key.Tool.ToolName, StringComparer.Ordinal).ToArray();
        var expected = specifications.OrderBy(x => x.Key.Tool.ToolName, StringComparer.Ordinal).ToArray();
        Require(expected.SequenceEqual(loaded) &&
            loaded.Select(x => x.SubgroupMode).SequenceEqual([
                SubgroupMode.ByLot, SubgroupMode.None,
                SubgroupMode.ByTimeWindow]) &&
            loaded.Single(x => x.Key == windowKey).SubgroupAnchorUtc == anchor,
            "SPC 規格 XML 往返或子組方式不一致。");

        Reject(() => store.Save([specifications[0] with { LowerLimit = 10, UpperLimit = 10 }]), "LSL ≥ USL");
        Reject(() => store.Save([specifications[0] with { LowerLimit = double.NaN }]), "NaN");
        Reject(() => store.Save([specifications[0] with { LowerLimit = null, UpperLimit = null }]), "缺少上下限");
        Reject(() => store.Save([specifications[2] with { SubgroupWindowMinutes = 0 }]), "窗口為零");

        var folder = Path.Combine(root, "Config", "Specifications");
        Directory.CreateDirectory(folder);
        var dtdId = Guid.NewGuid();
        File.WriteAllText(Path.Combine(folder, dtdId.ToString("N") + ".xml"),
            "<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///C:/Windows/win.ini\">]>" +
            $"<CapabilitySpecifications schemaVersion=\"1\" recipeId=\"{dtdId:N}\">&e;</CapabilitySpecifications>");
        Reject(() => store.Load(dtdId), "DTD");

        var damagedId = Guid.NewGuid();
        File.WriteAllText(Path.Combine(folder, damagedId.ToString("N") + ".xml"), "<CapabilitySpecifications");
        Reject(() => store.Load(damagedId), "損壞 XML");

        var nonFiniteId = Guid.NewGuid();
        string nonFinitePath = Path.Combine(folder, nonFiniteId.ToString("N") + ".xml");
        var nonFiniteKey = Key(new(nonFiniteId, 1, "hash"), "NonFinite");
        File.WriteAllText(nonFinitePath,
            $"<CapabilitySpecifications schemaVersion=\"1\" recipeId=\"{nonFiniteId:N}\">" +
            "<Specification><RecipeVersion>1</RecipeVersion><RecipeHash>hash</RecipeHash>" +
            $"<ToolId>{nonFiniteKey.Tool.ToolId:D}</ToolId><ToolName>NonFinite</ToolName><Measurement>M</Measurement><Unit>mm</Unit>" +
            "<LowerLimit>NaN</LowerLimit><MeasurementConditions></MeasurementConditions>" +
            "<ConditionsConfirmed>false</ConditionsConfirmed><ProcessStable>false</ProcessStable>" +
            "<DistributionSuitable>false</DistributionSuitable><SubgroupMode>None</SubgroupMode></Specification>" +
            "</CapabilitySpecifications>");
        Reject(() => store.Load(nonFiniteId), "XML NaN");

        var badSchemaId = Guid.NewGuid();
        File.WriteAllText(Path.Combine(folder, badSchemaId.ToString("N") + ".xml"),
            $"<CapabilitySpecifications schemaVersion=\"2\" recipeId=\"{badSchemaId:N}\" />");
        Reject(() => store.Load(badSchemaId), "schemaVersion");

        var namespacedChildId = Guid.NewGuid();
        var namespacedChildKey = Key(new(namespacedChildId, 1, "namespace-child"), "Namespace child");
        string namespacedChildPath = Path.Combine(folder, namespacedChildId.ToString("N") + ".xml");
        File.WriteAllText(namespacedChildPath,
            $"<CapabilitySpecifications schemaVersion=\"1\" recipeId=\"{namespacedChildId:N}\">" +
            "<Specification><RecipeVersion>1</RecipeVersion><RecipeHash>namespace-child</RecipeHash>" +
            $"<ToolId>{namespacedChildKey.Tool.ToolId:D}</ToolId><ToolName>Namespace child</ToolName>" +
            "<Measurement>尺寸</Measurement><Unit>mm</Unit><LowerLimit>1</LowerLimit><UpperLimit>2</UpperLimit>" +
            "<MeasurementConditions></MeasurementConditions><ConditionsConfirmed>false</ConditionsConfirmed>" +
            "<ProcessStable>false</ProcessStable><DistributionSuitable>false</DistributionSuitable>" +
            "<SubgroupMode>None</SubgroupMode><xml:SubgroupMode>ByLot</xml:SubgroupMode></Specification>" +
            "</CapabilitySpecifications>");
        Reject(() => store.Load(namespacedChildId), "namespace 同名 SubgroupMode");

        var xNamespacedChildId = Guid.NewGuid();
        var xNamespacedChildKey = Key(new(xNamespacedChildId, 1, "namespace-x-child"), "Namespace x child");
        File.WriteAllText(Path.Combine(folder, xNamespacedChildId.ToString("N") + ".xml"),
            $"<CapabilitySpecifications schemaVersion=\"1\" recipeId=\"{xNamespacedChildId:N}\">" +
            "<Specification xmlns:x=\"urn:spc-test\"><RecipeVersion>1</RecipeVersion><RecipeHash>namespace-x-child</RecipeHash>" +
            $"<ToolId>{xNamespacedChildKey.Tool.ToolId:D}</ToolId><ToolName>Namespace x child</ToolName>" +
            "<Measurement>尺寸</Measurement><Unit>mm</Unit><LowerLimit>1</LowerLimit><UpperLimit>2</UpperLimit>" +
            "<MeasurementConditions></MeasurementConditions><ConditionsConfirmed>false</ConditionsConfirmed>" +
            "<ProcessStable>false</ProcessStable><DistributionSuitable>false</DistributionSuitable>" +
            "<SubgroupMode>None</SubgroupMode><x:SubgroupMode>ByLot</x:SubgroupMode></Specification>" +
            "</CapabilitySpecifications>");
        Reject(() => store.Load(xNamespacedChildId), "namespace 同名 x:SubgroupMode");

        var namespacedRootId = Guid.NewGuid();
        File.WriteAllText(Path.Combine(folder, namespacedRootId.ToString("N") + ".xml"),
            $"<xml:CapabilitySpecifications schemaVersion=\"1\" recipeId=\"{namespacedRootId:N}\" />");
        Reject(() => store.Load(namespacedRootId), "namespace 根節點 CapabilitySpecifications");

        var xNamespacedRootId = Guid.NewGuid();
        File.WriteAllText(Path.Combine(folder, xNamespacedRootId.ToString("N") + ".xml"),
            $"<x:CapabilitySpecifications xmlns:x=\"urn:spc-test\" schemaVersion=\"1\" recipeId=\"{xNamespacedRootId:N}\" />");
        Reject(() => store.Load(xNamespacedRootId), "namespace 根節點 x:CapabilitySpecifications");
    }

    /// <summary>驗證 ByLot、UTC 時間窗、缺 Lot 與未確認條件不產生錯誤能力值。</summary>
    private static void VerifySubgroupAnalysis(string root)
    {
        var recipe = new QualityStatistics.RecipeKey(Guid.NewGuid(), 1, "analysis-hash");
        var lotKey = Key(recipe, "Lot Tool");
        var timeKey = Key(recipe, "Time Tool");
        var start = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var records = Enumerable.Range(0, 100).Select(i =>
        {
            double value = i % 4 < 2 ? 9 : 11;
            var lotTool = new ToolResult(lotKey.Tool.ToolId, lotKey.Tool.ToolName, InspectionStatus.OK,
                0.5, "", []) { Measurements = [new(lotKey.Measurement, value, lotKey.Unit)] };
            var timeTool = new ToolResult(timeKey.Tool.ToolId, timeKey.Tool.ToolName, InspectionStatus.OK,
                0.5, "", []) { Measurements = [new(timeKey.Measurement, value, timeKey.Unit)] };
            return Record(recipe, start.AddSeconds(i * 30), $"LOT-{i / 4:D2}", [lotTool, timeTool]);
        }).ToArray();
        var lotSpecification = new QualityStatistics.CapabilitySpecification(lotKey, 5, 15,
            "相同量測治具與校正條件", true, true, true, null, SubgroupMode.ByLot);
        var timeSpecification = new QualityStatistics.CapabilitySpecification(timeKey, 5, 15,
            "相同量測治具與校正條件", true, true, true, null, SubgroupMode.ByTimeWindow, 2, start);
        var report = QualityStatistics.Analyze(records, TimeZoneInfo.Utc, [lotSpecification, timeSpecification]);
        var lot = report.Capabilities.Single(x => x.Key == lotKey);
        var time = report.Capabilities.Single(x => x.Key == timeKey);
        var lotChart = lot.Chart;
        var timeChart = time.Chart;
        Require(lot.Cp.HasValue && lot.Cpk.HasValue && lot.Pp.HasValue && lot.Ppk.HasValue &&
            lot.SubgroupCount == 25 && lot.UnassignedSubgroupCount == 0 &&
            lotChart is not null && lotChart.Points.Count == 25 && lotChart.Points.All(x => x.Count == 4) &&
            lotChart.Points.Any(x => x.Id == "LOT-00"),
            "ByLot 未按紀錄 Lot 欄位產生 25 組四筆子組及能力值。");
        var noneWithSuppliedGroups = QualityStatistics.Analyze(records, TimeZoneInfo.Utc,
            [lotSpecification with
            {
                SubgroupMode = SubgroupMode.None,
                Subgroups = records.ToDictionary(record => record.RequestId, record => record.Lot)
            }]).Capabilities.Single(x => x.Key == lotKey);
        Require(noneWithSuppliedGroups.Cp is null && noneWithSuppliedGroups.UnassignedSubgroupCount == 100,
            "None 子組方式不應接受外部提供的分組對照。");
        Require(time.Cp.HasValue && time.Cpk.HasValue && time.SubgroupCount == 25 &&
            time.UnassignedSubgroupCount == 0 && timeChart is not null && timeChart.Points.Count == 25 &&
            timeChart.Points.All(x => x.Count == 4) && timeChart.Points.Any(x => x.Id == "UTC:0"),
            "ByTimeWindow 未按 UTC 錨點及兩分鐘窗口產生子組。");

        var missingLotRecords = records.ToArray();
        missingLotRecords[0] = missingLotRecords[0] with { Lot = " " };
        var missingLotReport = QualityStatistics.Analyze(missingLotRecords, TimeZoneInfo.Utc, [lotSpecification]);
        var missingLot = missingLotReport.Capabilities.Single(x => x.Key == lotKey);
        Require(missingLot.UnassignedSubgroupCount == 1 && missingLot.Cp is null &&
            missingLot.UnavailableReason?.Contains("1 筆", StringComparison.Ordinal) == true,
            "缺少 Lot 的量測仍被分入子組或未顯示未分組數量。");

        var unconfirmed = QualityStatistics.Analyze(records, TimeZoneInfo.Utc,
            [lotSpecification with { ConditionsConfirmed = false }]).Capabilities.Single(x => x.Key == lotKey);
        Require(unconfirmed.Cp is null && unconfirmed.Cpk is null && unconfirmed.Pp is null &&
            unconfirmed.Ppk is null && unconfirmed.UnavailableReason?.Contains("量測條件", StringComparison.Ordinal) == true,
            "未確認量測條件時仍輸出能力指標。");

        string destination = Path.Combine(root, "quality-capability-" + Guid.NewGuid().ToString("N"));
        QualityStatistics.ExportCsv(destination, report);
        string capabilityPath = Path.Combine(destination, "Capability.csv");
        var capabilityRows = ReadCsv(capabilityPath);
        string[] lotRow = capabilityRows.Single(row => row[4] == lotKey.Tool.ToolName);
        string[] timeRow = capabilityRows.Single(row => row[4] == timeKey.Tool.ToolName);
        Require(lotRow[15].Length != 0 && lotRow[16].Length != 0 && lotRow[^1] == "0" &&
            timeRow[15].Length != 0 && timeRow[^1] == "0" &&
            ReadCsv(Path.Combine(destination, "Subgroups.csv")).Count == 51,
            "能力 CSV 未含有效指標、未分組數或 50 筆子組內容。");
    }

    /// <summary>建立具有獨立工具識別的測試量測鍵。</summary>
    private static QualityStatistics.MeasurementKey Key(QualityStatistics.RecipeKey recipe, string toolName) =>
        new(new QualityStatistics.ToolKey(recipe, Guid.NewGuid(), toolName), "尺寸", "mm");

    /// <summary>建立供能力分析使用的完整檢測紀錄。</summary>
    private static InspectionRecord Record(QualityStatistics.RecipeKey recipe, DateTimeOffset timestamp,
        string lot, ToolResult[] tools) =>
        new(Guid.NewGuid(), "", lot, timestamp, recipe.RecipeId, recipe.RecipeVersion, recipe.RecipeHash,
            "sample.png", "source-hash", InspectionStatus.OK, 1, "", tools);

    /// <summary>讀取含引號逸出的 CSV 欄位以檢查能力及子組匯出。</summary>
    private static List<string[]> ReadCsv(string path)
    {
        using var parser = new TextFieldParser(path, new System.Text.UTF8Encoding(false, true))
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false
        };
        parser.SetDelimiters(",");
        var rows = new List<string[]>();
        while (!parser.EndOfData) rows.Add(parser.ReadFields()!);
        Require(rows.Count > 0 && rows.All(row => row.Length == rows[0].Length), $"CSV 欄位數無效：{path}");
        return rows;
    }

    /// <summary>確認操作因非法規格或 XML 失敗而拒絕輸入。</summary>
    private static void Reject(Action operation, string label)
    {
        try { operation(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { return; }
        throw new InvalidOperationException($"SPC 規格接受了非法輸入：{label}。");
    }

    /// <summary>以明確錯誤訊息回報 SPC 驗證結果不符。</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
