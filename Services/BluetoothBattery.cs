using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace DynamicIsland.Services;

/// <summary>
/// Battery levels of Bluetooth devices, as Windows shows them in Settings → Bluetooth (headphones, mice, controllers
/// that report one), and which devices are connected right now. Read-only; any thread.
/// </summary>
public static class BluetoothBattery
{
    public sealed record Device(string Name, int? Battery, bool Connected);

    // DEVPKEY_Bluetooth_Battery: the level Windows keeps on the device's node
    private const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private const string BluetoothClass = "System.Devices.ClassGuid:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\"";

    public static async Task<List<Device>> ReadAsync()
    {
        // connected right now: classic Bluetooth (headphones…) and Bluetooth LE (mice, keyboards, controllers)
        var connected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var selector in new[]
        {
            BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
            BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
        })
        {
            try
            {
                foreach (var d in await DeviceInformation.FindAllAsync(selector))
                    if (!string.IsNullOrWhiteSpace(d.Name)) connected.Add(d.Name.Trim());
            }
            catch (Exception e) { Log.Write("bluetooth: connected: " + e.Message); }
        }

        // battery levels, by the device's name
        var battery = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var nodes = await DeviceInformation.FindAllAsync(BluetoothClass, [BatteryKey], DeviceInformationKind.Device);
            foreach (var d in nodes)
                if (!string.IsNullOrWhiteSpace(d.Name) && d.Properties.TryGetValue(BatteryKey, out var v) && v is byte or int or uint)
                    battery[d.Name.Trim()] = Convert.ToInt32(v);
        }
        catch (Exception e) { Log.Write("bluetooth: battery: " + e.Message); }

        return connected.Select(n => new Device(n, battery.TryGetValue(n, out int b) && b is >= 0 and <= 100 ? b : null, true))
            .Concat(battery.Keys.Where(n => !connected.Contains(n)).Select(n => new Device(n, battery[n], false)))
            .ToList();
    }
}
