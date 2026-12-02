using JblTuneFlexCtrl.Core.Model;

namespace JblTuneFlexCtrl.Core.Protocol;

/// <summary>Byte-level transport to the excelpoint.com GATT service.</summary>
public interface IGattLink : IAsyncDisposable
{
    bool IsConnected { get; }
    event Action<byte[]>? DataReceived;
    event Action<bool>? ConnectionChanged;
    Task WriteAsync(byte[] data, bool withoutResponse, CancellationToken ct = default);
}

public enum LogDirection { Tx, Rx, Info }

public sealed record LogEntry(DateTimeOffset Time, LogDirection Direction, string Text);

/// <summary>Protocol-level device API: typed controls on top of an <see cref="IGattLink"/>.</summary>
public sealed class TuneFlexController : IAsyncDisposable
{
    private readonly IGattLink _link;
    private readonly FrameAssembler _assembler = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _stateLock = new();
    private DeviceState _state = new();
    private SpatialMode _lastSpatialScene = SpatialMode.Movie;

    public TimeSpan InterCommandDelay { get; set; } = TimeSpan.FromMilliseconds(80);

    public TuneFlexController(IGattLink link)
    {
        _link = link;
        _link.DataReceived += OnData;
        _link.ConnectionChanged += c => ConnectionChanged?.Invoke(c);
    }

    public bool IsConnected => _link.IsConnected;
    public DeviceState State { get { lock (_stateLock) return _state; } }

    public event Action<DeviceState>? StateChanged;
    public event Action<HarmanFrame>? FrameReceived;
    public event Action<LogEntry>? Log;
    public event Action<bool>? ConnectionChanged;
    public event Action<Exception>? Faulted;

    public int FramesReceived { get; private set; }

    private void OnData(byte[] data)
    {
        Log?.Invoke(new LogEntry(DateTimeOffset.Now, LogDirection.Rx, Hex.Format(data)));
        foreach (var frame in _assembler.Push(data))
        {
            FramesReceived++;
            FrameReceived?.Invoke(frame);
            DeviceState next;
            lock (_stateLock)
            {
                next = StateReducer.Apply(_state, frame);
                if (next == _state) continue;
                _state = next;
            }
            if (next.Spatial is { } sp && sp != SpatialMode.Off) _lastSpatialScene = sp;
            StateChanged?.Invoke(next);
        }
    }

    public async Task SendAsync(HarmanFrame frame, CancellationToken ct = default)
    {
        var bytes = frame.Encode();
        await SendRawAsync(bytes, TuneFlex2Commands.NeedsWriteWithoutResponse(frame), ct).ConfigureAwait(false);
    }

    /// <summary>Send arbitrary bytes - still subject to the safety blocklist.</summary>
    public async Task SendRawAsync(byte[] bytes, bool withoutResponse = false, CancellationToken ct = default)
    {
        Safety.EnsureAllowed(bytes);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Log?.Invoke(new LogEntry(DateTimeOffset.Now, LogDirection.Tx, Hex.Format(bytes)));
            await _link.WriteAsync(bytes, withoutResponse, ct).ConfigureAwait(false);
            await Task.Delay(InterCommandDelay, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Faulted?.Invoke(ex);
            throw;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        foreach (var f in new[]
        {
            TuneFlex2Commands.GetDeviceInfo(),
            TuneFlex2Commands.GetBattery(),
            TuneFlex2Commands.GetNoiseMode(),
            TuneFlex2Commands.GetAncLevel(),
            TuneFlex2Commands.GetSpatial(),
            TuneFlex2Commands.GetSafeSound(),
            TuneFlex2Commands.GetSmartAv(),
        })
        {
            await SendAsync(f, ct).ConfigureAwait(false);
        }
        await RefreshEqAsync(ct).ConfigureAwait(false);
    }

    public Task RefreshBatteryAsync(CancellationToken ct = default) => SendAsync(TuneFlex2Commands.GetBattery(), ct);

    public async Task SetNoiseModeAsync(NoiseMode mode, CancellationToken ct = default)
    {
        await SendAsync(TuneFlex2Commands.SetNoiseMode(mode), ct).ConfigureAwait(false);
        await SendAsync(TuneFlex2Commands.GetNoiseMode(), ct).ConfigureAwait(false);
    }

    public async Task SetAncLevelAsync(int level, CancellationToken ct = default)
    {
        await SendAsync(TuneFlex2Commands.SetAncLevel(level), ct).ConfigureAwait(false);
        await SendAsync(TuneFlex2Commands.GetAncLevel(), ct).ConfigureAwait(false);
    }

    public async Task SetSpatialAsync(SpatialMode mode, CancellationToken ct = default)
    {
        await SendAsync(TuneFlex2Commands.SetSpatial(mode), ct).ConfigureAwait(false);
        await SendAsync(TuneFlex2Commands.GetSpatial(), ct).ConfigureAwait(false);
    }

    public async Task SetSafeSoundAsync(bool on, CancellationToken ct = default)
    {
        await SendAsync(TuneFlex2Commands.SetSafeSound(on), ct).ConfigureAwait(false);
        await SendAsync(TuneFlex2Commands.GetSafeSound(), ct).ConfigureAwait(false);
    }

    public async Task SetSmartAvAsync(SmartAvMode mode, CancellationToken ct = default)
    {
        await SendAsync(TuneFlex2Commands.SetSmartAv(mode), ct).ConfigureAwait(false);
        await Task.Delay(1500, ct).ConfigureAwait(false);
        if (IsConnected) await SendAsync(TuneFlex2Commands.GetSmartAv(), ct).ConfigureAwait(false);
    }

    /// <summary>Reads the design EQ (once) and the EQ currently in use.</summary>
    public async Task RefreshEqAsync(CancellationToken ct = default)
    {
        if (State.DesignEq is null) await SendAsync(TuneFlex2Commands.GetEq(EqPresets.Design), ct).ConfigureAwait(false);
        await SendAsync(TuneFlex2Commands.GetEq(EqPresets.Current), ct).ConfigureAwait(false);
    }

    public async Task SetEqPresetAsync(EqPreset preset, CancellationToken ct = default)
    {
        var curve = preset.ToCurve();
        curve = curve with { Calibration = EqCalibration.Calculate(State.DesignEq, curve) };
        await SendAsync(TuneFlex2Commands.SetEq(curve), ct).ConfigureAwait(false);
        await SendAsync(TuneFlex2Commands.GetEq(EqPresets.Current), ct).ConfigureAwait(false);
    }

    public async Task SetCustomEqAsync(IReadOnlyList<float> gainsDb, CancellationToken ct = default)
    {
        var curve = TuneFlex2Commands.CustomCurve(gainsDb, 0f);
        curve = curve with { Calibration = EqCalibration.Calculate(State.DesignEq, curve) };
        await SendAsync(TuneFlex2Commands.SetEq(curve), ct).ConfigureAwait(false);
        await SendAsync(TuneFlex2Commands.GetEq(EqPresets.Current), ct).ConfigureAwait(false);
    }

    public Task FindBudsAsync(bool left, bool right, CancellationToken ct = default) =>
        SendAsync(TuneFlex2Commands.FindMyBuds(left ? (byte)1 : (byte)0, right ? (byte)1 : (byte)0), ct);

    public Task StopFindBudsAsync(CancellationToken ct = default) =>
        SendAsync(TuneFlex2Commands.FindMyBuds(0, 0), ct);

    public SpatialMode LastSpatialScene => _lastSpatialScene;

    public ValueTask DisposeAsync() => _link.DisposeAsync();
}
