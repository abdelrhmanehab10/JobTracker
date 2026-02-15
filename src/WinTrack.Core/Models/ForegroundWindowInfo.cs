namespace WinTrack.Core.Models;

public sealed record ForegroundWindowInfo(
    int Pid,
    string AppName,
    string? ExePath,
    string WindowTitle,
    nint Hwnd
);
