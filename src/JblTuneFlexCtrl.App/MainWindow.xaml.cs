using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace JblTuneFlexCtrl.App;

public partial class MainWindow : Window
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmBorderColor = 34;
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;

    public TrayService? Tray { get; set; }
    public bool AllowClose { get; set; }

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        SourceInitialized += (_, _) => ApplyDarkChrome();
    }

    private void ApplyDarkChrome()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int dark = 1;
        DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref dark, sizeof(int));

        // Caption/border/text colors are COLORREF (0x00BBGGRR) and need Windows 11; older builds ignore them.
        int caption = ToColorRef(0x0E, 0x0F, 0x12);
        int border = ToColorRef(0x29, 0x2D, 0x36);
        int text = ToColorRef(0xEC, 0xEE, 0xF1);
        DwmSetWindowAttribute(hwnd, DwmCaptionColor, ref caption, sizeof(int));
        DwmSetWindowAttribute(hwnd, DwmBorderColor, ref border, sizeof(int));
        DwmSetWindowAttribute(hwnd, DwmTextColor, ref text, sizeof(int));
    }

    private static int ToColorRef(byte r, byte g, byte b) => r | (g << 8) | (b << 16);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose && Tray is not null)
        {
            e.Cancel = true;
            Hide();
            Tray.NotifyHiddenToTray();
            return;
        }
        base.OnClosing(e);
    }
}
