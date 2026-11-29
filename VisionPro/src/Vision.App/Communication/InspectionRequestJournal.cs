using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace VisionPro;

/// <summary>Durable claim before execution. Unfinished claims after restart are never executed again.</summary>
internal sealed class InspectionRequestJournal : IDisposable
{
    private readonly FileStream _ownership;
    private readonly SqliteConnection _database;
    private readonly object _gate = new();

    internal InspectionRequestJournal(string path)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _ownership = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        _database = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            _database.Open();
            using var command = _database.CreateCommand();
            command.CommandText = """
                PRAGMA synchronous=FULL;
                CREATE TABLE IF NOT EXISTS protocol_requests(
                    id TEXT PRIMARY KEY,
                    request_json TEXT NOT NULL,
                    reply_json TEXT,
                    acknowledged INTEGER NOT NULL DEFAULT 0
                );
                """;
            command.ExecuteNonQuery();
            // An interrupted execution might already have persisted its inspection record.
            // Fail closed instead of executing it a second time.
            using var read = _database.CreateCommand();
            read.CommandText = "SELECT id FROM protocol_requests WHERE reply_json IS NULL";
            var ids = new List<Guid>();
            using (var reader = read.ExecuteReader())
                while (reader.Read()) ids.Add(Guid.Parse(reader.GetString(0)));
            foreach (Guid id in ids)
                Complete(id, new(1, id, "Error", null, "Interrupted: 上次執行未確認完成，請人工核對檢測紀錄。", false));
        }
        catch
        {
            _database.Dispose();
            _ownership.Dispose();
            throw;
        }
    }

    internal sealed record Entry(string RequestJson, InspectionProtocolReply? Reply, bool Acknowledged);

    internal Entry? Find(Guid id)
    {
        lock (_gate)
        {
            using var command = Command("SELECT request_json, reply_json, acknowledged FROM protocol_requests WHERE id=$id", id);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            return new(reader.GetString(0), reader.IsDBNull(1) ? null :
                JsonSerializer.Deserialize<InspectionProtocolReply>(reader.GetString(1), VisionJson.Options)
                ?? throw new InvalidDataException("持久化回覆無效。"), reader.GetInt32(2) != 0);
        }
    }

    internal void Claim(Guid id, string requestJson)
    {
        lock (_gate)
        {
            using var command = Command("INSERT INTO protocol_requests(id,request_json) VALUES($id,$request)", id);
            command.Parameters.AddWithValue("$request", requestJson);
            if (command.ExecuteNonQuery() != 1) throw new InvalidDataException("請求登錄失敗。");
        }
    }

    internal void Complete(Guid id, InspectionProtocolReply reply)
    {
        lock (_gate)
        {
            using var command = Command("UPDATE protocol_requests SET reply_json=$reply WHERE id=$id AND reply_json IS NULL", id);
            command.Parameters.AddWithValue("$reply", JsonSerializer.Serialize(reply, VisionJson.Options));
            if (command.ExecuteNonQuery() != 1) throw new InvalidDataException("請求完成紀錄失敗。");
        }
    }

    internal bool Acknowledge(Guid id)
    {
        lock (_gate)
        {
            using var command = Command("UPDATE protocol_requests SET acknowledged=1 WHERE id=$id AND reply_json IS NOT NULL", id);
            return command.ExecuteNonQuery() == 1;
        }
    }

    private SqliteCommand Command(string sql, Guid id)
    {
        var command = _database.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        return command;
    }

    public void Dispose()
    {
        _database.Dispose();
        _ownership.Dispose();
    }
}
