using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Snowland;

internal static class StartupHelper
{
    const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string AppValueName = "MyLand";

    static string? CurrentExe =>
        Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;

    /// <summary>The exact command Windows runs at sign-in. --autostart tells the island it was started by Windows.</summary>
    static string BuildCommand(string exePath) => $"\"{exePath}\" --autostart";

    /// <summary>A build run from bin\ or obj\ (dotnet run) rather than a published or installed copy.</summary>
    static bool IsDevBuild(string exePath) =>
        (exePath.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase) || exePath.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase))
        && !exePath.Contains(@"\publish\", StringComparison.OrdinalIgnoreCase);

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = key?.GetValue(AppValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enable)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                         ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);

        if (enable)
        {
            string? exePath = CurrentExe;
            if (!string.IsNullOrWhiteSpace(exePath))
                key.SetValue(AppValueName, BuildCommand(exePath));
        }
        else
        {
            key.DeleteValue(AppValueName, throwOnMissingValue: false);
        }
    }

    /// <summary>
    /// If autostart is on but points somewhere else (an older build, a moved folder), point it at this copy.
    /// A copy run from the development folders never takes over, so "dotnet run" cannot hijack autostart.
    /// </summary>
    public static void RefreshPath()
    {
        try
        {
            string? exePath = CurrentExe;
            if (string.IsNullOrWhiteSpace(exePath) || IsDevBuild(exePath))
                return;

            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key?.GetValue(AppValueName) is not string current || string.IsNullOrWhiteSpace(current))
                return;   // autostart is off: nothing to refresh

            string wanted = BuildCommand(exePath);
            if (!string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(AppValueName, wanted);
                MyLandLog.Write("autostart now points to " + exePath);
            }
        }
        catch (Exception ex)
        {
            MyLandLog.Write("autostart refresh: " + ex.Message);
        }
    }
}
