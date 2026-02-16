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

            var rows = await _store.QuerySummaryAsync(from, to, groupBy, _options.Current.Categories, ct);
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

        _app.MapGet("/api/v1/categories", () =>
        {
            var categories = _options.Current.Categories
                .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return Results.Ok(categories);
        });

        _app.MapPost("/api/v1/categories", async (CategoryUpsertRequest payload, CancellationToken ct) =>
        {
            string name = (payload.Name ?? string.Empty).Trim();
            string[] patterns = (payload.MatchAny ?? [])
                .Select(x => (x ?? string.Empty).Trim())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(50)
                .ToArray();

            if (string.IsNullOrWhiteSpace(name) || patterns.Length == 0)
            {
                return Results.BadRequest(new { error = "name and at least one keyword are required" });
            }

            TrackerOptions next = CloneOptions(_options.Current);
            int existingIndex = next.Categories.FindIndex(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            CategoryRule rule = new()
            {
                Name = name,
                MatchAny = patterns.ToList()
            };

            if (existingIndex >= 0)
            {
                next.Categories[existingIndex] = rule;
            }
            else
            {
                next.Categories.Add(rule);
            }

            await _options.SaveAsync(next, ct);
            return Results.Ok(next.Categories.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase));
        });

        _app.MapPut("/api/v1/categories/{name}", async (string name, CategoryUpsertRequest payload, CancellationToken ct) =>
        {
            string currentName = (name ?? string.Empty).Trim();
            string nextName = (payload.Name ?? string.Empty).Trim();
            string[] patterns = (payload.MatchAny ?? [])
                .Select(x => (x ?? string.Empty).Trim())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(50)
                .ToArray();

            if (string.IsNullOrWhiteSpace(currentName) || string.IsNullOrWhiteSpace(nextName) || patterns.Length == 0)
            {
                return Results.BadRequest(new { error = "name and at least one keyword are required" });
            }

            TrackerOptions next = CloneOptions(_options.Current);
            int existingIndex = next.Categories.FindIndex(x => string.Equals(x.Name, currentName, StringComparison.OrdinalIgnoreCase));
            if (existingIndex < 0)
            {
                return Results.NotFound(new { error = "category not found" });
            }

            bool renameConflicts = next.Categories.Any(x =>
                !string.Equals(x.Name, currentName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.Name, nextName, StringComparison.OrdinalIgnoreCase));
            if (renameConflicts)
            {
                return Results.Conflict(new { error = "a category with this name already exists" });
            }

            next.Categories[existingIndex] = new CategoryRule
            {
                Name = nextName,
                MatchAny = patterns.ToList()
            };

            await _options.SaveAsync(next, ct);
            return Results.Ok(next.Categories.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase));
        });

        _app.MapDelete("/api/v1/categories/{name}", async (string name, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return Results.BadRequest(new { error = "name is required" });
            }

            TrackerOptions next = CloneOptions(_options.Current);
            next.Categories.RemoveAll(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            await _options.SaveAsync(next, ct);
            return Results.Ok(next.Categories.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase));
        });

        _app.MapPost("/api/v1/private-mode", async (PrivateModeRequest payload, CancellationToken ct) =>
        {
            TrackerOptions next = CloneOptions(_options.Current);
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

    private static TrackerOptions CloneOptions(TrackerOptions source)
    {
        return new TrackerOptions
        {
            HeartbeatSeconds = source.HeartbeatSeconds,
            PollSeconds = source.PollSeconds,
            IdleThresholdSeconds = source.IdleThresholdSeconds,
            BrowserCollectorEnabled = source.BrowserCollectorEnabled,
            BrowserCollectorToken = source.BrowserCollectorToken,
            PrivateMode = source.PrivateMode,
            ExcludedApps = source.ExcludedApps.ToList(),
            RedactTitlePatterns = source.RedactTitlePatterns.ToList(),
            Categories = source.Categories
                .Select(c => new CategoryRule
                {
                    Name = c.Name,
                    MatchAny = c.MatchAny.ToList()
                })
                .ToList()
        };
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
input[type="date"]{padding:8px;border:1px solid #d1d5db;background:#fff;border-radius:8px}
input[type="text"]{padding:8px;border:1px solid #d1d5db;background:#fff;border-radius:8px}
.card{background:#fff;border:1px solid #e5e7eb;border-radius:10px;padding:12px;margin:10px 0}
table{width:100%;border-collapse:collapse}
th,td{text-align:left;padding:8px;border-bottom:1px solid #eef2f7}
.small{font-size:12px;color:#64748b}
.category-row{display:flex;gap:8px;align-items:center;margin-top:10px;flex-wrap:wrap}
.tag{display:inline-block;padding:3px 8px;border:1px solid #d1d5db;border-radius:999px;margin-right:6px;background:#f8fafc}
</style>
</head>
<body>
<h1>WinTrack</h1>
<div class='row'>
<label for='fromDate'>From</label>
<input id='fromDate' type='date'/>
<label for='toDate'>To</label>
<input id='toDate' type='date'/>
<button onclick='applyFilter()'>Apply Filter</button>
<button onclick='resetFilter()'>Reset</button>
<button onclick='loadSummary("app")'>By App</button>
<button onclick='loadSummary("title")'>By Title</button>
<button onclick='loadSummary("category")'>By Category</button>
<button onclick='togglePrivate()'>Toggle Private</button>
<button onclick='exportJson()'>Export JSON</button>
</div>
<div class='card'>
<div><strong>Categories</strong></div>
<div class='small'>Use keywords to merge related tabs/windows under one job category.</div>
<div class='category-row'>
  <input id='categoryName' type='text' placeholder='Category name (e.g. Client A)'/>
  <input id='categoryKeywords' type='text' placeholder='Keywords, comma separated (e.g. jira, clienta.com, proposal)' style='min-width:340px'/>
  <button id='saveCategoryButton' onclick='saveCategory()'>Save Category</button>
  <button id='cancelCategoryButton' onclick='cancelEditCategory()' style='display:none'>Cancel</button>
</div>
<table id='categories'><thead><tr><th>Name</th><th>Keywords</th><th>Action</th></tr></thead><tbody></tbody></table>
</div>
<div class='card'>
<div class='small' id='rangeText'>Range: Today</div>
<table id='summary'><thead><tr><th>Label</th><th>Duration</th></tr></thead><tbody></tbody></table>
</div>
<script>
let currentGroupBy = 'app';
let editingCategoryOriginalName = null;

function setDefaultDates(){
  const now = new Date();
  const localIsoDate = new Date(now.getTime() - (now.getTimezoneOffset() * 60000)).toISOString().slice(0,10);
  document.getElementById('fromDate').value = localIsoDate;
  document.getElementById('toDate').value = localIsoDate;
}

function getRange(){
  const fromValue = document.getElementById('fromDate').value;
  const toValue = document.getElementById('toDate').value;
  const from = fromValue ? new Date(`${fromValue}T00:00:00`) : new Date();
  const to = toValue ? new Date(`${toValue}T23:59:59.999`) : new Date();
  return { from, to };
}

function updateRangeText(from, to){
  const text = `Range: ${from.toLocaleDateString()} to ${to.toLocaleDateString()}`;
  document.getElementById('rangeText').textContent = text;
}

function formatDuration(totalSeconds){
  const seconds = Math.max(0, Math.floor(totalSeconds));
  const hours = Math.floor(seconds / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);
  const remainingSeconds = seconds % 60;
  return `${String(hours).padStart(2,'0')}:${String(minutes).padStart(2,'0')}:${String(remainingSeconds).padStart(2,'0')}`;
}

function escapeHtml(raw){
  return String(raw ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

async function loadCategories(){
  const resp = await fetch('/api/v1/categories');
  const data = await resp.json();
  const body = document.querySelector('#categories tbody');
  body.innerHTML = '';
  for(const category of data){
    const tr = document.createElement('tr');
    const keywords = (category.matchAny || []).map(x => `<span class="tag">${escapeHtml(x)}</span>`).join('');
    tr.innerHTML = `<td>${escapeHtml(category.name)}</td><td>${keywords}</td><td><button onclick='startEditCategory(${JSON.stringify(category.name)}, ${JSON.stringify(category.matchAny || [])})'>Edit</button> <button onclick='deleteCategory(${JSON.stringify(category.name)})'>Delete</button></td>`;
    body.appendChild(tr);
  }
}

function updateCategoryFormState(){
  const saveButton = document.getElementById('saveCategoryButton');
  const cancelButton = document.getElementById('cancelCategoryButton');
  const isEditing = editingCategoryOriginalName !== null;
  saveButton.textContent = isEditing ? 'Update Category' : 'Save Category';
  cancelButton.style.display = isEditing ? '' : 'none';
}

function startEditCategory(name, matchAny){
  editingCategoryOriginalName = (name ?? '').trim();
  document.getElementById('categoryName').value = editingCategoryOriginalName;
  document.getElementById('categoryKeywords').value = (matchAny || []).join(', ');
  updateCategoryFormState();
}

function cancelEditCategory(){
  editingCategoryOriginalName = null;
  document.getElementById('categoryName').value = '';
  document.getElementById('categoryKeywords').value = '';
  updateCategoryFormState();
}

async function saveCategory(){
  const name = document.getElementById('categoryName').value.trim();
  const keywordsRaw = document.getElementById('categoryKeywords').value;
  const matchAny = keywordsRaw.split(',').map(x => x.trim()).filter(x => x.length > 0);
  if(!name || matchAny.length === 0){
    alert('Enter category name and at least one keyword.');
    return;
  }

  const isEditing = editingCategoryOriginalName !== null;
  const route = isEditing
    ? `/api/v1/categories/${encodeURIComponent(editingCategoryOriginalName)}`
    : '/api/v1/categories';
  const method = isEditing ? 'PUT' : 'POST';

  const resp = await fetch(route, {
    method,
    headers: {'Content-Type':'application/json'},
    body: JSON.stringify({ name, matchAny })
  });
  if(!resp.ok){
    const errorText = await resp.text();
    alert('Unable to save category: ' + errorText);
    return;
  }

  cancelEditCategory();
  await loadCategories();
  if(currentGroupBy === 'category'){
    await loadSummary();
  }
}

async function deleteCategory(name){
  await fetch(`/api/v1/categories/${encodeURIComponent(name)}`, { method: 'DELETE' });
  if(editingCategoryOriginalName && editingCategoryOriginalName.toLowerCase() === String(name).toLowerCase()){
    cancelEditCategory();
  }
  await loadCategories();
  if(currentGroupBy === 'category'){
    await loadSummary();
  }
}

async function loadSummary(groupBy){
  if(groupBy){
    currentGroupBy = groupBy;
  }
  const { from, to } = getRange();
  updateRangeText(from, to);
  const resp = await fetch(`/api/v1/summary?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}&groupBy=${currentGroupBy}`);
  const data = await resp.json();
  const body = document.querySelector('#summary tbody');
  body.innerHTML='';
  for(const row of data.slice(0,50)){
    const tr=document.createElement('tr');
    tr.innerHTML = `<td>${row.label}</td><td>${formatDuration(row.seconds)}</td>`;
    body.appendChild(tr);
  }
}

function applyFilter(){
  loadSummary();
}

function resetFilter(){
  setDefaultDates();
  currentGroupBy = 'app';
  loadSummary('app');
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
setDefaultDates();
loadCategories();
updateCategoryFormState();
loadSummary('app');
</script>
</body>
</html>
""";

    public sealed record PrivateModeRequest(bool Enabled);
    public sealed record ExportRequest(string Format, DateTimeOffset? FromUtc, DateTimeOffset? ToUtc);
    public sealed record ImportRequest(string Path);
    public sealed record CategoryUpsertRequest(string Name, string[] MatchAny);
}

