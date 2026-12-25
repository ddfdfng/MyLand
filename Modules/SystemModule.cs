using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Controls;

namespace Snowland.Modules;

public sealed class SystemModule(TextBlock targetText) : IIslandModule
{
    readonly PerformanceCounter _cpuCounter = new("Processor", "% Processor Time", "_Total", readOnly: true);
    double _lastUpdate = -10;
    bool _primed;

    public string Name => "System";
    public bool IsEnabled { get; set; } = true;

    public void OnIslandOpened()
    {
        _lastUpdate = -10; // оновити одразу при розгортанні
        if (!_primed)
        {
            try
            {
                _ = _cpuCounter.NextValue(); // перший виклик завжди базовий
                _primed = true;
            }
            catch { }
        }
    }

    public void OnIslandClosed() { }

    public void Tick(double elapsedSeconds)
    {
        if (!IsEnabled) return;
        if (elapsedSeconds - _lastUpdate < 1.0) return; // оновлюємо раз на 1 сек
        _lastUpdate = elapsedSeconds;

        int cpuPercent = ReadCpuPercent();
        var (usedGb, totalGb, ramPercent) = ReadRamInfo();

        targetText.Text = $"CPU {cpuPercent}%  ·  RAM {usedGb:F1}/{totalGb:F1} GB ({ramPercent}%)";
    }

    int ReadCpuPercent()
    {
        try
        {
            if (!_primed)
            {
                _ = _cpuCounter.NextValue();
                _primed = true;
                return 0;
            }
            float val = _cpuCounter.NextValue();
            return (int)Math.Clamp(Math.Round(val), 0, 100);
        }
        catch
        {
            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    static (double UsedGb, double TotalGb, int Percent) ReadRamInfo()
    {
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
            {
                const double gb = 1024.0 * 1024.0 * 1024.0;
                double totalGb = mem.ullTotalPhys / gb;
                double usedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / gb;
                int pct = (int)Math.Clamp(mem.dwMemoryLoad, 0, 100);
                return (usedGb, totalGb, pct);
            }
        }
        catch { }

        return (0, 0, 0);
    }

    public void Dispose()
    {
        try { _cpuCounter.Dispose(); } catch { }
    }
}