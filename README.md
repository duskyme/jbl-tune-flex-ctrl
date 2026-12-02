# JBL Tune Flex 2 Control (.NET / WPF)

Native Windows app for JBL Tune Flex 2 earbuds. It talks Harman Protocol 3 over BLE GATT through
`Windows.Devices.Bluetooth`, with no vendor software or extra NuGet packages.

Controls: battery (L/R/case), noise control (ANC / Ambient Aware / TalkThru / Off) with ANC level 1-7,
Spatial Sound (Off/Movie/Music/Game), SafeSound, Smart Audio/Video, Find My Buds. It has a tray icon that shows battery.

## Requirements

- Windows 10 19041+ with a Bluetooth LE adapter
- .NET 8 SDK (`global.json` pins 8.x)
- The earbuds paired in Windows (Settings > Bluetooth), out of the case

## Run

```powershell
dotnet run --project src/JblTuneFlexCtrl.App            # GUI (add -- --minimized to start in the tray)
dotnet run --project src/JblTuneFlexCtrl.Cli -- probe   # connect, query everything, print raw hex + parsed state
dotnet run --project src/JblTuneFlexCtrl.Cli -- list
dotnet run --project src/JblTuneFlexCtrl.Cli -- noise anc|aa|tt|off
dotnet run --project src/JblTuneFlexCtrl.Cli -- level 1..7
dotnet run --project src/JblTuneFlexCtrl.Cli -- spatial off|movie|music|game
dotnet run --project src/JblTuneFlexCtrl.Cli -- safesound on|off
dotnet run --project src/JblTuneFlexCtrl.Cli -- smartav normal|audio|video
dotnet run --project src/JblTuneFlexCtrl.Cli -- find l|r|both|stop
dotnet run --project src/JblTuneFlexCtrl.Cli -- raw "AA 25 01 00"
dotnet run --project src/JblTuneFlexCtrl.Cli -- scan 15  # diagnostic: dump BLE advertisements
dotnet test
```

## Layout

| Project | Purpose |
| --- | --- |
| `src/JblTuneFlexCtrl.Core` | Framing, command builders, state reducer, safety blocklist, controller (no OS dependencies) |
| `src/JblTuneFlexCtrl.Ble` | WinRT discovery, GATT link, auto-reconnecting session |
| `src/JblTuneFlexCtrl.Cli` | Command-line tool and diagnostics |
| `src/JblTuneFlexCtrl.App` | WPF UI and tray |
| `tests/JblTuneFlexCtrl.Tests` | xunit tests for the protocol, using captured vectors and a fake link |

## Safety

Commands 0x13, 0x15, 0x95, 0x97, 0xAA and 0xF0 (reset, factory/OTA-related) are refused in
`Safety.EnsureAllowed`, including for `raw`. The app only connects to paired devices whose name starts with "JBL".

## Windows BLE notes

- The buds are Classic-paired, so `BluetoothLEDevice.FromBluetoothAddressAsync` returns null until an **active**
  LE scan has seen them. The scan stays on until connected.
- On the tested unit the buds advertise as `JBL Tune Flex 2-LE` on a rotating random address, so discovery matches by name too.

## Hardware status (tested unit)

- Replies verified live: device info, battery L/R/case, noise mode get/set (ANC, Ambient Aware), ANC level get/set, and Spatial Sound / SafeSound / Smart A/V reads.
- **Setters not yet verified on hardware:** Spatial Sound, SafeSound, Smart Audio/Video, Find My Buds.
- Two LE addresses advertise for the buds. The Classic address answers "Unreachable"; the working one is a rotating random address named `JBL Tune Flex 2-LE`. The app tries both (name match first) and may need a few attempts.
- Log file: `%LOCALAPPDATA%\JblTuneFlexCtrl\app.log` (every TX/RX line). The window's "Protocol log" expander shows the same.