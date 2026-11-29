using System.Globalization;

namespace VisionPro;

internal static class StorageVerification
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or FormatException
            or System.Xml.XmlException or ArgumentException) { return; }
        throw new InvalidOperationException(message);
    }

    internal static void Run(string testRoot)
    {
        string root = Path.Combine(testRoot, "storage-verification-" + Guid.NewGuid().ToString("N"));
        var repository = new ResultRepository(root);
        byte[] raw;
        using (var bitmap = new Bitmap(3, 2, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
        using (var stream = new MemoryStream())
        {
            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            raw = stream.ToArray();
        }
        var tool = new ToolResult(Guid.NewGuid(), "工具, \"中文\"", InspectionStatus.NG, 1.25, "第一行\r\n第二行",
            [new Finding(1, 2, 3, 4, 12)])
        {
            Measurements = [new ImageMeasurement("平均值", -1.25, "DN")],
            Codes = [new CodeObservation("QR\u0001\r\n\"中文", [new CodeCorner(0.25f, 1.5f)]),
                new CodeObservation(null, [])]
        };
        DateTimeOffset date = new(2026, 1, 2, 0, 30, 0, TimeSpan.FromHours(8));
        var first = new InspectionRecord(Guid.NewGuid(), "=工件,\"甲\"\r\n乙", "批次", date,
            Guid.NewGuid(), 1, "recipe-hash", "original.png", ResultFileCodec.Hash(raw),
            InspectionStatus.NG, 1.25, "結果\r\n第二行", [tool]) { Actor = "工程師", CameraId = "offline-file" };
        first = ForRequest(first, first.RequestId, date);
        var second = ForRequest(first, Guid.NewGuid(), date.AddDays(1)) with
        {
            Serial = "OK-2",
            Status = InspectionStatus.OK, Tools = []
        };
        repository.Insert(first, raw, raw);
        repository.Insert(second, raw, null);
        var reopened = new ResultRepository(root);
        reopened.CheckHealth();
        var restored = reopened.Query(new ResultRepository.Filter(RequestId: first.RequestId)).Single();
        Require(restored.Serial == first.Serial && restored.Timestamp.EqualsExact(first.Timestamp) &&
            restored.Detail == first.Detail && restored.Actor == first.Actor &&
            restored.Frame == first.Frame && restored.TriggerId == first.TriggerId &&
            restored.Tools.Single().Codes![0].Text == tool.Codes![0].Text &&
            restored.Tools.Single().Codes![1].Text is null &&
            restored.Tools.Single().Measurements!.Single().Value == -1.25, "XML 往返遺失文字、時區或工具結果");
        Require(reopened.ReadSource(first.RequestId)!.SequenceEqual(raw) &&
            reopened.ReadOverlay(first.RequestId)!.SequenceEqual(raw) &&
            reopened.ReadOverlay(second.RequestId) is null, "影像往返失敗");
        Require(reopened.Query(1).Single().RequestId == second.RequestId &&
            reopened.Query(new(), 1, offset: 1).Single().RequestId == first.RequestId &&
            reopened.Count(new(FromInclusive: date, ToExclusive: date.AddDays(1))).NG == 1 &&
            reopened.Count(new(CameraId: "offline-file")).Total == 2 &&
            reopened.Count(new(Serial: "missing")).Yield is null, "篩選、排序或分頁不正確");

        Reject(() => reopened.Insert(first with { Timestamp = date.AddDays(3) }, raw, null), "跨日重複 RequestId 未拒絕");
        Reject(() => reopened.Insert(ForRequest(first, Guid.NewGuid(), date) with { SourceHash = "wrong" }, raw, null), "來源雜湊不符未拒絕");
        var invalid = ForRequest(first, Guid.NewGuid(), date);
        Reject(() => reopened.Insert(invalid with { Frame = invalid.Frame! with { RequestId = Guid.NewGuid() } }, raw, null),
            "Frame RequestId 錯配未拒絕");
        Reject(() => reopened.Insert(invalid with { Frame = null }, raw, null), "缺少 Frame 的完成紀錄未拒絕");
        Require(!Directory.EnumerateDirectories(Path.Combine(root, "_pending")).Any(), "無效 metadata 留下 pending");
        Require(reopened.Count(new()).Total == 2, "重複或無效提交造成多計數");

        string firstDay = Path.Combine(root, "2026", "01", "01");
        string firstDirectory = Directory.EnumerateDirectories(Path.Combine(firstDay, "NG")).Single();
        string firstRelative = Path.GetRelativePath(root, firstDirectory).Replace('\\', '/');
        string dayCsv = Path.Combine(firstDay, "Inspection.csv");
        Require(File.ReadAllText(dayCsv).Contains("'=工件", StringComparison.Ordinal), "CSV 公式防護未生效");
        Require(File.ReadAllText(Path.Combine(firstDay, "Measurements.csv")).Contains("\"-1.25\"", StringComparison.Ordinal),
            "負值量測被轉換成文字");
        string export = root + "-export.csv";
        reopened.ExportCsv(export, new(RequestId: first.RequestId));
        Require(File.ReadAllText(export).Contains("DN", StringComparison.Ordinal) &&
            !File.ReadAllText(export).Contains(second.Serial, StringComparison.Ordinal), "CSV 匯出篩選或量測缺少");

        // 模擬原子目錄已提交，但日 CSV 只寫入部分資料即中斷。
        string committedPending = Path.Combine(root, "_pending", first.RequestId.ToString("N"));
        Directory.CreateDirectory(committedPending);
        File.WriteAllText(Path.Combine(committedPending, "Journal.txt"), firstRelative);
        File.AppendAllText(dayCsv, "\"partial");
        reopened = new ResultRepository(root);
        reopened.CheckHealth();
        Require(reopened.Count(new()).Total == 2 && !File.ReadAllText(dayCsv).Contains("partial", StringComparison.Ordinal),
            "已提交交易復原未修復 CSV 或重複計數");
        Require(Directory.EnumerateDirectories(Path.Combine(root, "_recovery")).Any(), "復原記錄未保留");

        // 模擬日誌已落盤但索引寫到一半；提交尚未發生，必須保留暫存並撤銷索引。
        var interrupted = ForRequest(first, Guid.NewGuid(), date);
        string interruptedId = interrupted.RequestId.ToString("N");
        string pending = Path.Combine(root, "_pending", interruptedId);
        Directory.CreateDirectory(Path.Combine(pending, "Payload"));
        string interruptedRelative = "2026/01/01/NG/" + date.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) + "-" + interruptedId;
        File.WriteAllText(Path.Combine(pending, "Journal.txt"), interruptedRelative);
        File.WriteAllText(Path.Combine(pending, "Payload", "evidence.txt"), "保留");
        string index = Path.Combine(root, "_index", interruptedId[..2], interruptedId + ".txt");
        Directory.CreateDirectory(Path.GetDirectoryName(index)!);
        File.WriteAllText(index, interruptedRelative[..10]);
        reopened = new ResultRepository(root);
        Require(!File.Exists(index) && reopened.Query(new ResultRepository.Filter(RequestId: interrupted.RequestId)).Count == 0 &&
            Directory.EnumerateFiles(Path.Combine(root, "_recovery"), "evidence.txt", SearchOption.AllDirectories).Any(),
            "未提交交易未隔離或索引未撤銷");
        reopened.Insert(interrupted, raw, null);

        if (OperatingSystem.IsWindows())
            VerifyWindowsFileLocks(root, first, raw);

        // 不同 repository 實例的平行寫入共享檔案鎖。
        var another = new ResultRepository(root);
        Parallel.For(0, 12, i =>
        {
            var item = ForRequest(second, Guid.NewGuid(), second.Timestamp) with { Serial = $"parallel-{i}" };
            (i % 2 == 0 ? reopened : another).Insert(item, raw, null);
        });
        reopened.CheckHealth();
        Require(reopened.Count(new()).Total == 15, "多執行緒寫入發生遺失或重複");

        string backup = root + "-backup.zip";
        reopened.Backup(backup);
        string destination = root + "-restored";
        ResultRepository.Restore(backup, destination);
        var copy = new ResultRepository(destination);
        copy.CheckHealth();
        Require(copy.Count(new()).Total == 15 && copy.ReadSource(first.RequestId)!.SequenceEqual(raw) &&
            copy.Query(new ResultRepository.Filter(RequestId: first.RequestId)).Single().Frame == first.Frame &&
            copy.ReadOverlay(first.RequestId)!.SequenceEqual(raw), "ZIP 還原遺失資料");
        Reject(() => reopened.Backup(backup), "備份不應覆寫既有檔案");
        Reject(() => ResultRepository.Restore(backup, destination), "還原不應覆寫既有資料目錄");

        string damagedImage = Path.Combine(firstDirectory, "Source.png");
        File.AppendAllText(damagedImage, "tampered");
        Reject(() => reopened.ReadSource(first.RequestId), "影像 SHA-256 損壞未偵測");
        Reject(reopened.CheckHealth, "健康檢查未偵測影像損壞");
        File.WriteAllBytes(damagedImage, raw);
        reopened.CheckHealth();
        File.AppendAllText(dayCsv, "\"partial");
        Reject(reopened.CheckHealth, "無提交日誌的 CSV 尾端損壞未偵測");
        Console.WriteLine("PASS file storage: XML/CSV/UTC partition/dedup/recovery/concurrency/backup/integrity");
    }

    private static InspectionRecord ForRequest(InspectionRecord record, Guid request, DateTimeOffset timestamp)
    {
        Guid trigger = Guid.NewGuid();
        return record with
        {
            RequestId = request, Timestamp = timestamp, TriggerId = trigger,
            Frame = new FrameMetadata(record.CameraId!, Guid.NewGuid(), trigger, request, timestamp,
                FramePixelFormat.Bgr24, 3, 2, 9)
        };
    }

    private static bool IsWindowsLockFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException &&
        error.HResult is unchecked((int)0x80070005) or unchecked((int)0x80070020) or unchecked((int)0x80070021);

    private static void VerifyWindowsFileLocks(string root, InspectionRecord template, byte[] raw)
    {
        // 真實 Windows handle，不允許 FILE_SHARE_DELETE，確保目錄搬移確實受阻。
        string probe = root + "-rename-probe";
        string source = Path.Combine(probe, "Payload");
        string destination = Path.Combine(probe, "Committed");
        Directory.CreateDirectory(source);
        string file = Path.Combine(source, "Source.png");
        File.WriteAllBytes(file, raw);
        using (var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            bool blocked = false;
            try { Directory.Move(source, destination); }
            catch (Exception error) when (IsWindowsLockFailure(error)) { blocked = true; }
            Require(blocked && Directory.Exists(source) && !Directory.Exists(destination),
                "Windows 實際檔案鎖未阻止目錄搬移");
            var release = Task.Run(() => { Thread.Sleep(300); held.Dispose(); });
            try { ResultRepository.MoveDirectoryAtomic(source, destination); }
            finally { release.GetAwaiter().GetResult(); }
        }
        Require(!Directory.Exists(source) && File.ReadAllBytes(Path.Combine(destination, "Source.png")).SequenceEqual(raw),
            "暫時鎖定解除後未完成原子搬移");

        // 永久鎖定模擬真正的未提交交易：重試耗盡必須拋出，保留暫存證據，
        // 解除鎖定後再復原並重送同 RequestId，驗證索引與 CSV 不會重複。
        string recoveryRoot = root + "-locked-recovery";
        _ = new ResultRepository(recoveryRoot);
        var record = ForRequest(template, Guid.NewGuid(), template.Timestamp);
        string id = record.RequestId.ToString("N");
        string pending = Path.Combine(recoveryRoot, "_pending", id);
        string payload = Path.Combine(pending, "Payload");
        Directory.CreateDirectory(payload);
        string evidence = Path.Combine(payload, "Source.png");
        File.WriteAllBytes(evidence, raw);
        string relative = record.Timestamp.ToUniversalTime().ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) +
            "/" + record.Status + "/" + record.Timestamp.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) + "-" + id;
        File.WriteAllText(Path.Combine(pending, "Journal.txt"), relative);
        string index = Path.Combine(recoveryRoot, "_index", id[..2], id + ".txt");
        Directory.CreateDirectory(Path.GetDirectoryName(index)!);
        File.WriteAllText(index, relative);
        using (var held = new FileStream(evidence, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            bool rejected = false;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            try { _ = new ResultRepository(recoveryRoot); }
            catch (Exception error) when (IsWindowsLockFailure(error)) { rejected = true; }
            Require(rejected && timer.Elapsed >= TimeSpan.FromSeconds(2) && timer.Elapsed < TimeSpan.FromSeconds(10),
                "永久鎖定未於有限重試後回報原始錯誤");
            Require(File.Exists(evidence) && File.Exists(Path.Combine(pending, "Journal.txt")) &&
                !Directory.Exists(Path.Combine(recoveryRoot, relative)) && !File.Exists(index),
                "永久鎖定破壞未提交資料、日誌或索引");
        }
        var recovered = new ResultRepository(recoveryRoot);
        Require(recovered.Count(new()).Total == 0 && !Directory.Exists(pending) &&
            Directory.EnumerateFiles(Path.Combine(recoveryRoot, "_recovery"), "Source.png", SearchOption.AllDirectories)
                .Any(path => File.ReadAllBytes(path).SequenceEqual(raw)),
            "鎖定解除後未能隔離未提交資料");
        recovered.Insert(record, raw, null);
        Reject(() => recovered.Insert(record, raw, null), "鎖定復原後重複 RequestId 未拒絕");
        recovered.CheckHealth();
        Require(recovered.Count(new()).Total == 1, "鎖定復原後重複或遺失紀錄");
    }
}
