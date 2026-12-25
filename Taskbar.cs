using System.Runtime.InteropServices;

namespace Snowland;

/// <summary>Hides and restores the Windows taskbar on every monitor.</summary>
static class Taskbar
{
    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? name);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);

    const uint ABM_GETSTATE = 4, ABM_SETSTATE = 10;
    const int ABS_AUTOHIDE = 1, ABS_ALWAYSONTOP = 2;

    static IntPtr Primary => FindWindow("Shell_TrayWnd", null);

    public static bool IsAutoHide()
    {
        var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = Primary };
        return ((long)SHAppBarMessage(ABM_GETSTATE, ref d) & ABS_AUTOHIDE) != 0;
    }

    static void SetAutoHide(bool on)
    {
        var d = new APPBARDATA
        {
            cbSize = Marshal.SizeOf<APPBARDATA>(),
            hWnd = Primary,
            lParam = on ? ABS_AUTOHIDE : ABS_ALWAYSONTOP,
        };
        SHAppBarMessage(ABM_SETSTATE, ref d);
    }

    static List<IntPtr> Windows()
    {
        var list = new List<IntPtr>();
        var main = Primary;
        if (main != IntPtr.Zero) list.Add(main);
        IntPtr w = IntPtr.Zero;
        while ((w = FindWindowEx(IntPtr.Zero, w, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) list.Add(w);
        return list;
    }

    /// <summary>Auto-hide on and the taskbar windows hidden: it does not even pop up at the screen edge.</summary>
    public static void Hide()
    {
        SetAutoHide(true);
        foreach (var h in Windows()) ShowWindow(h, 0);
    }

    /// <summary>Back the way the user had it.</summary>
    public static void Show(bool restoreAutoHide)
    {
        foreach (var h in Windows()) ShowWindow(h, 5);
        SetAutoHide(restoreAutoHide);
    }

    public static void ShowWindowsOnly()
    {
        foreach (var h in Windows()) ShowWindow(h, 5);
    }
}