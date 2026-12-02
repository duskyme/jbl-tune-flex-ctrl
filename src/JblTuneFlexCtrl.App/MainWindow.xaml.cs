using System.ComponentModel;
using System.Windows;

namespace JblTuneFlexCtrl.App;

public partial class MainWindow : Window
{
    public TrayService? Tray { get; set; }
    public bool AllowClose { get; set; }

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose && Tray is not null)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }
}
