namespace WinTrack.Core.Config;

public sealed class TrackerOptions
{
    public int HeartbeatSeconds { get; set; } = 5;
    public int PollSeconds { get; set; } = 1;
    public int IdleThresholdSeconds { get; set; } = 300;
    public bool BrowserCollectorEnabled { get; set; } = false;
    public string? BrowserCollectorToken { get; set; }
    public bool PrivateMode { get; set; } = false;
    public List<string> ExcludedApps { get; set; } = [];
    public List<string> RedactTitlePatterns { get; set; } = [];
    public List<CategoryRule> Categories { get; set; } = [];
}
