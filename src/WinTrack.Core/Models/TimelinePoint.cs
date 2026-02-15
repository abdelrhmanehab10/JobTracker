namespace WinTrack.Core.Models;

public sealed record TimelinePoint(
    DateTimeOffset BucketStartUtc,
    double ActiveSeconds,
    double IdleSeconds
);
