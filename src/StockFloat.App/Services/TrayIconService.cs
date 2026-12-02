using System.Windows;
using StockFloat.App.Localization;
using StockFloat.App.ViewModels;
using StockFloat.Domain.Enums;
using Forms = System.Windows.Forms;

namespace StockFloat.App.Services;

/// <summary>System tray icon and menu (FR-006, research R9). Uses WinForms NotifyIcon; no third-party package.</summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _showHide;
    private readonly Forms.ToolStripMenuItem _alwaysOnTop;
    private readonly Forms.ToolStripMenuItem _mode;
    private readonly MainViewModel _vm;
    private readonly IWindowService _windows;
    private readonly System.Drawing.Icon _appIcon;

    public TrayIconService(MainViewModel vm, IWindowService windows)
    {
        _vm = vm;
        _windows = windows;

        var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Resources/stockfloat.ico")).Stream;
        _appIcon = new System.Drawing.Icon(stream);

        _showHide = new Forms.ToolStripMenuItem(string.Empty, null, (_, _) => ToggleMain());
        _alwaysOnTop = new Forms.ToolStripMenuItem(string.Empty, null, (_, _) => _vm.ToggleAlwaysOnTopCommand.Execute(null));
        _mode = new Forms.ToolStripMenuItem(string.Empty, null, (_, _) => _vm.ToggleModeCommand.Execute(null));
        var settings = new Forms.ToolStripMenuItem(string.Empty, null, (_, _) => _windows.OpenSettings());
        var exit = new Forms.ToolStripMenuItem(string.Empty, null, (_, _) => _ = _windows.ExitAsync());
        var menu = new Forms.ContextMenuStrip();
        menu.Items.AddRange([_showHide, _alwaysOnTop, _mode, settings, new Forms.ToolStripSeparator(), exit]);
        menu.Opening += (_, _) =>
        {
            var l = Localizer.Current;
            _showHide.Text = l.Get("Tray.ShowHide");
            _alwaysOnTop.Text = l.Get("Tray.AlwaysOnTop");
            _mode.Text = l.Get("Tray.Expanded");
            settings.Text = l.Get("Tray.Settings");
            exit.Text = l.Get("Tray.Exit");
            _alwaysOnTop.Checked = _vm.AlwaysOnTop;
            _mode.Checked = _vm.DisplayMode == DisplayMode.Expanded;
        };

        _icon = new Forms.NotifyIcon
        {
            Icon = _appIcon,
            Text = "StockFloat",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.BalloonTipClicked += (_, _) => _windows.ShowMain();
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                ToggleMain();
            }
        };
    }

    public Func<bool>? IsMainVisible { get; set; }

    /// <summary>Shows a Windows notification (toast) from the tray icon.</summary>
    public void Notify(string title, string text) =>
        _icon.ShowBalloonTip(10_000, title, text, Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        _appIcon.Dispose();
    }

    private void ToggleMain()
    {
        if (IsMainVisible?.Invoke() == true)
        {
            _windows.HideMain();
        }
        else
        {
            _windows.ShowMain();
        }
    }
}
