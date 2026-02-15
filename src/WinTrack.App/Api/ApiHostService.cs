using System.Globalization;
using System.IO;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinTrack.App.Infrastructure;
using WinTrack.Core.Config;
using WinTrack.Core.Models;
using WinTrack.Core.Rules;
using WinTrack.Core.Storage;

namespace WinTrack.App.Api;

public sealed class ApiHostService : IHostedService
{
    private readonly IEventStore _store;
    private readonly AppPaths _paths;
    private readonly RuntimeState _runtime;
    private readonly TrackerOptionsProvider _options;
    private readonly ILogger<ApiHostService> _logger;
    private WebApplication? _app;

    public ApiHostService(
        IEventStore store,
        AppPaths paths,
        RuntimeState runtime,
        TrackerOptionsProvider options,
        ILogger<ApiHostService> logger)
    {
        _store = store;
        _paths = paths;
        _runtime = runtime;
        _options = options;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_paths.Exports);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production,
            Args = []
        });

        builder.WebHost.UseKestrelCore();
        builder.WebHost.UseUrls("http://127.0.0.1:47391");

        _app = builder.Build();

        _app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

        _app.MapGet("/dashboard", () => Results.Content(DashboardHtml, "text/html"));

        _app.MapGet("/api/v1/summary", async (HttpRequest req, CancellationToken ct) =>
        {
            DateTimeOffset from = ParseDate(req.Query["from"], DateTimeOffset.UtcNow.Date);
            DateTimeOffset to = ParseDate(req.Query["to"], DateTimeOffset.UtcNow);
            string groupBy = string.IsNullOrWhiteSpace(req.Query["groupBy"]) ? "app" : req.Query["groupBy"].ToString();

            var rows = await _store.QuerySummaryAsync(from, to, groupBy, ct);
            return Results.Ok(rows);
        });

        _app.MapGet("/api/v1/timeline", async (HttpRequest req, CancellationToken ct) =>
        {
            DateTimeOffset from = ParseDate(req.Query["from"], DateTimeOffset.UtcNow.Date);
            DateTimeOffset to = ParseDate(req.Query["to"], DateTimeOffset.UtcNow);
            int bucketMinutes = int.TryParse(req.Query["bucketMinutes"], out int value) ? Math.Clamp(value, 1, 120) : 15;
            var rows = await _store.QueryTimelineAsync(from, to, TimeSpan.FromMinutes(bucketMinutes), ct);
            return Results.Ok(rows);
        });

        _app.MapGet("/api/v1/recent", () => Results.Ok(_runtime.Recent().TakeLast(200)));

        _app.MapPost("/api/v1/private-mode", async (PrivateModeRequest payload, CancellationToken ct) =>
        {
            TrackerOptions next = _options.Current;
            next.PrivateMode = payload.Enabled;
            _runtime.PrivateMode = payload.Enabled;
            await _options.SaveAsync(next, ct);
            return Results.Ok(new { enabled = payload.Enabled });
        });

        _app.MapPost("/api/v1/export", async (ExportRequest payload, CancellationToken ct) =>
        {
            string format = payload.Format.Equals("csv", StringComparison.OrdinalIgnoreCase) ? "csv" : "json";
            string file = $"wintrack-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.{format}";
            string path = Path.Combine(_paths.Exports, file);
            string exported = await _store.ExportAsync(format, path, payload.FromUtc, payload.ToUtc, ct);
            return Results.Ok(new { path = exported });
        });

        _app.MapPost("/api/v1/import", async (ImportRequest payload, CancellationToken ct) =>
        {
            int count = await _store.ImportJsonAsync(payload.Path, ct);
            return Results.Ok(new { imported = count });
        });

        _app.MapPost("/api/v1/browser/events", async (HttpRequest req, BrowserEventInput[] payload, CancellationToken ct) =>
        {
            if (!_options.Current.BrowserCollectorEnabled)
            {
                return Results.StatusCode(StatusCodes.Status404NotFound);
            }

            string headerToken = req.Headers["X-WinTrack-Token"].ToString();
            if (string.IsNullOrWhiteSpace(headerToken) || !string.Equals(headerToken, _runtime.BrowserToken, StringComparison.Ordinal))
            {
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }

            RuleEngine engine = new(_options.Current);
            List<ActivityEvent> mapped = payload
                .Select(p => new ActivityEvent(
                    Guid.NewGuid().ToString(),
                    p.TimestampUtc == default ? DateTimeOffset.UtcNow : p.TimestampUtc,
                    "browser_tab",
                    _runtime.SessionId,
                    null,
                    string.IsNullOrWhiteSpace(p.Browser) ? "Browser" : p.Browser,
                    null,
                    p.PageTitle,
                    false,
                    "browser",
                    null,
                    new Dictionary<string, string>
                    {
                        ["domain"] = p.Domain,
                        ["active"] = p.IsActive ? "1" : "0",
                        ["url"] = p.Url ?? string.Empty
                    }))
                .Select(engine.Apply)
                .Where(x => x is not null)
                .Cast<ActivityEvent>()
                .ToList();

            await _store.AppendAsync(mapped, ct);
            return Results.Ok(new { ingested = mapped.Count });
        });

        await _app.StartAsync(cancellationToken);
        _logger.LogInformation("API started on http://127.0.0.1:47391");
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_app is not null)
        {
            await _app.StopAsync(cancellationToken);
            await _app.DisposeAsync();
        }
    }

    private static DateTimeOffset ParseDate(string? raw, DateTimeOffset fallback)
    {
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed))
        {
            return parsed.ToUniversalTime();
        }

        return fallback;
    }

    private const string DashboardHtml = """
<!doctype html>
<html lang='en'>
<head>
<meta charset='utf-8'/>
<title>WinTrack Dashboard</title>
<style>
body{font-family:Segoe UI,Arial,sans-serif;margin:24px;background:#f6f8fb;color:#1f2937}
h1{margin:0 0 12px 0}
.row{display:flex;gap:12px;align-items:center;margin-bottom:16px}
button{padding:8px 12px;border:1px solid #d1d5db;background:#fff;border-radius:8px;cursor:pointer}
.card{background:#fff;border:1px solid #e5e7eb;border-radius:10px;padding:12px;margin:10px 0}
table{width:100%;border-collapse:collapse}
th,td{text-align:left;padding:8px;border-bottom:1px solid #eef2f7}
.small{font-size:12px;color:#64748b}
</style>
</head>
<body>
<h1>WinTrack</h1>
<div class='row'>
<button onclick='loadSummary("app")'>By App</button>
<button onclick='loadSummary("title")'>By Title</button>
<button onclick='togglePrivate()'>Toggle Private</button>
<button onclick='exportJson()'>Export JSON</button>
</div>
<div class='card'>
<div class='small'>Range: Today (UTC)</div>
<table id='summary'><thead><tr><th>Label</th><th>Hours</th></tr></thead><tbody></tbody></table>
</div>
<script>
async function loadSummary(groupBy){
  const from = new Date(); from.setUTCHours(0,0,0,0);
  const resp = await fetch(`/api/v1/summary?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(new Date().toISOString())}&groupBy=${groupBy}`);
  const data = await resp.json();
  const body = document.querySelector('#summary tbody');
  body.innerHTML='';
  for(const row of data.slice(0,50)){
    const tr=document.createElement('tr');
    tr.innerHTML = `<td>${row.label}</td><td>${(row.seconds/3600).toFixed(2)}</td>`;
    body.appendChild(tr);
  }
}
async function togglePrivate(){
  await fetch('/api/v1/private-mode',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({enabled:true})});
  alert('Private mode enabled from dashboard endpoint. Use tray menu to disable quickly.');
}
async function exportJson(){
  const resp = await fetch('/api/v1/export',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({format:'json'})});
  const data = await resp.json();
  alert('Exported: ' + data.path);
}
loadSummary('app');
</script>
</body>
</html>
""";

    public sealed record PrivateModeRequest(bool Enabled);
    public sealed record ExportRequest(string Format, DateTimeOffset? FromUtc, DateTimeOffset? ToUtc);
    public sealed record ImportRequest(string Path);
}

