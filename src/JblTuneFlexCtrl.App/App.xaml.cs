using System;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Data;

namespace JblTuneFlexCtrl.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private MainViewModel? _viewModel;
    private TrayService? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(true, "JblTuneFlexCtrl.SingleInstance", out bool isNew);
        if (!isNew)
        {
            MessageBox.Show("JBL Tune Flex Control is already running (check the system tray).", "JBL Tune Flex Control");
            Shutdown();
            return;
        }

        _viewModel = new MainViewModel(Dispatcher);
        var window = new MainWindow(_viewModel);
        _tray = new TrayService(_viewModel, window, ExitApp);
        window.Tray = _tray;
        MainWindow = window;

        // Autostart (and --minimized) keeps the window in the tray until the user opens it.
        bool startMinimized = Array.Exists(e.Args, a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized) window.Show();

        _viewModel.Start();
    }

    private async void ExitApp()
    {
        _tray?.Dispose();
        if (_viewModel is not null) await _viewModel.DisposeAsync();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}

public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not null && string.Equals(value.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
