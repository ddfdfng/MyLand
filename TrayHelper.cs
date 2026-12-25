using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Snowland;

internal sealed class TrayHelper : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DestroyIcon(IntPtr hIcon);

    readonly NotifyIcon _notifyIcon;
    readonly Icon _trayIcon;
    readonly ToolStripMenuItem _startupItem;
    readonly ToolStripMenuItem _holidayItem;
    readonly ToolStripMenuItem _statsItem;
    readonly ToolStripMenuItem _taskbarItem;

    public event Action? StartupToggled;
    public event Action? HolidayToggled;
    public event Action? StatsToggled;
    public event Action? TaskbarToggled;
    public event Action? ExitRequested;

    public TrayHelper()
    {
        var brandItem = new ToolStripMenuItem("MyLand | dr.Studio")
        {
            Enabled = false
        };

        _startupItem = new ToolStripMenuItem("Автозапуск з Windows") { CheckOnClick = true };
        _holidayItem = new ToolStripMenuItem("Holiday mode") { CheckOnClick = true };
        _statsItem = new ToolStripMenuItem("System stats (CPU/RAM)") { CheckOnClick = true };
        _taskbarItem = new ToolStripMenuItem("Hide Windows taskbar") { CheckOnClick = true };
        var exitItem = new ToolStripMenuItem("Exit");

        _startupItem.Click += (_, _) => StartupToggled?.Invoke();
        _holidayItem.Click += (_, _) => HolidayToggled?.Invoke();
        _statsItem.Click += (_, _) => StatsToggled?.Invoke();
        _taskbarItem.Click += (_, _) => TaskbarToggled?.Invoke();
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        var menu = new ContextMenuStrip();
        menu.Items.Add(brandItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_startupItem);
        menu.Items.Add(_holidayItem);
        menu.Items.Add(_statsItem);
        menu.Items.Add(_taskbarItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = CreateDefaultIcon();
        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "MyLand",
            ContextMenuStrip = menu,
            Visible = true
        };
    }

    public void SyncStates(bool startup, bool holiday, bool stats, bool taskbar)
    {
        _startupItem.Checked = startup;
        _holidayItem.Checked = holiday;
        _statsItem.Checked = stats;
        _taskbarItem.Checked = taskbar;
    }

    static Icon CreateDefaultIcon()
    {
        using var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        using var brush = new SolidBrush(Color.FromArgb(46, 213, 115));
        g.FillEllipse(brush, 1, 1, 14, 14);

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}