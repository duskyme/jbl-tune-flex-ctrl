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

    private static Task<T> Timed<T>(IAsyncOperation<T> op, CancellationToken ct)
    {
        // Do not use AsTask here: on this MediaTek stack some GATT calls block inside AsTask
        // forever, which also prevents Task.Delay/WhenAny timeouts from running on that thread.
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Timer? timer = null;
        CancellationTokenRegistration reg = default;

        void Finish(Action apply)
        {
            timer?.Dispose();
            reg.Dispose();
            apply();
        }

        timer = new Timer(_ =>
        {
            try { op.Cancel(); } catch { /* ignored */ }
            Finish(() => tcs.TrySetException(
                new TimeoutException($"Bluetooth operation timed out after {OpTimeout.TotalSeconds:0}s.")));
        }, null, OpTimeout, Timeout.InfiniteTimeSpan);

        if (ct.CanBeCanceled)
        {
            reg = ct.Register(() =>
            {
                try { op.Cancel(); } catch { /* ignored */ }
                Finish(() => tcs.TrySetCanceled(ct));
            });
        }

        op.Completed = (info, status) =>
        {
            try
            {
                switch (status)
                {
                    case AsyncStatus.Completed:
                        Finish(() => tcs.TrySetResult(info.GetResults()));
                        break;
                    case AsyncStatus.Canceled:
                        Finish(() => tcs.TrySetCanceled(ct));
                        break;
                    default:
                        Finish(() => tcs.TrySetException(
                            info.ErrorCode ?? new InvalidOperationException($"Bluetooth operation failed: {status}")));
                        break;
                }
            }
            catch (Exception ex)
            {
                Finish(() => tcs.TrySetException(ex));
            }
        };

        return tcs.Task;
    }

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
                    // Give Windows time to drop a half-open GATT link before the next try.
                    await Task.Delay(6000, ct);
                    continue;
                }
                await Task.Delay(1500, ct);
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
        BluetoothLEDevice? device = await Timed(BluetoothLEDevice.FromBluetoothAddressAsync(address), ct);
        progress?.Invoke($"FromBluetoothAddress {address:X12}: {(device is null ? "null" : device.ConnectionStatus.ToString())}");
        if (device is null) return null;

        GattDeviceService? service = null;
        GattSession? session = null;
        try
        {
            var svcResult = await Timed(device.GetGattServicesForUuidAsync(ServiceUuid, BluetoothCacheMode.Uncached), ct);
            if (svcResult.Status != GattCommunicationStatus.Success || svcResult.Services.Count == 0)
            {
                progress?.Invoke($"GATT service lookup: {svcResult.Status}");
                return null;
            }

            progress?.Invoke("Service found.");
            service = svcResult.Services[0];
            for (int i = 1; i < svcResult.Services.Count; i++) svcResult.Services[i].Dispose();

            progress?.Invoke("Reading characteristics...");
            // Prefer Cached: the Uncached service open usually already filled the GATT DB, and a second
            // Uncached round-trip is what hangs on this MediaTek adapter after a failed attempt.
            var notifyRes = await Timed(service.GetCharacteristicsForUuidAsync(NotifyUuid, BluetoothCacheMode.Cached), ct);
            if (notifyRes.Status != GattCommunicationStatus.Success || notifyRes.Characteristics.Count == 0)
                notifyRes = await Timed(service.GetCharacteristicsForUuidAsync(NotifyUuid, BluetoothCacheMode.Uncached), ct);
            var writeRes = await Timed(service.GetCharacteristicsForUuidAsync(WriteUuid, BluetoothCacheMode.Cached), ct);
            if (writeRes.Status != GattCommunicationStatus.Success || writeRes.Characteristics.Count == 0)
                writeRes = await Timed(service.GetCharacteristicsForUuidAsync(WriteUuid, BluetoothCacheMode.Uncached), ct);
            var notify = notifyRes.Status == GattCommunicationStatus.Success && notifyRes.Characteristics.Count > 0
                ? notifyRes.Characteristics[0] : null;
            var write = writeRes.Status == GattCommunicationStatus.Success && writeRes.Characteristics.Count > 0
                ? writeRes.Characteristics[0] : null;
            if (notify is null || write is null)
            {
                progress?.Invoke("Control characteristics not found.");
                return null;
            }
            progress?.Invoke("Characteristics found; enabling notifications.");

            try
            {
                session = await Timed(GattSession.FromDeviceIdAsync(device.BluetoothDeviceId), ct);
                session.MaintainConnection = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not TimeoutException)
            {
                progress?.Invoke($"GattSession unavailable: {ex.Message}");
                session = null;
            }

            var link = new WinRtGattLink(device, session, service, notify, write);
            service = null;
            session = null;
            device = null;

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
        catch (TimeoutException)
        {
            // Disposing a GattDeviceService while its IAsyncOperation is still outstanding deadlocks
            // the calling thread on this adapter. Hand ownership to a background cleanup instead.
            Abandon(ref session, ref service, ref device);
            throw;
        }
        finally
        {
            session?.Dispose();
            service?.Dispose();
            device?.Dispose();
        }
    }

    private static void Abandon(ref GattSession? session, ref GattDeviceService? service, ref BluetoothLEDevice? device)
    {
        var s = session; var svc = service; var d = device;
        session = null; service = null; device = null;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(2000).ConfigureAwait(false); }
            catch { /* ignored */ }
            try { s?.Dispose(); } catch { /* ignored */ }
            try { svc?.Dispose(); } catch { /* ignored */ }
            try { d?.Dispose(); } catch { /* ignored */ }
        });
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
