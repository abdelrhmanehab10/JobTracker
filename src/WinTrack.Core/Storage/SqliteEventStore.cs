using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using WinTrack.Core.Config;
using WinTrack.Core.Models;

namespace WinTrack.Core.Storage;

public sealed class SqliteEventStore : IEventStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    private readonly string _root;
    private readonly string _dbPath;
    private readonly string _connectionString;

    public SqliteEventStore(string root)
    {
        _root = root;
        _dbPath = Path.Combine(root, "wintrack.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_root);

        await using SqliteConnection connection = new(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await ExecuteAsync(connection, "PRAGMA journal_mode=WAL;", cancellationToken);
        await ExecuteAsync(connection, "PRAGMA synchronous=FULL;", cancellationToken);
        await ExecuteAsync(connection, "PRAGMA foreign_keys=ON;", cancellationToken);

        string schema = """
CREATE TABLE IF NOT EXISTS events (
    id TEXT PRIMARY KEY,
    ts_utc_ms INTEGER NOT NULL,
    event_type TEXT NOT NULL,
    session_id TEXT NOT NULL,
    pid INTEGER NULL,
    app_name TEXT NOT NULL,
    exe_path TEXT NULL,
    window_title TEXT NULL,
    is_idle INTEGER NOT NULL,
    source TEXT NOT NULL,
    title_hash TEXT NULL,
    payload_json TEXT NULL
);

CREATE INDEX IF NOT EXISTS ix_events_ts ON events(ts_utc_ms);
CREATE INDEX IF NOT EXISTS ix_events_app_ts ON events(app_name, ts_utc_ms);
CREATE INDEX IF NOT EXISTS ix_events_session_ts ON events(session_id, ts_utc_ms);
CREATE INDEX IF NOT EXISTS ix_events_title_ts ON events(title_hash, ts_utc_ms);

CREATE TABLE IF NOT EXISTS versions (
    schema_version INTEGER NOT NULL,
    app_version TEXT NULL,
    migrated_utc_ms INTEGER NOT NULL
);
""";

        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = schema;
        await command.ExecuteNonQueryAsync(cancellationToken);

        await using SqliteCommand versionCheck = connection.CreateCommand();
        versionCheck.CommandText = "SELECT COUNT(1) FROM versions";
        long count = (long)(await versionCheck.ExecuteScalarAsync(cancellationToken) ?? 0L);
        if (count == 0)
        {
            await using SqliteCommand insertVersion = connection.CreateCommand();
            insertVersion.CommandText = "INSERT INTO versions (schema_version, app_version, migrated_utc_ms) VALUES (1, @app_version, @ts)";
            insertVersion.Parameters.AddWithValue("@app_version", typeof(SqliteEventStore).Assembly.GetName().Version?.ToString() ?? "0.1.0");
            insertVersion.Parameters.AddWithValue("@ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await insertVersion.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    public async Task AppendAsync(IReadOnlyList<ActivityEvent> events, CancellationToken cancellationToken)
    {
        if (events.Count == 0)
        {
            return;
        }

        await using SqliteConnection connection = new(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
INSERT OR IGNORE INTO events (
    id, ts_utc_ms, event_type, session_id, pid, app_name, exe_path, window_title, is_idle, source, title_hash, payload_json
) VALUES (
    @id, @ts, @event_type, @session_id, @pid, @app_name, @exe_path, @window_title, @is_idle, @source, @title_hash, @payload_json
);
""";

        SqliteParameter pId = command.Parameters.Add("@id", SqliteType.Text);
        SqliteParameter pTs = command.Parameters.Add("@ts", SqliteType.Integer);
        SqliteParameter pEventType = command.Parameters.Add("@event_type", SqliteType.Text);
        SqliteParameter pSession = command.Parameters.Add("@session_id", SqliteType.Text);
        SqliteParameter pPid = command.Parameters.Add("@pid", SqliteType.Integer);
        SqliteParameter pApp = command.Parameters.Add("@app_name", SqliteType.Text);
        SqliteParameter pExe = command.Parameters.Add("@exe_path", SqliteType.Text);
        SqliteParameter pTitle = command.Parameters.Add("@window_title", SqliteType.Text);
        SqliteParameter pIdle = command.Parameters.Add("@is_idle", SqliteType.Integer);
        SqliteParameter pSource = command.Parameters.Add("@source", SqliteType.Text);
        SqliteParameter pTitleHash = command.Parameters.Add("@title_hash", SqliteType.Text);
        SqliteParameter pPayload = command.Parameters.Add("@payload_json", SqliteType.Text);

        foreach (ActivityEvent evt in events)
        {
            pId.Value = evt.Id;
            pTs.Value = evt.TimestampUtc.ToUnixTimeMilliseconds();
            pEventType.Value = evt.EventType;
            pSession.Value = evt.SessionId;
            pPid.Value = evt.Pid.HasValue ? evt.Pid.Value : DBNull.Value;
            pApp.Value = evt.AppName;
            pExe.Value = string.IsNullOrWhiteSpace(evt.ExePath) ? DBNull.Value : evt.ExePath;
            pTitle.Value = string.IsNullOrWhiteSpace(evt.WindowTitle) ? DBNull.Value : evt.WindowTitle;
            pIdle.Value = evt.IsIdle ? 1 : 0;
            pSource.Value = evt.Source;
            pTitleHash.Value = string.IsNullOrWhiteSpace(evt.TitleHash) ? DBNull.Value : evt.TitleHash;
            pPayload.Value = evt.Payload is null ? DBNull.Value : JsonSerializer.Serialize(evt.Payload, JsonOptions);

            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SummaryRow>> QuerySummaryAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, string groupBy, IReadOnlyList<CategoryRule>? categories, CancellationToken cancellationToken)
    {
        List<ActivityEvent> events = await ReadEventsUntilAsync(toUtc, cancellationToken);
        List<(ActivityEvent Event, double Seconds)> intervals = BuildDurations(events, fromUtc, toUtc);

        IEnumerable<IGrouping<string, (ActivityEvent Event, double Seconds)>> grouped = groupBy.ToLowerInvariant() switch
        {
            "title" => intervals.GroupBy(x => NormalizeTitleLabel(x.Event.WindowTitle)),
            "category" => intervals.GroupBy(x => ResolveCategoryLabel(x.Event, categories)),
            "idle" => intervals.GroupBy(x => x.Event.IsIdle ? "Idle" : "Active"),
            _ => intervals.GroupBy(x => NormalizeAppLabel(x.Event.AppName))
        };

        return grouped
            .Select(g => new SummaryRow(g.Key, g.Key, g.Sum(v => v.Seconds), groupBy))
            .OrderByDescending(x => x.Seconds)
            .Take(500)
            .ToList();
    }

    public async Task<IReadOnlyList<TimelinePoint>> QueryTimelineAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, TimeSpan bucket, CancellationToken cancellationToken)
    {
        List<ActivityEvent> events = await ReadEventsUntilAsync(toUtc, cancellationToken);
        List<(ActivityEvent Event, double Seconds)> intervals = BuildDurations(events, fromUtc, toUtc);
        long bucketSeconds = Math.Max(60, (long)bucket.TotalSeconds);

        Dictionary<long, (double active, double idle)> buckets = new();
        foreach ((ActivityEvent evt, double seconds) in intervals)
        {
            long key = evt.TimestampUtc.ToUnixTimeSeconds() / bucketSeconds * bucketSeconds;
            buckets.TryGetValue(key, out var agg);
            if (evt.IsIdle)
            {
                agg.idle += seconds;
            }
            else
            {
                agg.active += seconds;
            }
            buckets[key] = agg;
        }

        return buckets
            .OrderBy(kv => kv.Key)
            .Select(kv => new TimelinePoint(DateTimeOffset.FromUnixTimeSeconds(kv.Key), kv.Value.active, kv.Value.idle))
            .ToList();
    }

    public async Task<string> ExportAsync(string format, string outputPath, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        DateTimeOffset to = toUtc ?? DateTimeOffset.UtcNow;
        List<ActivityEvent> events = await ReadEventsUntilAsync(to, cancellationToken);
        IEnumerable<ActivityEvent> filtered = events.Where(e => (!fromUtc.HasValue || e.TimestampUtc >= fromUtc) && (!toUtc.HasValue || e.TimestampUtc <= toUtc));

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? _root);
        string normalized = format.Trim().ToLowerInvariant();

        if (normalized == "csv")
        {
            StringBuilder sb = new();
            sb.AppendLine("id,timestamp_utc,event_type,session_id,pid,app_name,exe_path,window_title,is_idle,source,title_hash");
            foreach (ActivityEvent e in filtered)
            {
                sb.AppendLine(string.Join(',',
                    Escape(e.Id),
                    Escape(e.TimestampUtc.ToString("O", CultureInfo.InvariantCulture)),
                    Escape(e.EventType),
                    Escape(e.SessionId),
                    e.Pid?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                    Escape(e.AppName),
                    Escape(e.ExePath),
                    Escape(e.WindowTitle),
                    e.IsIdle ? "1" : "0",
                    Escape(e.Source),
                    Escape(e.TitleHash)));
            }
            await File.WriteAllTextAsync(outputPath, sb.ToString(), cancellationToken);
        }
        else
        {
            await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(filtered.ToList(), new JsonSerializerOptions(JsonOptions) { WriteIndented = true }), cancellationToken);
        }

        return outputPath;
    }

    public async Task<int> ImportJsonAsync(string inputPath, CancellationToken cancellationToken)
    {
        if (!File.Exists(inputPath))
        {
            return 0;
        }

        string text = await File.ReadAllTextAsync(inputPath, cancellationToken);
        List<ActivityEvent> imported = JsonSerializer.Deserialize<List<ActivityEvent>>(text, JsonOptions) ?? [];

        int before = await CountAsync(cancellationToken);
        await AppendAsync(imported.OrderBy(x => x.TimestampUtc).ToList(), cancellationToken);
        int after = await CountAsync(cancellationToken);
        return Math.Max(0, after - before);
    }

    private async Task<List<ActivityEvent>> ReadEventsUntilAsync(DateTimeOffset toUtc, CancellationToken cancellationToken)
    {
        List<ActivityEvent> list = [];
        await using SqliteConnection connection = new(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
SELECT id, ts_utc_ms, event_type, session_id, pid, app_name, exe_path, window_title, is_idle, source, title_hash, payload_json
FROM events
WHERE ts_utc_ms <= @to
ORDER BY ts_utc_ms ASC;
""";
        command.Parameters.AddWithValue("@to", toUtc.ToUnixTimeMilliseconds());

        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            string? payloadJson = reader.IsDBNull(11) ? null : reader.GetString(11);
            Dictionary<string, string>? payload = string.IsNullOrWhiteSpace(payloadJson)
                ? null
                : JsonSerializer.Deserialize<Dictionary<string, string>>(payloadJson, JsonOptions);

            list.Add(new ActivityEvent(
                reader.GetString(0),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetInt32(8) == 1,
                reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                payload));
        }

        return list;
    }

    private async Task<int> CountAsync(CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = new(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(1) FROM events";
        object? result = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static List<(ActivityEvent Event, double Seconds)> BuildDurations(List<ActivityEvent> events, DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        const int MaxSampleSeconds = 5;
        List<(ActivityEvent Event, double Seconds)> result = [];
        if (events.Count == 0 || toUtc <= fromUtc)
        {
            return result;
        }

        for (int i = 0; i < events.Count; i++)
        {
            ActivityEvent current = events[i];
            DateTimeOffset start = current.TimestampUtc < fromUtc ? fromUtc : current.TimestampUtc;
            DateTimeOffset nextTimestamp = i + 1 < events.Count
                ? events[i + 1].TimestampUtc
                : current.TimestampUtc.AddSeconds(MaxSampleSeconds);
            DateTimeOffset end = nextTimestamp > current.TimestampUtc.AddSeconds(MaxSampleSeconds)
                ? current.TimestampUtc.AddSeconds(MaxSampleSeconds)
                : nextTimestamp;
            if (end > toUtc)
            {
                end = toUtc;
            }

            if (end <= fromUtc || end <= start)
            {
                continue;
            }

            if (current.TimestampUtc > toUtc)
            {
                break;
            }

            double seconds = (end - start).TotalSeconds;
            if (seconds > 0)
            {
                result.Add((current, seconds));
            }
        }

        return result;
    }

    private static string Escape(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        if (raw.Contains(',') || raw.Contains('"') || raw.Contains('\n') || raw.Contains('\r'))
        {
            return $"\"{raw.Replace("\"", "\"\"")}\"";
        }

        return raw;
    }

    private static string NormalizeTitleLabel(string? title)
    {
        return string.IsNullOrWhiteSpace(title) ? "<untitled>" : title.Trim();
    }

    private static string NormalizeAppLabel(string? app)
    {
        return string.IsNullOrWhiteSpace(app) ? "<unknown-app>" : app.Trim();
    }

    private static string ResolveCategoryLabel(ActivityEvent evt, IReadOnlyList<CategoryRule>? categories)
    {
        if (categories is null || categories.Count == 0)
        {
            return "Uncategorized";
        }

        var haystack = new List<string>(4)
        {
            evt.AppName ?? string.Empty,
            evt.WindowTitle ?? string.Empty
        };

        if (evt.Payload is not null)
        {
            if (evt.Payload.TryGetValue("domain", out string? domain) && !string.IsNullOrWhiteSpace(domain))
            {
                haystack.Add(domain);
            }

            if (evt.Payload.TryGetValue("url", out string? url) && !string.IsNullOrWhiteSpace(url))
            {
                haystack.Add(url);
            }
        }

        foreach (CategoryRule rule in categories)
        {
            if (string.IsNullOrWhiteSpace(rule.Name) || rule.MatchAny.Count == 0)
            {
                continue;
            }

            foreach (string pattern in rule.MatchAny)
            {
                if (string.IsNullOrWhiteSpace(pattern))
                {
                    continue;
                }

                bool matched = haystack.Any(text => text.Contains(pattern, StringComparison.OrdinalIgnoreCase));
                if (matched)
                {
                    return rule.Name.Trim();
                }
            }
        }

        return "Uncategorized";
    }
}
