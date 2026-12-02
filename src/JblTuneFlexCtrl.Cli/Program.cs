using JblTuneFlexCtrl.Ble;
using JblTuneFlexCtrl.Core.Model;
using JblTuneFlexCtrl.Core.Protocol;

// jbl-cli list                      paired JBL devices
// jbl-cli probe                     connect, query everything, print raw hex + parsed state
// jbl-cli noise <anc|aa|tt|off>     set noise mode
// jbl-cli level <1-7>               set ANC level
// jbl-cli spatial <off|movie|music|game>
// jbl-cli safesound <on|off>
// jbl-cli smartav <normal|audio|video>
// jbl-cli find <l|r|both|stop>
// jbl-cli raw "AA 25 01 00"         arbitrary frame (safety blocklist still applies)

var cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "probe";

if (cmd == "list")
{
    foreach (var d in await PairedJblFinder.FindAsync())
        Console.WriteLine($"{d}  connected={d.IsConnected}");
    return 0;
}

if (cmd == "scan")
{
    var seen = new Dictionary<ulong, string>();
    var w = new Windows.Devices.Bluetooth.Advertisement.BluetoothLEAdvertisementWatcher
    {
        ScanningMode = Windows.Devices.Bluetooth.Advertisement.BluetoothLEScanningMode.Active,
    };
    w.Received += (_, a) =>
    {
        var mfr = string.Join(",", a.Advertisement.ManufacturerData.Select(m => $"0x{m.CompanyId:X4}"));
        var uuids = string.Join(",", a.Advertisement.ServiceUuids);
        var line = $"{a.BluetoothAddress:X12} rssi={a.RawSignalStrengthInDBm} name='{a.Advertisement.LocalName}' mfr=[{mfr}] uuids=[{uuids}] type={a.AdvertisementType}";
        lock (seen) { if (seen.TryGetValue(a.BluetoothAddress, out var old) && old == line) return; seen[a.BluetoothAddress] = line; Console.WriteLine(line); }
    };
    w.Start();
    await Task.Delay(TimeSpan.FromSeconds(args.Length > 1 ? int.Parse(args[1]) : 15));
    w.Stop();
    return 0;
}

var devices = await PairedJblFinder.FindAsync();
var target = devices.FirstOrDefault(d => d.Name.Contains("Tune Flex 2", StringComparison.OrdinalIgnoreCase)) ?? devices.FirstOrDefault();
if (target is null)
{
    Console.Error.WriteLine("No paired JBL device found. Pair the earbuds in Windows Settings first.");
    return 2;
}
Console.WriteLine($"Target: {target}");

try
{
    await using var link = await WinRtGattLink.ConnectAsync(target, s => Console.WriteLine($"  [{s}]"), TimeSpan.FromSeconds(90));
    await using var ctl = new TuneFlexController(link);
    ctl.Log += e => Console.WriteLine($"  {e.Direction,-4} {e.Text}");

    await ctl.RefreshAsync();
    await Task.Delay(1500);

    switch (cmd)
    {
        case "probe": break;
        case "noise": await ctl.SetNoiseModeAsync(args[1].ToLowerInvariant() switch
            {
                "anc" => NoiseMode.Anc, "aa" or "ambient" => NoiseMode.AmbientAware, "tt" or "talk" => NoiseMode.TalkThru, _ => NoiseMode.Off,
            }); break;
        case "level": await ctl.SetAncLevelAsync(int.Parse(args[1])); break;
        case "spatial": await ctl.SetSpatialAsync(Enum.Parse<SpatialMode>(args[1], true)); break;
        case "safesound": await ctl.SetSafeSoundAsync(args[1].Equals("on", StringComparison.OrdinalIgnoreCase)); break;
        case "smartav": await ctl.SetSmartAvAsync(Enum.Parse<SmartAvMode>(args[1], true)); break;
        case "find":
            if (args[1] == "stop") await ctl.StopFindBudsAsync();
            else await ctl.FindBudsAsync(args[1] is "l" or "both", args[1] is "r" or "both");
            break;
        case "raw": await ctl.SendRawAsync(Hex.Parse(args[1])); break;
        default: Console.Error.WriteLine($"Unknown command '{cmd}'."); return 1;
    }

    await Task.Delay(2000);
    Console.WriteLine();
    PrintState(ctl.State);
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"FAILED: {ex.Message}");
    return 3;
}

static void PrintState(DeviceState s)
{
    static string B(BatteryInfo b) => b.Percent is { } p ? $"{p}%{(b.Charging ? " (charging)" : "")}" : "n/a";
    Console.WriteLine($"Name        : {s.Name}  PID=0x{s.ProductId:X4}");
    Console.WriteLine($"Battery     : L {B(s.Left)} | R {B(s.Right)} | Case {B(s.Case)}");
    Console.WriteLine($"Noise       : {s.Noise}  level={s.AncLevel}");
    Console.WriteLine($"Spatial     : {s.Spatial}");
    Console.WriteLine($"SafeSound   : {s.SafeSound}");
    Console.WriteLine($"Smart A/V   : {s.SmartAv}");
}
