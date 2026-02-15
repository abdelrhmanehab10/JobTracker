namespace WinTrack.Core.Models;

public sealed record ActivityEvent(
    string Id,
    DateTimeOffset TimestampUtc,
    string EventType,
    string SessionId,
    int? Pid,
    string AppName,
    string? ExePath,
    string? WindowTitle,
    bool IsIdle,
    string Source,
    string? TitleHash,
    Dictionary<string, string>? Payload = null
);
