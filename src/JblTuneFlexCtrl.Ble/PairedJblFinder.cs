using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace JblTuneFlexCtrl.Ble;

public sealed record PairedJbl(string Name, ulong Address, bool IsConnected)
{
    public string AddressText => string.Join(':', Enumerable.Range(0, 6).Select(i => ((Address >> ((5 - i) * 8)) & 0xFF).ToString("X2")));

    public override string ToString() => $"{Name} ({AddressText})";
}

/// <summary>
/// The excelpoint.com GATT service is unauthenticated, so we only ever talk to JBL devices
/// that the user has already paired in Windows.
/// </summary>
public static class PairedJblFinder
{
    public static async Task<IReadOnlyList<PairedJbl>> FindAsync()
    {
        var infos = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true));
        var result = new List<PairedJbl>();
        foreach (var info in infos)
        {
            if (!info.Name.StartsWith("JBL", StringComparison.OrdinalIgnoreCase)) continue;
            using var dev = await BluetoothDevice.FromIdAsync(info.Id);
            if (dev is null) continue;
            result.Add(new PairedJbl(info.Name, dev.BluetoothAddress, dev.ConnectionStatus == BluetoothConnectionStatus.Connected));
        }
        return result;
    }
}
