using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using JblTuneFlexCtrl.Core.Model;

namespace JblTuneFlexCtrl.App;

/// <summary>System tray icon: battery tooltip, quick noise-control switching, show/exit.</summary>
public sealed class TrayService : IDisposable
{
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new();
    private readonly ToolStripMenuItem[] _noiseItems;
    private Icon? _currentIcon;

    public TrayService(MainViewModel vm, MainWindow window, Action exit)
    {
        _vm = vm;
        _window = window;

        var open = new ToolStripMenuItem("Open") { Font = new Font(SystemFonts.MenuFont!, FontStyle.Bold) };
        open.Click += (_, _) => ShowWindow();

        _noiseItems = new[]
        {
            NoiseItem("Noise Cancelling", NoiseMode.Anc),
            NoiseItem("Ambient Aware", NoiseMode.AmbientAware),
            NoiseItem("TalkThru", NoiseMode.TalkThru),
            NoiseItem("Off", NoiseMode.Off),
        };

        var reconnect = new ToolStripMenuItem("Reconnect");
        reconnect.Click += (_, _) => vm.ReconnectCommand.Execute(null);
        var quit = new ToolStripMenuItem("Exit");
        quit.Click += (_, _) => { window.AllowClose = true; exit(); };

        _menu.Items.Add(open);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.AddRange(_noiseItems);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(reconnect);
        _menu.Items.Add(quit);
        _menu.Opening += (_, _) => RefreshMenu();

        _icon = new NotifyIcon { ContextMenuStrip = _menu, Visible = true, Text = "JBL Tune Flex 2" };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };

        vm.StateUpdated += Update;
        Update();
    }

    private ToolStripMenuItem NoiseItem(string text, NoiseMode mode)
    {
        var item = new ToolStripMenuItem(text) { Tag = mode };
        item.Click += async (_, _) => await _vm.SetNoiseFromTray(mode);
        return item;
    }

    private void RefreshMenu()
    {
        foreach (var item in _noiseItems)
        {
            item.Enabled = _vm.IsConnected;
            item.Checked = _vm.Noise is { } n && (NoiseMode)item.Tag! == n;
        }
    }

    private void ShowWindow()
    {
        _window.Show();
        if (_window.WindowState == System.Windows.WindowState.Minimized) _window.WindowState = System.Windows.WindowState.Normal;
        _window.Activate();
    }

    private void Update()
    {
        var tip = _vm.TrayTooltip;
        _icon.Text = tip.Length > 63 ? tip[..63] : tip;

        int? lowest = null;
        foreach (var b in new[] { _vm.Left.Percent, _vm.Right.Percent })
            if (b is { } p) lowest = lowest is { } l ? Math.Min(l, p) : p;
        SetIcon(_vm.IsConnected ? lowest : null);
    }

    private void SetIcon(int? percent)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var bg = percent is null ? Color.FromArgb(85, 91, 104) : percent < 20 ? Color.FromArgb(220, 60, 60) : Color.FromArgb(255, 106, 0);
            using var brush = new SolidBrush(bg);
            using var path = RoundedRect(new Rectangle(0, 0, 32, 32), 7);
            g.FillPath(brush, path);
            var text = percent is { } p ? (p >= 100 ? "99" : p.ToString()) : "J";
            using var font = new Font("Segoe UI", text.Length > 1 ? 15f : 18f, FontStyle.Bold, GraphicsUnit.Pixel);
            var size = g.MeasureString(text, font);
            g.DrawString(text, font, Brushes.White, (32 - size.Width) / 2, (32 - size.Height) / 2);
        }

        var hIcon = bmp.GetHicon();
        var newIcon = (Icon)Icon.FromHandle(hIcon).Clone();
        DestroyIcon(hIcon);
        _icon.Icon = newIcon;
        _currentIcon?.Dispose();
        _currentIcon = newIcon;
    }

    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Dispose()
    {
        _vm.StateUpdated -= Update;
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _currentIcon?.Dispose();
    }
}
