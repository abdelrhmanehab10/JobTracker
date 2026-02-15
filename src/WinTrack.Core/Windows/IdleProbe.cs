using System.Runtime.InteropServices;

namespace WinTrack.Core.Windows;

public static class IdleProbe
{
    public static TimeSpan GetIdleTime()
    {
        LASTINPUTINFO info = new()
        {
            cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>()
        };

        if (!GetLastInputInfo(ref info))
        {
            return TimeSpan.Zero;
        }

        uint ticks = unchecked((uint)Environment.TickCount);
        uint idleTicks = ticks - info.dwTime;
        return TimeSpan.FromMilliseconds(idleTicks);
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }
}
