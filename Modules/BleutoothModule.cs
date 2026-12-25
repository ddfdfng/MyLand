using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace Snowland;

public sealed class BluetoothModule : IDisposable
{
    readonly DispatcherTimer _timer;
    readonly Action<bool, int?> _onStatusChanged;

    bool _isChecking;
    bool _disposed;
    bool? _lastConnected;
    int? _lastBattery;

    public BluetoothModule(Action<bool, int?> onStatusChanged)
    {
        _onStatusChanged = onStatusChanged;

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };

        _timer.Tick += async (_, _) => await CheckAsync();
    }

    public async Task StartAsync()
    {
        await CheckAsync();

        if (!_disposed)
            _timer.Start();
    }

    async Task CheckAsync()
    {
        if (_isChecking || _disposed)
            return;

        _isChecking = true;

        try
        {
            if (!await IsBluetoothRadioOnAsync())
            {
                Publish(false, null);
                return;
            }

            string selector = BluetoothDevice.GetDeviceSelectorFromConnectionStatus(
                BluetoothConnectionStatus.Connected);

            string[] properties =
            [
                "System.Devices.Aep.Bluetooth.Cod.Major",
                "System.Devices.Aep.Bluetooth.Cod.Services.Audio",
                "System.Devices.BatteryLife"
            ];

            var devices = await DeviceInformation.FindAllAsync(selector, properties);
            var headphones = devices.FirstOrDefault(IsHeadphones);

            if (headphones == null)
            {
                Publish(false, null);
                return;
            }

            int? battery = ReadBattery(headphones);
            Publish(true, battery);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Bluetooth error: {ex}");
            Publish(false, null);
        }
        finally
        {
            _isChecking = false;
        }
    }

    static async Task<bool> IsBluetoothRadioOnAsync()
    {
        try
        {
            var radios = await Radio.GetRadiosAsync();
            var btRadios = radios.Where(r => r.Kind == RadioKind.Bluetooth).ToList();
            if (btRadios.Count == 0)
                return true;

            return btRadios.Any(r => r.State == RadioState.On);
        }
        catch
        {
            return true;
        }
    }

    void Publish(bool connected, int? battery)
    {
        if (_lastConnected == connected && _lastBattery == battery)
            return;

        _lastConnected = connected;
        _lastBattery = battery;
        _onStatusChanged(connected, battery);
    }

    static bool IsHeadphones(DeviceInformation device)
    {
        if (TryReadInt(device, "System.Devices.Aep.Bluetooth.Cod.Major", out int major) && major == 4)
            return true;

        string name = device.Name.ToLowerInvariant();
        string[] keywords =
        [
            "headphone", "headset", "earbud", "airpods", "buds",
            "beats", "soundcore", "sony wh", "sony wf", "jbl", "quietcomfort"
        ];

        return keywords.Any(name.Contains);
    }

    static int? ReadBattery(DeviceInformation device)
    {
        if (!TryReadInt(device, "System.Devices.BatteryLife", out int percent))
            return null;

        return percent is >= 0 and <= 100 ? percent : null;
    }

    static bool TryReadInt(DeviceInformation device, string property, out int result)
    {
        result = 0;
        try
        {
            if (!device.Properties.TryGetValue(property, out object? value) || value == null)
                return false;

            result = Convert.ToInt32(value);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
    }
}