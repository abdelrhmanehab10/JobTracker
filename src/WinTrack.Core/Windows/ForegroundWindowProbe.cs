using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using WinTrack.Core.Models;

namespace WinTrack.Core.Windows;

public static class ForegroundWindowProbe
{
    public static bool TryGet(out ForegroundWindowInfo? info)
    {
        info = null;
        nint hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == nint.Zero)
        {
            return false;
        }

        if (NativeMethods.GetWindowThreadProcessId(hwnd, out uint pidRaw) == 0 || pidRaw == 0)
        {
            return false;
        }

        int pid = (int)pidRaw;
        string title = GetWindowTitle(hwnd);
        string appName = "Unknown";
        string? exePath = null;

        try
        {
            using Process process = Process.GetProcessById(pid);
            appName = string.IsNullOrWhiteSpace(process.ProcessName) ? "Unknown" : process.ProcessName;
        }
        catch
        {
            // Keep fallback values.
        }

        nint processHandle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            pidRaw);

        if (processHandle != nint.Zero)
        {
            try
            {
                StringBuilder sb = new(1024);
                uint size = (uint)sb.Capacity;
                if (NativeMethods.QueryFullProcessImageNameW(processHandle, 0, sb, ref size))
                {
                    exePath = sb.ToString();
                }
            }
            finally
            {
                NativeMethods.CloseHandle(processHandle);
            }
        }

        info = new ForegroundWindowInfo(pid, appName, exePath, title, hwnd);
        return true;
    }

    private static string GetWindowTitle(nint hwnd)
    {
        int length = NativeMethods.GetWindowTextLengthW(hwnd);
        if (length <= 0)
        {
            return string.Empty;
        }

        StringBuilder sb = new(length + 1);
        _ = NativeMethods.GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static class NativeMethods
    {
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("user32.dll")]
        public static extern nint GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextW(nint hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern int GetWindowTextLengthW(nint hWnd);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern nint OpenProcess(uint processAccess, bool bInheritHandle, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool QueryFullProcessImageNameW(nint hProcess, uint flags, StringBuilder exeName, ref uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(nint hObject);
    }
}
