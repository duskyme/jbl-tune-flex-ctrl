using JblTuneFlexCtrl.Core.Protocol;
using Windows.Devices.Bluetooth;

namespace JblTuneFlexCtrl.Ble;

public enum SessionPhase { Searching, Connecting, Connected, Silent, Disconnected }

/// <summary>
/// Keeps one <see cref="TuneFlexController"/> alive: finds the paired JBL, connects, refreshes state,
/// and reconnects when the link or the Classic audio connection drops.
/// </summary>
public sealed class TuneFlexSession : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private volatile bool _dropRequested;

    public SessionPhase Phase { get; private set; } = SessionPhase.Disconnected;
    public string Status { get; private set; } = "Starting...";
    public PairedJbl? Device { get; private set; }
    public TuneFlexController? Controller { get; private set; }

    public event Action<SessionPhase, string>? StatusChanged;
    public event Action<TuneFlexController?>? ControllerChanged;
    public event Action<LogEntry>? Log;

    public void Start() => _loop ??= Task.Run(() => RunAsync(_cts.Token));

    /// <summary>Drop the current link (if any) and reconnect right away.</summary>
    public void Reconnect()
    {
        _dropRequested = true;
    }

    private void SetStatus(SessionPhase phase, string text)
    {
        Phase = phase;
        Status = text;
        Log?.Invoke(new LogEntry(DateTimeOffset.Now, LogDirection.Info, text));
        StatusChanged?.Invoke(phase, text);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                _dropRequested = false;
                SetStatus(SessionPhase.Searching, "Looking for a paired JBL Tune Flex 2...");
                var devices = await PairedJblFinder.FindAsync();
                var paired = devices.FirstOrDefault(d => d.Name.Contains("Tune Flex 2", StringComparison.OrdinalIgnoreCase))
                             ?? devices.FirstOrDefault();
                if (paired is null)
                {
                    SetStatus(SessionPhase.Disconnected, "No paired JBL device found. Pair the earbuds in Windows Bluetooth settings.");
                    await Task.Delay(TimeSpan.FromSeconds(10), ct);
                    continue;
                }
                Device = paired;

                SetStatus(SessionPhase.Connecting, $"Connecting to {paired.Name}...");
                await using var link = await WinRtGattLink.ConnectAsync(paired,
                    s => Log?.Invoke(new LogEntry(DateTimeOffset.Now, LogDirection.Info, s)),
                    TimeSpan.FromSeconds(45), ct);
                await using var controller = new TuneFlexController(link);
                controller.Log += e => Log?.Invoke(e);

                var faulted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                controller.Faulted += ex => faulted.TrySetResult();

                using var classic = await BluetoothDevice.FromBluetoothAddressAsync(paired.Address);
                void OnClassic(BluetoothDevice d, object _)
                {
                    if (d.ConnectionStatus == BluetoothConnectionStatus.Disconnected) faulted.TrySetResult();
                }
                if (classic is not null) classic.ConnectionStatusChanged += OnClassic;

                Controller = controller;
                ControllerChanged?.Invoke(controller);
                SetStatus(SessionPhase.Connected, $"Connected to {paired.Name}");

                try
                {
                    await controller.RefreshAsync(ct);
                    await Task.Delay(TimeSpan.FromSeconds(3), ct);
                    if (controller.FramesReceived == 0)
                        SetStatus(SessionPhase.Silent,
                            "Connected over BLE, but the earbuds are not answering commands (see log).");

                    var nextRefresh = DateTime.UtcNow + TimeSpan.FromMinutes(10);
                    while (!ct.IsCancellationRequested && !faulted.Task.IsCompleted && !_dropRequested)
                    {
                        await Task.WhenAny(faulted.Task, Task.Delay(500, ct));
                        if (DateTime.UtcNow >= nextRefresh)
                        {
                            nextRefresh = DateTime.UtcNow + TimeSpan.FromMinutes(10);
                            await controller.RefreshAsync(ct);
                        }
                    }
                }
                finally
                {
                    if (classic is not null) classic.ConnectionStatusChanged -= OnClassic;
                    Controller = null;
                    ControllerChanged?.Invoke(null);
                }

                SetStatus(SessionPhase.Disconnected, "Disconnected.");
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                SetStatus(SessionPhase.Disconnected, $"Connection failed: {ex.Message}");
                try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null) try { await _loop; } catch { }
        _cts.Dispose();
    }
}
