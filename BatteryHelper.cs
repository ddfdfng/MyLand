
using System;
using System.Runtime.InteropServices;

namespace Snowland;

static class BatteryHelper
{
    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetSystemPowerStatus(
        out SYSTEM_POWER_STATUS lpSystemPowerStatus
    );

    public static (int Percent, bool Charging, bool HasBattery) Read()
    {
        try
        {
            if (!GetSystemPowerStatus(out var status))
                return (0, false, false);

            bool hasBattery =
                (status.BatteryFlag & 128) == 0 &&
                status.BatteryLifePercent <= 100;

            if (!hasBattery)
                return (100, status.ACLineStatus == 1, false);

            int percent = Math.Clamp(
                (int)status.BatteryLifePercent, 0, 100
            );

            bool charging =
                status.ACLineStatus == 1 ||
                (status.BatteryFlag & 8) != 0;

            return (percent, charging, true);
        }
        catch
        {
            return (0, false, false);
        }
    }
}
