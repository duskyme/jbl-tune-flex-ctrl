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
        _menu.Renderer = new DarkMenuRenderer();
        _menu.ShowImageMargin = false;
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

    /// <summary>One-shot balloon when the window is closed to the tray for the first time.</summary>
    public void NotifyHiddenToTray()
    {
        if (AppSettings.CloseToTrayHintShown) return;
        AppSettings.CloseToTrayHintShown = true;
        AppSettings.Save();
        try
        {
            _icon.BalloonTipTitle = "JBL Tune Flex Control";
            _icon.BalloonTipText = "Still running in the system tray. Right-click the icon and choose Exit to quit.";
            _icon.BalloonTipIcon = ToolTipIcon.Info;
            _icon.ShowBalloonTip(4000);
        }
        catch { /* older shells may ignore balloon tips */ }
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
        if (percent is null)
        {
            _icon.Icon = AppIcon;
            return;
        }

        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            bool low = percent < 20;
            var bg = low ? Color.FromArgb(255, 176, 32) : Color.FromArgb(255, 51, 0);
            using var brush = new SolidBrush(bg);
            using var path = RoundedRect(new Rectangle(0, 0, 32, 32), 7);
            g.FillPath(brush, path);
            var text = percent >= 100 ? "99" : percent.ToString()!;
            using var font = new Font("Segoe UI", text.Length > 1 ? 15f : 18f, FontStyle.Bold, GraphicsUnit.Pixel);
            var size = g.MeasureString(text, font);
            g.DrawString(text, font, low ? Brushes.Black : Brushes.White, (32 - size.Width) / 2, (32 - size.Height) / 2);
        }

        var hIcon = bmp.GetHicon();
        var newIcon = (Icon)Icon.FromHandle(hIcon).Clone();
        DestroyIcon(hIcon);
        _icon.Icon = newIcon;
        _currentIcon?.Dispose();
        _currentIcon = newIcon;
    }

    private static Icon? _appIcon;

    internal static Icon AppIcon
    {
        get
        {
            if (_appIcon is not null) return _appIcon;
            var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/jbl.ico"));
            using var stream = info.Stream;
            return _appIcon = new Icon(stream, new Size(32, 32));
        }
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

internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColors()) { }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Color.FromArgb(0xEC, 0xEE, 0xF1) : Color.FromArgb(0x6B, 0x72, 0x80);
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = new Rectangle(e.ImageRectangle.X + 2, e.ImageRectangle.Y + 2, e.ImageRectangle.Width - 4, e.ImageRectangle.Height - 4);
        using var b = new SolidBrush(Color.FromArgb(255, 51, 0));
        e.Graphics.FillEllipse(b, new Rectangle(r.X + r.Width / 2 - 3, r.Y + r.Height / 2 - 3, 6, 6));
    }

    private sealed class DarkColors : ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(0x17, 0x19, 0x1E);
        private static readonly Color Hover = Color.FromArgb(0x2C, 0x31, 0x3B);
        private static readonly Color Border = Color.FromArgb(0x29, 0x2D, 0x36);

        public override Color ToolStripDropDownBackground => Bg;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Border;
    }
}