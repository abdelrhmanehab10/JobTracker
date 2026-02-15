using System.IO;

namespace WinTrack.App.Infrastructure;

public sealed class AppPaths
{
    public AppPaths()
    {
        string root = ResolveRoot();
        Root = root;
        Data = Path.Combine(root, "data");
        Config = Path.Combine(root, "config.json");
        Exports = Path.Combine(root, "exports");
        BrowserToken = Path.Combine(root, "browser-token.txt");
    }

    public string Root { get; }
    public string Data { get; }
    public string Config { get; }
    public string Exports { get; }
    public string BrowserToken { get; }

    private static string ResolveRoot()
    {
        string? overrideRoot = Environment.GetEnvironmentVariable("WINTRACK_DATA_ROOT");
        if (!string.IsNullOrWhiteSpace(overrideRoot))
        {
            return overrideRoot;
        }

        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinTrack");
        if (CanWriteTo(local))
        {
            return local;
        }

        return Path.Combine(AppContext.BaseDirectory, "wintrack-data");
    }

    private static bool CanWriteTo(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
