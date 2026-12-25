using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Snowland;

/// <summary>
/// Starting with Windows brings two problems for "hide the taskbar": at sign-in Explorer may not have created
/// the taskbar yet (so the first Hide finds nothing), and if Explorer ever restarts, a new visible taskbar
/// appears. This keeps the taskbar hidden in both cases. It never acts when the option is off.
/// </summary>
public partial class MainWindow
{
    static class TaskbarProbe
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string? cls, string? name);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint RegisterWindowMessage(string name);

        public static bool IsPresent => FindWindow("Shell_TrayWnd", null) != IntPtr.Zero;

        public static bool IsVisible
        {
            get
            {
                IntPtr h = FindWindow("Shell_TrayWnd", null);
                return h != IntPtr.Zero && IsWindowVisible(h);
            }
        }
    }

    // every 3 s for the first minute after start (20 checks)
    const int TaskbarGuardChecks = 20;

    readonly DispatcherTimer _taskbarGuard = new() { Interval = TimeSpan.FromSeconds(3) };
    int _taskbarGuardTicks;
    uint _wmTaskbarCreated;

    void InitTaskbarGuard()
    {
        // Explorer announces a new taskbar with this broadcast message
        _wmTaskbarCreated = TaskbarProbe.RegisterWindowMessage("TaskbarCreated");

        if (PresentationSource.FromVisual(this) is HwndSource source)
            source.AddHook(TaskbarMessageHook);

        _taskbarGuard.Tick += (_, _) =>
        {
            _taskbarGuardTicks++;

            if (_settings.HideTaskbar && TaskbarProbe.IsPresent && TaskbarProbe.IsVisible)
                Taskbar.Hide();

            if (!_settings.HideTaskbar || _taskbarGuardTicks >= TaskbarGuardChecks)
                _taskbarGuard.Stop();
        };

        if (_settings.HideTaskbar)
            RestartTaskbarGuard();
    }

    void RestartTaskbarGuard()
    {
        _taskbarGuardTicks = 0;
        _taskbarGuard.Stop();
        _taskbarGuard.Start();
    }

    IntPtr TaskbarMessageHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_wmTaskbarCreated != 0 && (uint)msg == _wmTaskbarCreated && _settings.HideTaskbar)
        {
            // Explorer started (or restarted): hide its new taskbar, and watch for a minute while it settles
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                Taskbar.Hide();
                RestartTaskbarGuard();
            }));
        }

        return IntPtr.Zero;
    }
}
