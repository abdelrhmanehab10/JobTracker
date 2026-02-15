using System.Text.Json;

namespace WinTrack.Core.Config;

public static class TrackerOptionsStore
{
    public static async Task<TrackerOptions> LoadAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            TrackerOptions defaults = new();
            await SaveAsync(path, defaults, cancellationToken);
            return defaults;
        }

        string json = await File.ReadAllTextAsync(path, cancellationToken);
        return JsonSerializer.Deserialize<TrackerOptions>(json) ?? new TrackerOptions();
    }

    public static Task SaveAsync(string path, TrackerOptions options, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
        string json = JsonSerializer.Serialize(options, new JsonSerializerOptions { WriteIndented = true });
        return File.WriteAllTextAsync(path, json, cancellationToken);
    }
}
