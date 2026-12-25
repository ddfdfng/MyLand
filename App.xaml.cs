using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Snowland;

public partial class App : Application
{
    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_APPWINDOW = 0x00040000;
    const int SW_HIDE = 0;

    Window? _owner;
    Mutex? _singleInstance;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr newStyle);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = ShutdownMode.OnMainWindowClose;

        // started by Windows at sign-in (the Run entry adds --autostart): never show error windows then
        bool autostart = e.Args.Contains("--autostart");

        // only one island: a second launch (a double click, or autostart plus a manual start) just exits
        _singleInstance = new Mutex(true, @"Local\MyLand.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        // the autostart entry follows the program if it was moved (a development build never takes it over)
        StartupHelper.RefreshPath();

        DispatcherUnhandledException += (_, args) =>
        {
            // one broken feature must not close the island or interrupt you with a window
            MyLandLog.Write("runtime error: " + args.Exception);
            args.Handled = true;
        };

        try
        {
            _owner = new Window
            {
                Width = 1,
                Height = 1,
                Left = -10000,
                Top = -10000,
                Opacity = 0,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                AllowsTransparency = true,
                Background = Brushes.Transparent
            };

            _owner.Show();

            IntPtr ownerHwnd = new WindowInteropHelper(_owner).Handle;
            if (ownerHwnd != IntPtr.Zero)
            {
                long exStyle = GetWindowLongPtr(ownerHwnd, GWL_EXSTYLE).ToInt64();
                exStyle |= WS_EX_TOOLWINDOW;
                exStyle &= ~WS_EX_APPWINDOW;
                SetWindowLongPtr(ownerHwnd, GWL_EXSTYLE, new IntPtr(exStyle));
                ShowWindow(ownerHwnd, SW_HIDE);
            }

            var window = new MainWindow
            {
                Owner = _owner
            };

            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            MyLandLog.Write("startup error: " + ex);

            if (!autostart)
            {
                MessageBox.Show(
                    ex.ToString(),
                    "MyLand Startup Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error
                );
            }

            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _owner?.Close();

        try { _singleInstance?.ReleaseMutex(); } catch { /* not owned */ }
        _singleInstance?.Dispose();
        _singleInstance = null;

        base.OnExit(e);
    }
}