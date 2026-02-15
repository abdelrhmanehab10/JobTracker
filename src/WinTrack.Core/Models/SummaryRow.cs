namespace WinTrack.Core.Models;

public sealed record SummaryRow(
    string Key,
    string Label,
    double Seconds,
    string GroupBy
);
