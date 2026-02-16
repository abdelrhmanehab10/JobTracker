using System.Globalization;
using System.Text;
using System.Text.Json;
using WinTrack.Core.Config;
using WinTrack.Core.Models;

namespace WinTrack.Core.Storage;

public sealed class JsonEventStore : IEventStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    private readonly string _root;
    private readonly string _eventsPath;
    private readonly string _metaPath;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public JsonEventStore(string root)
    {
        _root = root;
        _eventsPath = Path.Combine(_root, "events.jsonl");
        _metaPath = Path.Combine(_root, "meta.json");
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_root);

        if (!File.Exists(_eventsPath))
        {
            await File.WriteAllTextAsync(_eventsPath, string.Empty, cancellationToken);
        }

        if (!File.Exists(_metaPath))
        {
            var meta = new Dictionary<string, string>
            {
                ["schema"] = "jsonl-v1",
                ["created_utc"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
            };
            await File.WriteAllTextAsync(_metaPath, JsonSerializer.Serialize(meta, JsonOptions), cancellationToken);
        }
    }

    public async Task AppendAsync(IReadOnlyList<ActivityEvent> events, CancellationToken cancellationToken)
    {
        if (events.Count == 0)
        {
            return;
        }

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            using FileStream stream = new(_eventsPath, FileMode.Append, FileAccess.Write, FileShare.Read);
            using StreamWriter writer = new(stream, Encoding.UTF8);
            foreach (ActivityEvent evt in events)
            {
                string json = JsonSerializer.Serialize(evt, JsonOptions);
                await writer.WriteLineAsync(json);
            }

            await writer.FlushAsync();
            stream.Flush(true);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<SummaryRow>> QuerySummaryAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, string groupBy, IReadOnlyList<CategoryRule>? categories, CancellationToken cancellationToken)
    {
        List<ActivityEvent> events = await ReadEventsAsync(cancellationToken);
        var intervalDurations = BuildDurations(events, fromUtc, toUtc);

        IEnumerable<IGrouping<string, (ActivityEvent Event, double Seconds)>> grouped = groupBy.ToLowerInvariant() switch
        {
            "title" => intervalDurations.GroupBy(x => x.Event.WindowTitle ?? "<none>"),
            "category" => intervalDurations.GroupBy(x => ResolveCategoryLabel(x.Event, categories)),
            "idle" => intervalDurations.GroupBy(x => x.Event.IsIdle ? "Idle" : "Active"),
            _ => intervalDurations.GroupBy(x => x.Event.AppName)
        };

        return grouped
            .Select(g => new SummaryRow(g.Key, g.Key, g.Sum(v => v.Seconds), groupBy))
            .OrderByDescending(x => x.Seconds)
            .Take(500)
            .ToList();
    }

    public async Task<IReadOnlyList<TimelinePoint>> QueryTimelineAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, TimeSpan bucket, CancellationToken cancellationToken)
    {
        List<ActivityEvent> events = await ReadEventsAsync(cancellationToken);
        var intervals = BuildDurations(events, fromUtc, toUtc);
        long bucketSeconds = Math.Max(60, (long)bucket.TotalSeconds);

        var buckets = new Dictionary<long, (double active, double idle)>();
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
        List<ActivityEvent> events = await ReadEventsAsync(cancellationToken);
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

        HashSet<string> existingIds = (await ReadEventsAsync(cancellationToken)).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        List<ActivityEvent> newEvents = imported.Where(e => !existingIds.Contains(e.Id)).OrderBy(e => e.TimestampUtc).ToList();

        await AppendAsync(newEvents, cancellationToken);
        return newEvents.Count;
    }

    private async Task<List<ActivityEvent>> ReadEventsAsync(CancellationToken cancellationToken)
    {
        List<ActivityEvent> list = [];
        if (!File.Exists(_eventsPath))
        {
            return list;
        }

        using FileStream stream = new(_eventsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = new(stream, Encoding.UTF8);

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            ActivityEvent? evt = JsonSerializer.Deserialize<ActivityEvent>(line, JsonOptions);
            if (evt is not null)
            {
                list.Add(evt);
            }
        }

        list.Sort((a, b) => a.TimestampUtc.CompareTo(b.TimestampUtc));
        return list;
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
