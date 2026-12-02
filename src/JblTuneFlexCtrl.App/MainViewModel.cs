using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using JblTuneFlexCtrl.Ble;
using JblTuneFlexCtrl.Core.Model;
using JblTuneFlexCtrl.Core.Protocol;

namespace JblTuneFlexCtrl.App;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class RelayCommand : ICommand
{
    private readonly Func<object?, Task> _run;
    private readonly Func<bool>? _canRun;

    public RelayCommand(Func<object?, Task> run, Func<bool>? canRun = null) { _run = run; _canRun = canRun; }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => _canRun?.Invoke() ?? true;
    public async void Execute(object? parameter) => await _run(parameter);
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class BatteryViewModel : ObservableObject
{
    private int? _percent;
    private bool _charging;

    public string Label { get; }
    public BatteryViewModel(string label) => Label = label;

    public void Update(BatteryInfo info)
    {
        _percent = info.Percent;
        _charging = info.Charging;
        Raise(nameof(Text));
        Raise(nameof(Value));
        Raise(nameof(Caption));
    }

    public int? Percent => _percent;
    public string Text => _percent is { } p ? $"{p}%" : "--";
    public double Value => _percent ?? 0;
    public string Caption => _percent is null ? "not reporting" : _charging ? "charging" : "";
}

public sealed class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly Dispatcher _ui;
    private readonly TuneFlexSession _session = new();
    private TuneFlexController? _controller;
    private CancellationTokenSource? _levelDebounce;
    private bool _suppress;

    private string _status = "Starting...";
    private SessionPhase _phase = SessionPhase.Disconnected;
    private NoiseMode? _noise;
    private SpatialMode? _spatial;
    private SmartAvMode? _smartAv;
    private bool _safeSound;
    private double _ancLevel = 4;
    private string _lastError = "";
    private string _deviceName = "JBL Tune Flex 2";

    public MainViewModel(Dispatcher ui)
    {
        _ui = ui;
        Left = new BatteryViewModel("Left");
        Right = new BatteryViewModel("Right");
        Case = new BatteryViewModel("Case");

        SetNoiseCommand = new RelayCommand(p => Run(c => c.SetNoiseModeAsync(Parse<NoiseMode>(p)), () => Noise = Parse<NoiseMode>(p)), () => IsConnected);
        SetSpatialCommand = new RelayCommand(p => Run(c => c.SetSpatialAsync(Parse<SpatialMode>(p)), () => Spatial = Parse<SpatialMode>(p)), () => IsConnected);
        SetSmartAvCommand = new RelayCommand(p => Run(c => c.SetSmartAvAsync(Parse<SmartAvMode>(p)), () => SmartAv = Parse<SmartAvMode>(p)), () => IsConnected);
        FindCommand = new RelayCommand(p => Run(c => (string?)p switch
        {
            "left" => c.FindBudsAsync(true, false),
            "right" => c.FindBudsAsync(false, true),
            _ => c.StopFindBudsAsync(),
        }), () => IsConnected);
        SetAncLevelCommand = new RelayCommand(p => { AncLevel = double.Parse(p?.ToString() ?? "4", System.Globalization.CultureInfo.InvariantCulture); return Task.CompletedTask; }, () => IsConnected);
        RefreshCommand = new RelayCommand(_ => Run(c => c.RefreshAsync()), () => IsConnected);
        ReconnectCommand = new RelayCommand(_ => { _session.Reconnect(); return Task.CompletedTask; });

        _session.StatusChanged += (phase, text) => _ui.BeginInvoke(() => OnStatus(phase, text));
        _session.ControllerChanged += c => _ui.BeginInvoke(() => OnController(c));
        _session.Log += e => { FileLog.Write(e); _ui.BeginInvoke(() => AddLog(e)); };
    }

    public BatteryViewModel Left { get; }
    public BatteryViewModel Right { get; }
    public BatteryViewModel Case { get; }
    public ObservableCollection<string> Log { get; } = new();

    public ICommand SetNoiseCommand { get; }
    public ICommand SetSpatialCommand { get; }
    public ICommand SetSmartAvCommand { get; }
    public ICommand SetAncLevelCommand { get; }
    public ICommand FindCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ReconnectCommand { get; }

    public event Action? StateUpdated;

    public bool IsConnected => _controller is not null;
    public bool IsSilent => _phase == SessionPhase.Silent;
    public string DeviceName { get => _deviceName; private set => Set(ref _deviceName, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string LastError { get => _lastError; private set => Set(ref _lastError, value); }

    public NoiseMode? Noise { get => _noise; private set { if (Set(ref _noise, value)) StateUpdated?.Invoke(); } }
    public SpatialMode? Spatial { get => _spatial; private set => Set(ref _spatial, value); }
    public SmartAvMode? SmartAv { get => _smartAv; private set => Set(ref _smartAv, value); }

    public bool SafeSound
    {
        get => _safeSound;
        set
        {
            if (!Set(ref _safeSound, value) || _suppress) return;
            _ = Run(c => c.SetSafeSoundAsync(value));
        }
    }

    public double AncLevel
    {
        get => _ancLevel;
        set
        {
            if (!Set(ref _ancLevel, Math.Round(value)) || _suppress) return;
            _levelDebounce?.Cancel();
            var cts = _levelDebounce = new CancellationTokenSource();
            _ = SendLevelAfterDelay((int)_ancLevel, cts.Token);
        }
    }

    public BatteryViewModel[] Batteries => new[] { Left, Right, Case };

    public void Start() => _session.Start();

    private async Task SendLevelAfterDelay(int level, CancellationToken ct)
    {
        try
        {
            await Task.Delay(350, ct);
            await Run(c => c.SetAncLevelAsync(level));
        }
        catch (OperationCanceledException) { }
    }

    private static T Parse<T>(object? p) where T : struct, Enum => Enum.Parse<T>(p?.ToString() ?? "", true);

    private async Task Run(Func<TuneFlexController, Task> action, Action? optimistic = null)
    {
        var c = _controller;
        if (c is null) return;
        try
        {
            optimistic?.Invoke();
            LastError = "";
            await action(c);
        }
        catch (SafetyException ex) { LastError = ex.Message; }
        catch (Exception ex) { LastError = $"Command failed: {ex.Message}"; }
    }

    private void OnStatus(SessionPhase phase, string text)
    {
        _phase = phase;
        Status = text;
        if (_session.Device is { } d) DeviceName = d.Name;
        Raise(nameof(IsSilent));
    }

    private void OnController(TuneFlexController? controller)
    {
        if (_controller is not null) _controller.StateChanged -= OnDeviceState;
        _controller = controller;
        if (controller is not null)
        {
            controller.StateChanged += OnDeviceState;
            Apply(controller.State);
        }
        Raise(nameof(IsConnected));
        Raise(nameof(IsSilent));
        foreach (var cmd in new[] { SetNoiseCommand, SetAncLevelCommand, SetSpatialCommand, SetSmartAvCommand, FindCommand, RefreshCommand })
            ((RelayCommand)cmd).Refresh();
        StateUpdated?.Invoke();
    }

    private void OnDeviceState(DeviceState s) => _ui.BeginInvoke(() => Apply(s));

    private void Apply(DeviceState s)
    {
        _suppress = true;
        try
        {
            Left.Update(s.Left);
            Right.Update(s.Right);
            Case.Update(s.Case);
            Noise = s.Noise ?? Noise;
            Spatial = s.Spatial ?? Spatial;
            SmartAv = s.SmartAv ?? SmartAv;
            if (s.SafeSound is { } ss) SafeSound = ss;
            if (s.AncLevel is { } lvl) AncLevel = lvl;
            if (!string.IsNullOrWhiteSpace(s.Name)) DeviceName = s.Name!;
        }
        finally { _suppress = false; }
        Raise(nameof(Batteries));
        StateUpdated?.Invoke();
    }

    private void AddLog(LogEntry e)
    {
        Log.Add($"{e.Time:HH:mm:ss.fff} {e.Direction.ToString().ToUpperInvariant(),-4} {e.Text}");
        while (Log.Count > 300) Log.RemoveAt(0);
    }

    public string TrayTooltip
    {
        get
        {
            if (!IsConnected) return "JBL Tune Flex 2 - disconnected";
            return $"L {Left.Text}  R {Right.Text}  Case {Case.Text}";
        }
    }

    public Task SetNoiseFromTray(NoiseMode mode) => Run(c => c.SetNoiseModeAsync(mode), () => Noise = mode);

    public ValueTask DisposeAsync() => _session.DisposeAsync();
}
