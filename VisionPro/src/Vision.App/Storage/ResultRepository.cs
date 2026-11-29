using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace VisionPro;

internal sealed class ResultRepository
{
    private readonly string _connectionString;

    internal ResultRepository(string databasePath)
    {
        string path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, DefaultTimeout = 5, Pooling = false
        }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS inspection_results (
                request_id TEXT PRIMARY KEY,
                serial TEXT NOT NULL,
                lot TEXT NOT NULL,
                captured_at TEXT NOT NULL,
                recipe_id TEXT NOT NULL,
                recipe_version INTEGER NOT NULL,
                recipe_hash TEXT NOT NULL,
                status TEXT NOT NULL CHECK(status IN ('OK','NG','ERROR','TIMEOUT','NOT_INSPECTED')),
                elapsed_ms REAL NOT NULL,
                machine TEXT NOT NULL,
                camera TEXT NOT NULL,
                algorithm TEXT NOT NULL,
                record_json TEXT NOT NULL,
                raw_image BLOB,
                overlay_png BLOB
            );
            CREATE INDEX IF NOT EXISTS ix_results_time ON inspection_results(captured_at);
            CREATE INDEX IF NOT EXISTS ix_results_serial ON inspection_results(serial);
            CREATE INDEX IF NOT EXISTS ix_results_lot ON inspection_results(lot);
            """;
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        try
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA synchronous=FULL;";
            command.ExecuteNonQuery();
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    internal void Insert(InspectionRecord record, byte[]? raw, byte[]? overlay)
    {
        if (raw is not null && !string.Equals(record.SourceHash,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)), StringComparison.Ordinal))
            throw new InvalidDataException("檢測影像雜湊與紀錄不符。");
        if (record.Status is InspectionStatus.OK or InspectionStatus.NG && raw is null)
            throw new InvalidDataException("完成的檢測必須保存來源影像。");
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO inspection_results
            (request_id,serial,lot,captured_at,recipe_id,recipe_version,recipe_hash,status,elapsed_ms,machine,camera,algorithm,record_json,raw_image,overlay_png)
            VALUES ($id,$serial,$lot,$time,$recipe,$version,$hash,$status,$ms,$machine,$camera,$algorithm,$json,$raw,$overlay)
            """;
        command.Parameters.AddWithValue("$id", record.RequestId.ToString("N"));
        command.Parameters.AddWithValue("$serial", record.Serial);
        command.Parameters.AddWithValue("$lot", record.Lot);
        command.Parameters.AddWithValue("$time", record.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$recipe", record.RecipeId.ToString("N"));
        command.Parameters.AddWithValue("$version", record.RecipeVersion);
        command.Parameters.AddWithValue("$hash", record.RecipeHash);
        command.Parameters.AddWithValue("$status", record.Status.ToString());
        command.Parameters.AddWithValue("$ms", record.ElapsedMs);
        command.Parameters.AddWithValue("$machine", Environment.MachineName);
        command.Parameters.AddWithValue("$camera", "offline-file");
        command.Parameters.AddWithValue("$algorithm", $"VisionPro-ABI-{NativeInspector.AbiVersion}");
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(record, VisionJson.Options));
        command.Parameters.Add("$raw", SqliteType.Blob).Value = (object?)raw ?? DBNull.Value;
        command.Parameters.Add("$overlay", SqliteType.Blob).Value = (object?)overlay ?? DBNull.Value;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    internal IReadOnlyList<InspectionRecord> Query(int limit = 200) => QueryFiltered(null, null, null, null, limit);

    internal IReadOnlyList<InspectionRecord> QueryFiltered(string? serial, string? lot,
        DateTimeOffset? start, DateTimeOffset? end, int limit = 200)
    {
        if (limit is < 1 or > 100000) throw new ArgumentOutOfRangeException(nameof(limit));
        if (start > end) throw new ArgumentException("查詢起始日期不可晚於結束日期。");
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT record_json FROM inspection_results
            WHERE ($serial IS NULL OR serial=$serial) AND ($lot IS NULL OR lot=$lot)
                AND ($start IS NULL OR captured_at >= $start) AND ($end IS NULL OR captured_at <= $end)
            ORDER BY captured_at DESC, request_id DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$serial", (object?)serial ?? DBNull.Value);
        command.Parameters.AddWithValue("$lot", (object?)lot ?? DBNull.Value);
        command.Parameters.AddWithValue("$start", (object?)start?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        command.Parameters.AddWithValue("$end", (object?)end?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var records = new List<InspectionRecord>();
        while (reader.Read())
            records.Add(JsonSerializer.Deserialize<InspectionRecord>(reader.GetString(0), VisionJson.Options)
                ?? throw new InvalidDataException("檢測紀錄 JSON 無效。"));
        return records;
    }

    internal byte[]? ReadSource(Guid requestId) => ReadBlob(requestId, false);
    internal byte[]? ReadOverlay(Guid requestId) => ReadBlob(requestId, true);

    private byte[]? ReadBlob(Guid requestId, bool overlay)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = overlay
            ? "SELECT overlay_png FROM inspection_results WHERE request_id=$id"
            : "SELECT raw_image FROM inspection_results WHERE request_id=$id";
        command.Parameters.AddWithValue("$id", requestId.ToString("N"));
        return command.ExecuteScalar() as byte[];
    }

    internal void ExportCsv(string path, int limit = 10000)
    {
        static string Cell(string value)
        {
            if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        var builder = new StringBuilder("RequestId,序號,批號,時間,產品配方,版本,雜湊,判定,耗時_ms,原因\r\n");
        foreach (var record in Query(limit))
        {
            builder.AppendJoin(',', new[]
            {
                Cell(record.RequestId.ToString()), Cell(record.Serial), Cell(record.Lot), Cell(record.Timestamp.ToString("O")),
                Cell(record.RecipeId.ToString()), record.RecipeVersion.ToString(CultureInfo.InvariantCulture),
                Cell(record.RecipeHash), Cell(record.Status.ToString()),
                record.ElapsedMs.ToString("F3", CultureInfo.InvariantCulture), Cell(record.Detail)
            }).Append("\r\n");
        }
        if (!string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("報表副檔名必須為 CSV。");
        byte[] body = Encoding.UTF8.GetBytes(builder.ToString());
        RecipeRepository.WriteAtomic(path, new UTF8Encoding(true).GetPreamble().Concat(body).ToArray(), true);
    }

    internal void CheckHealth()
    {
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA quick_check;";
        if (!string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
            throw new InvalidDataException("SQLite 健康檢查失敗。");
        command.CommandText = "SELECT request_id, record_json, raw_image, overlay_png FROM inspection_results LIMIT 0;";
        using (var reader = command.ExecuteReader()) { }
        transaction.Rollback();
    }
}
