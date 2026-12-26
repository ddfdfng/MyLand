using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Snowland;

static class FullscreenHelper
{
    const int GWL_STYLE = -16;
    const long WS_CAPTION = 0x00C00000L;
    const long WS_THICKFRAME = 0x00040000L;

    const int SM_CXSCREEN = 0;
    const int SM_CYSCREEN = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int nIndex);

    public static bool IsAnyFullscreenAppActive(Window islandWindow)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero)
            return false;

        IntPtr islandHwnd = new WindowInteropHelper(islandWindow).Handle;
        if (fg == islandHwnd)
            return false;

        if (!IsWindowVisible(fg))
            return false;

        string cls = GetWindowClassName(fg);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return false;

        string processName = GetProcessName(fg);
        if (string.Equals(processName, "Telegram", StringComparison.OrdinalIgnoreCase))
            return false;

        long style = GetWindowLongPtr(fg, GWL_STYLE).ToInt64();
        bool hasCaptionOrBorder = (style & (WS_CAPTION | WS_THICKFRAME)) != 0;
        if (hasCaptionOrBorder)
            return false;

        if (!GetWindowRect(fg, out RECT rect))
            return false;

        int w = rect.Right - rect.Left;
        int h = rect.Bottom - rect.Top;

        int screenW = GetSystemMetrics(SM_CXSCREEN);
        int screenH = GetSystemMetrics(SM_CYSCREEN);

        if (screenW <= 0 || screenH <= 0)
        {
            screenW = (int)SystemParameters.PrimaryScreenWidth;
            screenH = (int)SystemParameters.PrimaryScreenHeight;
        }

        if (w <= 0 || h <= 0)
            return false;

        return rect.Left <= 0 && rect.Top <= 0 && w >= screenW && h >= screenH;
    }

    public static void SetBackgroundTimersPaused(
        bool paused,
        DispatcherTimer mediaTimer,
        UIElement? snowCanvas,
        UIElement? garlandCanvas,
        bool snowEnabled,
        bool garlandEnabled)
    {
        if (paused)
        {
            if (mediaTimer.IsEnabled)
                mediaTimer.Stop();

            if (snowCanvas != null)
                snowCanvas.Visibility = Visibility.Collapsed;

            if (garlandCanvas != null)
                garlandCanvas.Visibility = Visibility.Collapsed;
        }
        else
        {
            if (snowCanvas != null)
                snowCanvas.Visibility = snowEnabled ? Visibility.Visible : Visibility.Collapsed;

            if (garlandCanvas != null)
                garlandCanvas.Visibility = garlandEnabled ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    static string GetWindowClassName(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        int len = GetClassName(hWnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }

    static string GetProcessName(IntPtr hWnd)
    {
        try
        {
            _ = GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0)
                return string.Empty;

            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }
}
