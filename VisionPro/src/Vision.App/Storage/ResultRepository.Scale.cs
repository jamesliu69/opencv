using System.Globalization;
using System.Text;
using System.Xml.Linq;
using static VisionPro.AtomicFileMutation;

namespace VisionPro
{
    internal sealed partial class ResultRepository
    {
        /// <summary>在新目錄以正式結果編碼建立批次快照，完成後以目錄搬移一次發布。</summary>
        internal static long CreateBatchSnapshot(string directory, IEnumerable<InspectionRecord> records, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(records);
            string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));

            if(Directory.Exists(destination) || File.Exists(destination))
            {
                throw new IOException("批次快照目的地已存在。");
            }
            string parent = Path.GetDirectoryName(destination) ?? throw new ArgumentException("批次快照不可位於磁碟根目錄。");
            Directory.CreateDirectory(parent);
            string staging = Path.Combine(parent, "." + Path.GetFileName(destination) + ".batch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            FileStream?     inspectionStream  = null, measurementStream = null;
            StreamWriter?   inspectionWriter  = null, measurementWriter = null;
            string?         currentDay        = null, previousDay       = null;
            long            count             = 0;
            HashSet<string> statusDirectories = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> indexDirectories  = new(StringComparer.OrdinalIgnoreCase);

            try
            {
                Directory.CreateDirectory(Path.Combine(staging, "_index"));
                Directory.CreateDirectory(Path.Combine(staging, "_pending"));
                Directory.CreateDirectory(Path.Combine(staging, "_recovery"));
                ResultFileCodec.WriteFile(Path.Combine(staging, "Layout.txt"), ResultFileCodec.Utf8.GetBytes(Layout), false);

                foreach(InspectionRecord record in records)
                {
                    token.ThrowIfCancellationRequested();
                    ValidateBatchRecord(record);
                    string relative = Relative(record);
                    string dayKey   = record.Timestamp.ToUniversalTime().ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);

                    if(previousDay is not null && string.CompareOrdinal(dayKey, previousDay) < 0)
                    {
                        throw new ArgumentException("批次快照紀錄必須依 UTC 日期遞增。", nameof(records));
                    }
                    previousDay = dayKey;

                    if(!string.Equals(currentDay, dayKey, StringComparison.Ordinal))
                    {
                        CloseBatchProjection(ref inspectionWriter,  ref inspectionStream,  true);
                        CloseBatchProjection(ref measurementWriter, ref measurementStream, true);
                        currentDay = dayKey;
                        string dayDirectory = Path.Combine(staging, dayKey.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(dayDirectory);
                        inspectionStream  = new FileStream(Path.Combine(dayDirectory, "Inspection.csv"),   FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                        measurementStream = new FileStream(Path.Combine(dayDirectory, "Measurements.csv"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                        inspectionWriter  = new StreamWriter(inspectionStream,  ResultFileCodec.Utf8, leaveOpen: true) { NewLine = "\r\n" };
                        measurementWriter = new StreamWriter(measurementStream, ResultFileCodec.Utf8, leaveOpen: true) { NewLine = "\r\n" };
                        inspectionWriter.WriteLine(ResultFileCodec.InspectionHeader);
                        measurementWriter.WriteLine(ResultFileCodec.MeasurementHeader);
                    }
                    string recordDirectory = Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar));
                    string statusDirectory = Path.GetDirectoryName(recordDirectory)!;

                    if(statusDirectories.Add(statusDirectory))
                    {
                        Directory.CreateDirectory(statusDirectory);
                    }
                    Directory.CreateDirectory(recordDirectory);
                    ResultFileCodec.Stored stored          = new(record, Environment.MachineName, record.CameraId ?? "", $"VisionPro-ABI-{NativeInspector.AbiVersion}", null, null, null);
                    string                 inspectionRow   = ResultFileCodec.InspectionRow(stored, relative);
                    string                 measurementRows = string.Concat(ResultFileCodec.MeasurementRows(stored).Select(row => row + "\r\n"));
                    ResultFileCodec.WriteXml(Path.Combine(recordDirectory,  "Record.xml"), ResultFileCodec.Encode(stored), false);
                    ResultFileCodec.WriteFile(Path.Combine(recordDirectory, "Inspection.csv"),   ResultFileCodec.Utf8.GetBytes(inspectionRow + "\r\n"), false);
                    ResultFileCodec.WriteFile(Path.Combine(recordDirectory, "Measurements.csv"), ResultFileCodec.Utf8.GetBytes(measurementRows),        false);
                    ResultFileCodec.WriteXml(Path.Combine(recordDirectory,  "Manifest.xml"), new XElement("Manifest", new XAttribute("format", 1), Directory.EnumerateFiles(recordDirectory).OrderBy(Path.GetFileName, StringComparer.Ordinal).Select(path => new XElement("File", new XAttribute("name", Path.GetFileName(path)), new XAttribute("sha256", ResultFileCodec.HashFile(path))))), false);
                    string request        = record.RequestId.ToString("N");
                    string indexDirectory = Path.Combine(staging, "_index", request[..2]);

                    if(indexDirectories.Add(indexDirectory))
                    {
                        Directory.CreateDirectory(indexDirectory);
                    }
                    ResultFileCodec.WriteFile(Path.Combine(indexDirectory, request + ".txt"), ResultFileCodec.Utf8.GetBytes(relative), false);
                    inspectionWriter!.Write(inspectionRow);
                    inspectionWriter.Write("\r\n");
                    measurementWriter!.Write(measurementRows);
                    count++;
                }
                CloseBatchProjection(ref inspectionWriter,  ref inspectionStream,  true);
                CloseBatchProjection(ref measurementWriter, ref measurementStream, true);

                if(count == 0)
                {
                    throw new ArgumentException("批次快照至少需要一筆紀錄。", nameof(records));
                }
                token.ThrowIfCancellationRequested();

                // Reuse the same bounded Windows sharing-violation retry as normal
                // result publication. Do not repeat generation or overwrite a destination.
                MoveDirectoryAtomic(staging, destination);
                return count;
            }
            catch(Exception error)
            {
                Exception failure = error;

                try
                {
                    try
                    {
                        CloseBatchProjection(ref inspectionWriter, ref inspectionStream, false);
                    }
                    finally
                    {
                        CloseBatchProjection(ref measurementWriter, ref measurementStream, false);
                    }
                }
                catch(Exception closeError)
                {
                    failure = new AggregateException(error, closeError);
                }
                throw new IOException($"批次快照未發布；暫存資料保留於：{staging}", failure);
            }
        }

        /// <summary>驗證不含影像的批次紀錄符合正式結果儲存的識別、狀態與 Frame 規則。</summary>
        private static void ValidateBatchRecord(InspectionRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);

            if(record.RequestId == Guid.Empty || !Enum.IsDefined(record.Status))
            {
                throw new ArgumentException("檢測 RequestId 或狀態無效。");
            }

            if(!string.IsNullOrEmpty(record.SourceHash) || record.Status is InspectionStatus.OK or InspectionStatus.NG)
            {
                throw new InvalidDataException("無影像批次紀錄不可含來源雜湊或完成狀態。");
            }
            ResultFileCodec.ValidateFrame(record);
        }

        /// <summary>結束批次日 CSV 投影，成功發布前可要求資料流落盤。</summary>
        private static void CloseBatchProjection(ref StreamWriter? writer, ref FileStream? stream, bool flushToDisk)
        {
            StreamWriter? currentWriter = writer;
            FileStream?   currentStream = stream;
            writer = null;
            stream = null;

            try
            {
                currentWriter?.Flush();
                currentStream?.Flush(flushToDisk);
            }
            finally
            {
                try
                {
                    currentWriter?.Dispose();
                }
                finally
                {
                    currentStream?.Dispose();
                }
            }
        }

        /// <summary>逐頁串流符合條件的紀錄，單次走訪只保留目前頁面。</summary>
        internal IEnumerable<IReadOnlyList<InspectionRecord>> QueryPages(Filter filter, int pageSize = 10000, CancellationToken token = default(CancellationToken))
        {
            if(pageSize is < 1 or > 100000)
            {
                throw new ArgumentOutOfRangeException(nameof(pageSize));
            }
            token.ThrowIfCancellationRequested();
            List<InspectionRecord> page = new(pageSize);

            foreach(ResultFileCodec.Stored stored in Enumerate(filter, token))
            {
                page.Add(stored.Record);

                if(page.Count == pageSize)
                {
                    yield return page;
                    page = new List<InspectionRecord>(pageSize);
                }
            }

            if(page.Count > 0)
            {
                yield return page;
            }
        }

        /// <summary>依取消權杖逐筆匯出結果 CSV；完成前寫入暫存檔，取消時不發布。</summary>
        internal void ExportCsv(string path, Filter? filter, CancellationToken token)
        {
            path = Path.GetFullPath(path);

            if(!string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("報表副檔名必須為 CSV。");
            }
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                using(FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using(StreamWriter writer = new(stream, new UTF8Encoding(true), leaveOpen: true))
                    {
                        writer.WriteLine(ResultFileCodec.InspectionHeader + ",ToolMeasurements");

                        foreach(ResultFileCodec.Stored stored in Enumerate(filter ?? new Filter(), token))
                        {
                            token.ThrowIfCancellationRequested();
                            writer.Write(ResultFileCodec.InspectionRow(stored, Relative(stored.Record)));
                            writer.Write(',');
                            writer.WriteLine(ResultFileCodec.Csv(string.Join("; ", stored.Record.Tools.SelectMany(tool => (tool.Measurements ?? []).Select(measurement => $"{tool.Name}: {measurement.Name}={measurement.Value.ToString("R", CultureInfo.InvariantCulture)} {measurement.Unit}")))));
                        }
                        writer.Flush();
                        stream.Flush(true);
                    }
                }
                token.ThrowIfCancellationRequested();
                RetryFileMutation(() => File.Move(temporary, path, false));
            }
            finally
            {
                if(File.Exists(temporary))
                {
                    RetryFileMutation(() => File.Delete(temporary));
                }
            }
        }
    }
}
