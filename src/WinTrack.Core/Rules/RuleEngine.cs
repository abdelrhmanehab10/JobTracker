using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using WinTrack.Core.Config;
using WinTrack.Core.Models;

namespace WinTrack.Core.Rules;

public sealed class RuleEngine
{
    private readonly TrackerOptions _options;

    public RuleEngine(TrackerOptions options)
    {
        _options = options;
    }

    public ActivityEvent? Apply(ActivityEvent value)
    {
        if (_options.PrivateMode)
        {
            return value with
            {
                AppName = "Private Session",
                WindowTitle = "<private>",
                TitleHash = ComputeHash("<private>")
            };
        }

        if (_options.ExcludedApps.Any(a => string.Equals(a, value.AppName, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        string title = string.IsNullOrWhiteSpace(value.WindowTitle) ? "<untitled>" : value.WindowTitle;
        foreach (string pattern in _options.RedactTitlePatterns)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                continue;
            }

            if (Regex.IsMatch(title, pattern, RegexOptions.IgnoreCase))
            {
                title = "<redacted>";
                break;
            }
        }

        return value with { WindowTitle = title, TitleHash = ComputeHash(title) };
    }

    public static string ComputeHash(string text)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes);
    }
}
