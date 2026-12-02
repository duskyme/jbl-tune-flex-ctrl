using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using System.Linq;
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

public sealed class EqBandViewModel : ObservableObject
{
    private double _gain;
    private readonly Action _changed;

    public EqBandViewModel(float frequencyHz, Action changed)
    {
        Label = EqPresets.FrequencyLabel(frequencyHz);
        _changed = changed;
    }

    public string Label { get; }

    public double Gain
    {
        get => _gain;
        set
        {
            var v = Math.Round(Math.Clamp(value, EqPresets.MinGainDb, EqPresets.MaxGainDb) * 2) / 2;
            if (!Set(ref _gain, v)) return;
            Raise(nameof(GainText));
            _changed();
        }
    }

    public string GainText => _gain == 0 ? "0" : _gain.ToString("+0.#;-0.#", System.Globalization.CultureInfo.InvariantCulture);

    public void SetSilently(double v)
    {
        _gain = Math.Round(Math.Clamp(v, EqPresets.MinGainDb, EqPresets.MaxGainDb) * 2) / 2;
        Raise(nameof(Gain));
        Raise(nameof(GainText));
    }
}

public sealed class EqPresetViewModel : ObservableObject
{
    private bool _active;

    public EqPresetViewModel(string name, int category) { Name = name; Category = category; }

    public string Name { get; }
    public int Category { get; }
    public bool IsActive { get => _active; set => Set(ref _active, value); }
}

public sealed class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly Dispatcher _ui;
    private readonly TuneFlexSession _session = new();
    private TuneFlexController? _controller;
    private CancellationTokenSource? _levelDebounce;
    private bool _suppress;
    private CancellationTokenSource? _eqDebounce;
    private bool _eqPending;
    private int? _eqCategory;
    private string _eqSummary = "";

    private string _status = "Starting...";
    private SessionPhase _phase = SessionPhase.Disconnected;
    private NoiseMode? _noise;
    private SpatialMode? _spatial;
    private SmartAvMode? _smartAv;
    private bool _safeSound;
    private bool _startWithWindows;
    private double _ancLevel = 4;
    private string _lastError = "";
    private string _deviceName = "JBL Tune Flex 2";

    public MainViewModel(Dispatcher ui)
    {
        _ui = ui;
        AppSettings.Load();
        _startWithWindows = AppSettings.IsStartWithWindowsEnabled();
        Left = new BatteryViewModel("Left");
        Right = new BatteryViewModel("Right");
        Case = new BatteryViewModel("Case");

        EqBands = EqPresets.BandFrequencies.Select(f => new EqBandViewModel(f, OnEqBandEdited)).ToArray();
        EqPresetItems = EqPresets.All.Select(p => new EqPresetViewModel(p.Name, p.Category))
            .Append(new EqPresetViewModel("Custom", EqPresets.Custom)).ToArray();
        SetEqPresetCommand = new RelayCommand(p =>
        {
            int cat = int.Parse(p?.ToString() ?? "0");
            return cat == EqPresets.Custom
                ? Run(c => c.SetCustomEqAsync(EqBands.Select(b => (float)b.Gain).ToArray()), () => ShowEqCategory(cat))
                : Run(c => c.SetEqPresetAsync(EqPresets.ByCategory(cat)!), () => { ShowEqCategory(cat); ShowEqGains(EqPresets.ByCategory(cat)!.Gains); });
        }, () => IsConnected);
        ResetEqCommand = new RelayCommand(_ => { SetEqPresetCommand.Execute(EqPresets.All[0].Category.ToString()); return Task.CompletedTask; }, () => IsConnected);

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
    public ICommand SetEqPresetCommand { get; }
    public ICommand ResetEqCommand { get; }
    public EqBandViewModel[] EqBands { get; }
    public EqPresetViewModel[] EqPresetItems { get; }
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

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (!Set(ref _startWithWindows, value)) return;
            try
            {
                AppSettings.SetStartWithWindows(value);
                LastError = "";
            }
            catch (Exception ex)
            {
                _startWithWindows = !value;
                Raise(nameof(StartWithWindows));
                LastError = $"Could not update Start with Windows: {ex.Message}";
            }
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

    public string EqSummary { get => _eqSummary; private set => Set(ref _eqSummary, value); }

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

    private void OnEqBandEdited()
    {
        if (_suppress) return;
        _eqPending = true;
        ShowEqCategory(EqPresets.Custom);
        _eqDebounce?.Cancel();
        var cts = _eqDebounce = new CancellationTokenSource();
        _ = SendEqAfterDelay(cts.Token);
    }

    private async Task SendEqAfterDelay(CancellationToken ct)
    {
        try
        {
            await Task.Delay(450, ct);
            var gains = EqBands.Select(b => (float)b.Gain).ToArray();
            await Run(c => c.SetCustomEqAsync(gains));
        }
        catch (OperationCanceledException) { return; }
        _eqPending = false;
    }

    private void ShowEqCategory(int? category)
    {
        _eqCategory = category;
        foreach (var p in EqPresetItems) p.IsActive = category == p.Category;
        EqSummary = category switch
        {
            null => "Equalizer not reported yet",
            EqPresets.Custom => "Custom curve",
            { } c when EqPresets.ByCategory(c) is { } preset => preset.Name + " preset",
            { } c => $"Preset {c}",
        };
    }

    private void ShowEqGains(IReadOnlyList<float> gains)
    {
        for (int i = 0; i < EqBands.Length && i < gains.Count; i++) EqBands[i].SetSilently(gains[i]);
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
        foreach (var cmd in new[] { SetNoiseCommand, SetAncLevelCommand, SetSpatialCommand, SetSmartAvCommand, FindCommand, RefreshCommand, SetEqPresetCommand, ResetEqCommand })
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
            if (s.Eq is { } eq && !_eqPending)
            {
                ShowEqCategory(eq.Category);
                ShowEqGains(eq.Gains());
            }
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
