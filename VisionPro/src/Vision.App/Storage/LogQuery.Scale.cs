using System.Globalization;
using System.Text;

namespace VisionPro
{
    internal static partial class LogQuery
    {
        /// <summary>逐筆讀取指定類別、時間與關鍵字相符的 Log，不累積完整結果集。</summary>
        internal static IEnumerable<Entry> Query(string dataRoot, string category, string keyword, DateTimeOffset from, DateTimeOffset toExclusive, CancellationToken token = default(CancellationToken))
        {
            if(!Categories.Contains(category, StringComparer.Ordinal))
            {
                throw new ArgumentException("無效的 Log 類型。", nameof(category));
            }

            if(toExclusive <= from)
            {
                throw new ArgumentException("Log 查詢結束時間須晚於起始時間。");
            }
            keyword ??= "";
            token.ThrowIfCancellationRequested();
            string directory = Path.Combine(dataRoot, "Logs", category);

            if(!Directory.Exists(directory))
            {
                yield break;
            }

            foreach(string path in Directory.EnumerateFiles(directory, category + "-*.txt").OrderBy(Path.GetFileName, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                string filename = Path.GetFileNameWithoutExtension(path);
                string suffix   = filename[(category.Length + 1)..];

                if(suffix.Length >= 8 && DateTime.TryParseExact(suffix[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day) && (day.Date < from.LocalDateTime.Date.AddDays(-1) || day.Date > toExclusive.LocalDateTime.Date.AddDays(1)))
                {
                    continue;
                }
                using FileStream   stream    = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using StreamReader reader    = new(stream, Encoding.UTF8, true);
                DateTimeOffset     timestamp = default(DateTimeOffset);
                string?            level     = null;
                StringBuilder      message   = new();
                string?            line;

                while((line = reader.ReadLine()) is not null)
                {
                    token.ThrowIfCancellationRequested();

                    if(TryHeader(line, out DateTimeOffset currentTime, out string currentLevel))
                    {
                        if(CreateEntry(timestamp, category, level, message, keyword, from, toExclusive) is { } entry)
                        {
                            yield return entry;
                        }
                        timestamp = currentTime;
                        level     = currentLevel;
                        message.Clear();
                    }

                    if(level is not null && message.Length < MaxEntryCharacters)
                    {
                        int remaining = MaxEntryCharacters - message.Length;

                        if(message.Length > 0 && remaining > Environment.NewLine.Length)
                        {
                            message.AppendLine();
                            remaining = MaxEntryCharacters - message.Length;
                        }
                        message.Append(line.AsSpan(0, Math.Min(line.Length, remaining)));
                    }
                }

                if(CreateEntry(timestamp, category, level, message, keyword, from, toExclusive) is { } last)
                {
                    yield return last;
                }
            }
        }

        /// <summary>以串流方式計算符合條件的 Log 筆數。</summary>
        internal static long Count(string dataRoot, string category, string keyword, DateTimeOffset from, DateTimeOffset toExclusive, CancellationToken token = default(CancellationToken))
        {
            long count = 0;

            foreach(Entry _ in Query(dataRoot, category, keyword, from, toExclusive, token))
            {
                count++;
            }
            return count;
        }

        /// <summary>將符合條件的 Log 逐筆輸出至新 CSV，取消時移除未完成暫存檔。</summary>
        internal static void ExportCsv(string path, string dataRoot, string category, string keyword, DateTimeOffset from, DateTimeOffset toExclusive, CancellationToken token = default(CancellationToken))
        {
            path = Path.GetFullPath(path);

            if(!string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Log 報表副檔名必須為 CSV。", nameof(path));
            }
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            try
            {
                using(FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using(StreamWriter writer = new(stream, new UTF8Encoding(true), leaveOpen: true))
                    {
                        writer.WriteLine(ResultFileCodec.Csv("Timestamp", "Category", "Level", "Text"));

                        foreach(Entry entry in Query(dataRoot, category, keyword, from, toExclusive, token))
                        {
                            token.ThrowIfCancellationRequested();
                            writer.WriteLine(ResultFileCodec.Csv(entry.Timestamp.ToString("O", CultureInfo.InvariantCulture), entry.Category, entry.Level, entry.Text));
                        }
                        writer.Flush();
                        stream.Flush(true);
                    }
                }
                token.ThrowIfCancellationRequested();
                File.Move(temporary, path, false);
            }
            finally
            {
                if(File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }

        /// <summary>依時間及關鍵字篩選並組成一筆有界長度的 Log 項目。</summary>
        private static Entry? CreateEntry(DateTimeOffset timestamp, string category, string? level, StringBuilder message, string keyword, DateTimeOffset from, DateTimeOffset toExclusive)
        {
            if(level is null || timestamp < from || timestamp >= toExclusive)
            {
                return null;
            }
            string text = message.ToString();
            return text.Contains(keyword, StringComparison.OrdinalIgnoreCase) ? new Entry(timestamp, category, level, text) : null;
        }
    }
}
