using JblTuneFlexCtrl.Core.Protocol;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace JblTuneFlexCtrl.Ble;

/// <summary>GATT client for the excelpoint.com service using Windows.Devices.Bluetooth.</summary>
public sealed class WinRtGattLink : IGattLink
{
    private static readonly Guid ServiceUuid = Guid.Parse(GattIds.Service);
    private static readonly Guid NotifyUuid = Guid.Parse(GattIds.Notify);
    private static readonly Guid WriteUuid = Guid.Parse(GattIds.Write);
    private static readonly TimeSpan OpTimeout = TimeSpan.FromSeconds(10);

    private readonly BluetoothLEDevice _device;
    private readonly GattSession? _session;
    private readonly GattDeviceService _service;
    private readonly GattCharacteristic _notify;
    private readonly GattCharacteristic _write;
    private bool _disposed;

    public event Action<byte[]>? DataReceived;
    public event Action<bool>? ConnectionChanged;

    public bool IsConnected => !_disposed && _device.ConnectionStatus == BluetoothConnectionStatus.Connected;

    private WinRtGattLink(BluetoothLEDevice device, GattSession? session, GattDeviceService service,
        GattCharacteristic notify, GattCharacteristic write)
    {
        _device = device;
        _session = session;
        _service = service;
        _notify = notify;
        _write = write;
        _notify.ValueChanged += OnValueChanged;
        _device.ConnectionStatusChanged += OnConnectionStatusChanged;
    }

    private static Task<T> Timed<T>(IAsyncOperation<T> op, CancellationToken ct) =>
        op.AsTask(ct).WaitAsync(OpTimeout, ct);

    /// <summary>
    /// Connects to a paired JBL device. Tune Flex 2 only becomes reachable after an active LE scan, and
    /// (depending on firmware/state) advertises under a separate rotating LE address named "&lt;name&gt;-LE",
    /// so we look it up by both the Classic address and the paired name. The scan stays on until we are connected.
    /// </summary>
    public static async Task<WinRtGattLink> ConnectAsync(PairedJbl paired, Action<string>? progress = null,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(90));
        Exception? last = null;
        // value ticks = last advertisement; bool = name-matched LE (preferred) vs Classic.
        var candidates = new System.Collections.Concurrent.ConcurrentDictionary<ulong, (bool ByName, long Seen)>();
        var fresh = TimeSpan.FromSeconds(20);

        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (_, args) =>
        {
            var name = args.Advertisement.LocalName;
            bool byName = !string.IsNullOrEmpty(name) &&
                (name.Equals(paired.Name + "-LE", StringComparison.OrdinalIgnoreCase) || name.Equals(paired.Name, StringComparison.OrdinalIgnoreCase));
            if (!(byName || args.BluetoothAddress == paired.Address)) return;
            candidates.AddOrUpdate(args.BluetoothAddress,
                _ => (byName, Environment.TickCount64),
                (_, old) => (old.ByName || byName, Environment.TickCount64));
        };

        progress?.Invoke("Active BLE scan started (keep the buds out of the case).");
        watcher.Start();
        try
        {
            ulong tried = 0;
            int tryIndex = 0;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                long now = Environment.TickCount64;

                // Drop stale rotating LE addresses; keep the Classic address even if quiet.
                foreach (var kv in candidates)
                {
                    if (kv.Key != paired.Address && now - kv.Value.Seen > fresh.TotalMilliseconds)
                        candidates.TryRemove(kv.Key, out _);
                }

                // Prefer fresh name-matched LE advertisers. The Classic address often reports Connected /
                // Service found then times out on characteristics, so skip it while an LE name is visible.
                var named = candidates.Where(kv => kv.Value.ByName).Select(kv => kv.Key).ToList();
                var order = named.Count > 0
                    ? named
                    : candidates.Keys.ToList();
                if (order.Count == 0)
                {
                    await Task.Delay(500, ct);
                    continue;
                }

                var candidate = order[tryIndex % order.Count];
                tryIndex++;
                try
                {
                    progress?.Invoke($"Opening GATT on {candidate:X12} (try {tryIndex}, {order.Count} preferred of {candidates.Count} candidate(s))...");
                    tried = candidate;
                    var link = await TryOpenAsync(candidate, progress, ct);
                    if (link is not null) return link;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    last = ex;
                    progress?.Invoke($"Connect error on {candidate:X12}: {ex.Message}");
                }
                await Task.Delay(1000, ct);
            }

            throw new TimeoutException(
                (tried == 0
                    ? "The earbuds did not respond to an active BLE scan. "
                    : "Found the earbuds over BLE but could not open the control service. ")
                + "Make sure they are out of the case, connected in Windows, and Bluetooth is on."
                + (last is null ? "" : $" Last error: {last.Message}"));
        }
        finally
        {
            watcher.Stop();
        }
    }

    private static async Task<WinRtGattLink?> TryOpenAsync(ulong address, Action<string>? progress, CancellationToken ct)
    {
        var device = await Timed(BluetoothLEDevice.FromBluetoothAddressAsync(address), ct);
        progress?.Invoke($"FromBluetoothAddress {address:X12}: {(device is null ? "null" : device.ConnectionStatus.ToString())}");
        if (device is null) return null;

        try
        {
            var svcResult = await Timed(device.GetGattServicesForUuidAsync(ServiceUuid, BluetoothCacheMode.Uncached), ct);
            if (svcResult.Status != GattCommunicationStatus.Success || svcResult.Services.Count == 0)
            {
                progress?.Invoke($"GATT service lookup: {svcResult.Status}");
                device.Dispose();
                return null;
            }

            progress?.Invoke("Service found.");
            var service = svcResult.Services[0];
            var notify = await GetCharacteristicAsync(service, NotifyUuid, ct);
            var write = await GetCharacteristicAsync(service, WriteUuid, ct);
            if (notify is null || write is null)
            {
                progress?.Invoke("Control characteristics not found.");
                service.Dispose();
                device.Dispose();
                return null;
            }

            GattSession? session = null;
            try
            {
                session = await Timed(GattSession.FromDeviceIdAsync(device.BluetoothDeviceId), ct);
                session.MaintainConnection = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                progress?.Invoke($"GattSession unavailable: {ex.Message}");
            }

            progress?.Invoke("Characteristics found; enabling notifications.");
            var link = new WinRtGattLink(device, session, service, notify, write);
            var cccdValue = notify.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify)
                ? GattClientCharacteristicConfigurationDescriptorValue.Notify
                : GattClientCharacteristicConfigurationDescriptorValue.Indicate;
            var cccd = await Timed(notify.WriteClientCharacteristicConfigurationDescriptorAsync(cccdValue), ct);
            if (cccd != GattCommunicationStatus.Success)
            {
                await link.DisposeAsync();
                throw new InvalidOperationException($"Could not enable notifications: {cccd}");
            }
            progress?.Invoke("Connected (notifications enabled).");
            return link;
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    private static async Task<GattCharacteristic?> GetCharacteristicAsync(GattDeviceService service, Guid uuid, CancellationToken ct)
    {
        var res = await Timed(service.GetCharacteristicsForUuidAsync(uuid, BluetoothCacheMode.Uncached), ct);
        return res.Status == GattCommunicationStatus.Success && res.Characteristics.Count > 0 ? res.Characteristics[0] : null;
    }

    private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var reader = DataReader.FromBuffer(args.CharacteristicValue);
        var bytes = new byte[reader.UnconsumedBufferLength];
        reader.ReadBytes(bytes);
        DataReceived?.Invoke(bytes);
    }

    private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args) =>
        ConnectionChanged?.Invoke(sender.ConnectionStatus == BluetoothConnectionStatus.Connected);

    public async Task WriteAsync(byte[] data, bool withoutResponse, CancellationToken ct = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(WinRtGattLink));

        var writer = new DataWriter();
        writer.WriteBytes(data);
        var buffer = writer.DetachBuffer();

        var props = _write.CharacteristicProperties;
        bool canNoResp = props.HasFlag(GattCharacteristicProperties.WriteWithoutResponse);
        bool canResp = props.HasFlag(GattCharacteristicProperties.Write);
        var option = (withoutResponse && canNoResp) || !canResp ? GattWriteOption.WriteWithoutResponse : GattWriteOption.WriteWithResponse;

        var status = await Timed(_write.WriteValueAsync(buffer, option), ct);
        if (status != GattCommunicationStatus.Success)
            throw new IOException($"GATT write failed: {status}");
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _notify.ValueChanged -= OnValueChanged;
        _device.ConnectionStatusChanged -= OnConnectionStatusChanged;
        if (_session is not null) { _session.MaintainConnection = false; _session.Dispose(); }
        _service.Dispose();
        _device.Dispose();
        return ValueTask.CompletedTask;
    }
}
