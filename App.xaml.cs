using System.Windows;
using NetStealth.Services;

namespace NetStealth;

public partial class App : System.Windows.Application
{
    public TrayService? Tray { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        Tray = new TrayService(window);
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Tray?.Dispose();
        base.OnExit(e);
    }
}
