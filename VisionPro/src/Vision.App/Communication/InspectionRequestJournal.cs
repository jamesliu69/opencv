using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using static VisionPro.AtomicFileMutation;

namespace VisionPro
{
    /// <summary>先持久化請求，再執行檢測；未完成的請求重啟後不得重新執行。</summary>
    internal sealed class InspectionRequestJournal : IDisposable
    {
        private readonly string     _directory;
        private readonly object     _gate = new();
        private readonly FileStream _ownership;
        private          bool       _disposed;

        internal InspectionRequestJournal(string path)
        {
            _directory = Path.GetFullPath(path);
            Directory.CreateDirectory(_directory);
            _ownership = new FileStream(Path.Combine(_directory, "ownership.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

            try
            {
                foreach(string file in Directory.EnumerateFiles(_directory, "*.tmp"))
                    RetryFileMutation(() => File.Move(file, file + ".interrupted"));

                foreach(string file in Directory.EnumerateFiles(_directory, "*.xml"))
                {
                    if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out Guid id))
                    {
                        throw new InvalidDataException("通訊紀錄檔名無效：" + file);
                    }
                    Entry entry = Read(file, id);

                    if(entry.Reply is null)
                    {
                        Complete(id, new InspectionProtocolReply(1, id, "Error", null, "Interrupted: 上次執行未確認完成，請人工核對檢測紀錄。", false));
                    }
                }
            }
            catch
            {
                _ownership.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            lock(_gate)
            {
                if(_disposed)
                {
                    return;
                }
                _disposed = true;
                _ownership.Dispose();
            }
        }

        // Historical inspection never opens the journal owner or runs crash recovery.
        internal static Entry? ReadOnlyEvidence(string directory, Guid requestId)
        {
            if(requestId == Guid.Empty)
            {
                throw new ArgumentException("Request ID 不可為空。");
            }
            string path = Path.Combine(Path.GetFullPath(directory), requestId.ToString("N") + ".xml");

            for(string? parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
            {
                try
                {
                    if((File.GetAttributes(parent) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != FileAttributes.Directory)
                    {
                        throw new InvalidDataException("通訊歷史目錄不安全。");
                    }
                }
                catch(FileNotFoundException)
                {
                }
                catch(DirectoryNotFoundException)
                {
                }
            }

            try
            {
                return Read(path, requestId);
            }
            catch(FileNotFoundException)
            {
                return null;
            }
            catch(DirectoryNotFoundException)
            {
                return null;
            }
        }

        internal Entry? Find(Guid id)
        {
            lock(_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                string file = FilePath(id);

                // File.Exists 會吞掉權限與 I/O 錯誤，因此直接讀取，只接受確實不存在的情況。
                try
                {
                    return Read(file, id);
                }
                catch(FileNotFoundException)
                {
                    return null;
                }
            }
        }

        internal void Claim(Guid id, string requestJson)
        {
            lock(_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                if(id == Guid.Empty || string.IsNullOrWhiteSpace(requestJson))
                {
                    throw new ArgumentException("請求識別與內容不可為空。");
                }
                Write(id, new Entry(requestJson, null, false), replace: false);
            }
        }

        internal void Complete(Guid id, InspectionProtocolReply reply)
        {
            lock(_gate)
            {
                Entry entry = Find(id) ?? throw new InvalidDataException("請求尚未登錄。");

                if(entry.Reply is not null || reply.RequestId != id || reply.Version != InspectionProtocol.Version || reply.Acknowledged || reply.State is not ("Done" or "Error"))
                {
                    throw new InvalidDataException("請求完成紀錄無效。");
                }
                Write(id, entry with { Reply = reply }, replace: true);
            }
        }

        internal bool Acknowledge(Guid id)
        {
            lock(_gate)
            {
                Entry? entry = Find(id);

                if(entry?.Reply is null)
                {
                    return false;
                }

                if(!entry.Acknowledged)
                {
                    Write(id, entry with { Acknowledged = true }, replace: true);
                }
                return true;
            }
        }

        private string FilePath(Guid id) => Path.Combine(_directory, id.ToString("N") + ".xml");

        private static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

        private static string Decode(XElement element) => new UTF8Encoding(false, true).GetString(Convert.FromBase64String(element.Value));

        private static Entry Read(string path, Guid id)
        {
            if((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            {
                throw new InvalidDataException("通訊紀錄不得使用重新解析點或裝置。");
            }
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

            if(stream.Length is <= 0 or > 512 * 1024)
            {
                throw new InvalidDataException("通訊紀錄檔案大小無效。");
            }
            using XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 128 * 1024 });
            XElement        root   = XElement.Load(reader);

            if(root.Name != "Journal" || (int?)root.Attribute("version") != 1)
            {
                throw new InvalidDataException("通訊紀錄版本無效。");
            }
            byte[] payloadBytes = Convert.FromBase64String(root.Value);
            string expected     = (string?)root.Attribute("sha256") ?? "";

            if(!string.Equals(Convert.ToHexString(SHA256.HashData(payloadBytes)), expected, StringComparison.Ordinal))
            {
                throw new InvalidDataException("通訊紀錄完整性檢查失敗。");
            }
            using MemoryStream payloadStream = new(payloadBytes, writable: false);
            using XmlReader    payloadReader = XmlReader.Create(payloadStream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64 * 1024 });
            XElement           payload       = XElement.Load(payloadReader);

            if(payload.Name != "Entry" || Guid.ParseExact((string)payload.Attribute("id")!, "N") != id)
            {
                throw new InvalidDataException("通訊紀錄識別不符。");
            }
            bool      acknowledged = (bool)payload.Attribute("acknowledged")!;
            string    request      = Decode(payload.Element("Request") ?? throw new InvalidDataException("缺少原始請求。"));
            XElement? replyElement = payload.Element("Reply");

            if(replyElement is null)
            {
                if(acknowledged)
                {
                    throw new InvalidDataException("未完成請求不可確認。");
                }
                return new Entry(request, null, false);
            }
            string state = (string?)replyElement.Attribute("state") ?? "";

            if(state is not ("Done" or "Error"))
            {
                throw new InvalidDataException("通訊回覆狀態無效。");
            }
            XElement?                 resultElement = replyElement.Element("Result");
            InspectionProtocolResult? result        = null;

            if(resultElement is not null)
            {
                if(!Enum.TryParse((string?)resultElement.Attribute("status"), out InspectionStatus status) || !Enum.IsDefined(status))
                {
                    throw new InvalidDataException("檢測結果狀態無效。");
                }
                result = new InspectionProtocolResult(Guid.ParseExact((string)resultElement.Attribute("id")!, "N"), status, Decode(resultElement));
            }
            XElement? error = replyElement.Element("Error");

            if(state == "Done" && (result is null || result.Status is not (InspectionStatus.OK or InspectionStatus.NG)))
            {
                throw new InvalidDataException("通訊回覆與檢測結果不一致。");
            }
            return new Entry(request, new InspectionProtocolReply(InspectionProtocol.Version, id, state, result, error is null ? null : Decode(error), false), acknowledged);
        }

        private void Write(Guid id, Entry entry, bool replace)
        {
            XElement payload = new("Entry", new XAttribute("id", id.ToString("N")), new XAttribute("acknowledged", entry.Acknowledged), new XElement("Request", Encode(entry.RequestJson)));

            if(entry.Reply is { } reply)
            {
                XElement element = new("Reply", new XAttribute("state", reply.State));

                if(reply.Result is { } result)
                {
                    element.Add(new XElement("Result", new XAttribute("id", result.RecordId.ToString("N")), new XAttribute("status", result.Status), Encode(result.Detail)));
                }

                if(reply.Error is not null)
                {
                    element.Add(new XElement("Error", Encode(reply.Error)));
                }
                payload.Add(element);
            }
            byte[]   bytes       = Encoding.UTF8.GetBytes(payload.ToString(SaveOptions.DisableFormatting));
            XElement root        = new("Journal", new XAttribute("version", 1), new XAttribute("sha256", Convert.ToHexString(SHA256.HashData(bytes))), Convert.ToBase64String(bytes));
            string   destination = FilePath(id);
            string   temporary   = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";

            using(FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                root.Save(stream, SaveOptions.DisableFormatting);
                stream.Flush(flushToDisk: true);
            }

            // 完整驗證暫存檔後，再以同磁碟 rename 作為提交邊界。
            if(Read(temporary, id) != entry)
            {
                throw new InvalidDataException("通訊紀錄回讀驗證失敗。");
            }

            // Same-directory rename avoids ReplaceFile's multi-step metadata replacement failure modes.
            // A persistent lock is still a journal fault; the verified temporary file remains for recovery.
            RetryFileMutation(() => File.Move(temporary, destination, overwrite: replace));
        }

        internal sealed record Entry(string RequestJson, InspectionProtocolReply? Reply, bool Acknowledged);
    }
}
