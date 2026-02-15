namespace WinTrack.Core.Models;

public sealed record BrowserEventInput(
    DateTimeOffset TimestampUtc,
    string Browser,
    string Domain,
    string? PageTitle,
    bool IsActive,
    string? Url = null
);
