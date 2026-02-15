namespace WinTrack.Core.Config;

public sealed class CategoryRule
{
    public string Name { get; set; } = string.Empty;
    public List<string> MatchAny { get; set; } = [];
}
