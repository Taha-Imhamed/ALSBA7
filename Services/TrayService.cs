using System.Windows;
using Forms = System.Windows.Forms;

namespace NetStealth.Services;

public sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly MainWindow _window;

    public TrayService(MainWindow window)
    {
        _window = window;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Toggle hidden network status", null, (_, _) => _window.Dispatcher.InvokeAsync(() => _window.ToggleNetworkFromTray()));
        menu.Items.Add("Get everything back to normal", null, (_, _) => _window.Dispatcher.InvokeAsync(() => _window.EmergencyResetFromTray()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Open NetStealth", null, (_, _) => _window.Dispatcher.Invoke(() => { _window.Show(); _window.WindowState = WindowState.Normal; _window.Activate(); }));
        menu.Items.Add("Quit", null, (_, _) => _window.Dispatcher.InvokeAsync(() => _window.QuitApplication()));
        _icon = new Forms.NotifyIcon { Text = "NetStealth", Icon = System.Drawing.SystemIcons.Shield, ContextMenuStrip = menu, Visible = true };
        _icon.DoubleClick += (_, _) => _window.Dispatcher.Invoke(() => { _window.Show(); _window.WindowState = WindowState.Normal; _window.Activate(); });
    }

    public void Dispose() { _icon.Visible = false; _icon.Dispose(); }
}
