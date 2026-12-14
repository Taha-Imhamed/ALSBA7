using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Microsoft.Win32;
using NetStealth.Models;
using NetStealth.Services;
using MessageBox = System.Windows.MessageBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace NetStealth;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly SettingsStore _store = new();
    private readonly NetworkMaskService _network = new();
    private readonly FirewallManager _firewall = new();
    private readonly NetworkAdapterService _adapters = new();
    private readonly AppDiscovery _discovery = new();
    private readonly AllowlistProxy _proxy = new();
    private AppSettings _settings;
    private bool _closingToTray;
    private bool _isBusy;
    private bool _networkBusy;
    private string _statusText = "Normal";
    private string _networkStateText = "OFF";

    public ObservableCollection<AppEntry> Apps { get; } = [];
    public ObservableCollection<AppEntry> FilteredApps { get; } = [];
    public ObservableCollection<string> AllowedDomains { get; } = [];
    public bool HideNetworkEnabled => _settings.HideNetworkEnabled;
    public string StatusText { get => _statusText; private set { _statusText = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusDot)); } }
    public string NetworkStateText { get => _networkStateText; private set { _networkStateText = value; OnPropertyChanged(); } }
    public System.Windows.Media.Brush StatusDot => new System.Windows.Media.SolidColorBrush(_settings.HideNetworkEnabled ? System.Windows.Media.Color.FromRgb(53, 201, 138) : System.Windows.Media.Color.FromRgb(145, 160, 184));

    public MainWindow()
    {
        InitializeComponent();
        _settings = _store.Load();
        DataContext = this;
        foreach (var domain in _settings.AllowedDomains.Distinct(StringComparer.OrdinalIgnoreCase)) AllowedDomains.Add(domain);
        NetworkStateText = _settings.HideNetworkEnabled ? "HIDDEN" : "VISIBLE";
        StatusText = _settings.HideNetworkEnabled ? "Network status hidden" : "Online";
        if (_settings.HideNetworkEnabled) Loaded += async (_, _) => await ReassertHiddenStatusAsync();
        RefreshApps_Click(this, new RoutedEventArgs());
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private async void RefreshApps_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        _isBusy = true;
        try
        {
            var discovered = await _discovery.ScanAsync(_settings.BlockedAppPaths);
            Apps.Clear();
            foreach (var app in discovered) Apps.Add(app);
            ApplyFilter();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "App scan", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { _isBusy = false; }
    }

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => ApplyFilter();
    private void ApplyFilter()
    {
        if (FilteredApps is null || SearchBox is null) return;
        var q = SearchBox.Text.Trim();
        FilteredApps.Clear();
        foreach (var app in Apps.Where(a => q.Length == 0 || a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || a.ExecutablePath.Contains(q, StringComparison.OrdinalIgnoreCase))) FilteredApps.Add(app);
    }

    private async void NetworkToggle_Click(object sender, RoutedEventArgs e) => await SetNetworkMaskAsync(!HideNetworkEnabled);

    // The switch only changes what Windows reports (taskbar icon / "No internet"). Real traffic keeps
    // flowing; per-app firewall rules are what actually cut an app off.
    // Registry and adapter work is slow, so it runs off the UI thread. _settings stays on the UI thread.
    private async Task SetNetworkMaskAsync(bool enabled)
    {
        if (_networkBusy) { NetworkToggle.IsChecked = HideNetworkEnabled; return; }
        _networkBusy = true;
        NetworkToggle.IsEnabled = false;
        NetworkStateText = "WORKING…";
        StatusText = enabled ? "Hiding network status…" : "Restoring network status…";
        string? warning = null;
        var offerReconnect = false;
        try
        {
            if (enabled)
            {
                // Capture the originals once and persist them before changing anything, so a crash
                // mid-switch can still be undone on next launch.
                if (!_settings.IndicatorSnapshotCaptured)
                {
                    _settings.IndicatorOriginalValues = await Task.Run(_network.CaptureIndicatorValues);
                    _settings.IndicatorSnapshotCaptured = true;
                }
                _settings.HideNetworkEnabled = true;
                _store.Save(_settings);
                try
                {
                    await Task.Run(_network.HideIndicator);
                }
                catch
                {
                    var originals = _settings.IndicatorOriginalValues;
                    await Task.Run(() => { try { _network.RestoreIndicator(originals); } catch { } });
                    _settings.HideNetworkEnabled = false;
                    _settings.IndicatorSnapshotCaptured = false;
                    _settings.IndicatorOriginalValues = [];
                    _store.Save(_settings);
                    throw;
                }
                // The refresh never touches the connection. If Windows has not updated its icon
                // yet, the setting still applies at the next reconnect or reboot.
                var refreshed = false;
                try { refreshed = await Task.Run(() => _adapters.RefreshConnectivityStatus(expectInternet: false)); } catch { }
                offerReconnect = !refreshed;
            }
            else
            {
                var (adaptersRestored, errors) = await UndoNetworkChangesAsync();
                _settings.HideNetworkEnabled = false;
                _settings.RegistrySnapshotCaptured = false;
                _settings.IndicatorSnapshotCaptured = false;
                _settings.IndicatorOriginalValues = [];
                // Keep the list if re-enabling failed so "Get everything back to normal" can retry.
                if (adaptersRestored) _settings.OriginalAdapterGuids.Clear();
                if (errors.Count > 0) warning = "Network status was restored, but with issues:\n\n" + string.Join("\n", errors);
            }
            _store.Save(_settings);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Network status", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _networkBusy = false;
            NetworkToggle.IsEnabled = true;
            UpdateNetworkUi();
        }
        if (warning is not null) MessageBox.Show(this, warning, "Network status", MessageBoxButton.OK, MessageBoxImage.Warning);
        else if (offerReconnect)
        {
            var answer = MessageBox.Show(this,
                "The setting is applied and your connection was not touched, but Windows has not refreshed its network icon yet.\n\nReconnect to the network now so the icon updates? The connection drops for a few seconds.\n\nChoose No to keep the connection as it is; you can use the Reconnect button later.",
                "Network status", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes) await ReconnectAsync();
        }
    }

    private async void Reconnect_Click(object sender, RoutedEventArgs e) => await ReconnectAsync();

    // Drops and re-joins the current network so Windows re-evaluates its status immediately.
    private async Task ReconnectAsync()
    {
        if (_networkBusy) return;
        _networkBusy = true;
        NetworkToggle.IsEnabled = false;
        ReconnectButton.IsEnabled = false;
        NetworkStateText = "WORKING…";
        StatusText = "Reconnecting…";
        var hidden = HideNetworkEnabled;
        string? message = null;
        var icon = MessageBoxImage.Warning;
        try
        {
            var result = await Task.Run(() => _adapters.Reconnect(expectInternet: !hidden));
            message = result switch
            {
                NetworkAdapterService.ReconnectResult.NoAdapter => "No connected Wi-Fi or Ethernet adapter was found, so there was nothing to reconnect.",
                NetworkAdapterService.ReconnectResult.LinkNotRestored => "The network did not come back within 30 seconds. Reconnect from the Windows Wi-Fi menu.",
                NetworkAdapterService.ReconnectResult.StatusPending when hidden => "Reconnected, but Windows still reports internet access. On this Windows version the icon may only change after a restart of the PC.",
                _ => null
            };
        }
        catch (Exception ex) { message = ex.Message; icon = MessageBoxImage.Error; }
        finally
        {
            _networkBusy = false;
            NetworkToggle.IsEnabled = true;
            ReconnectButton.IsEnabled = true;
            UpdateNetworkUi();
        }
        if (message is not null) MessageBox.Show(this, message, "Reconnect", MessageBoxButton.OK, icon);
    }

    // Puts Windows back to its original state. Also undoes the real offline lock (global firewall rules,
    // disabled adapters, hosts edits) that older builds applied. Every step runs even if one fails.
    private Task<(bool AdaptersRestored, List<string> Errors)> UndoNetworkChangesAsync()
    {
        var adapterIds = ParseAdapterGuids(_settings.OriginalAdapterGuids);
        var legacySnapshot = ToSnapshot();
        var indicatorCaptured = _settings.IndicatorSnapshotCaptured;
        var indicatorOriginals = _settings.IndicatorOriginalValues;
        return Task.Run(() =>
        {
            var problems = new List<string>();
            var restored = true;
            try { _firewall.RemoveGlobalOffline(); } catch (Exception ex) { problems.Add(ex.Message); }
            try { _adapters.Restore(adapterIds); } catch (Exception ex) { restored = false; problems.Add(ex.Message); }
            try { _network.Disable(legacySnapshot); } catch (Exception ex) { problems.Add(ex.Message); }
            if (indicatorCaptured)
            {
                try { _network.RestoreIndicator(indicatorOriginals); } catch (Exception ex) { problems.Add(ex.Message); }
                // Best effort: with the checks back on, Windows also corrects the icon by itself.
                try { _adapters.RefreshConnectivityStatus(expectInternet: true); } catch { }
            }
            return (restored, problems);
        });
    }

    private void UpdateNetworkUi()
    {
        NetworkStateText = HideNetworkEnabled ? "HIDDEN" : "VISIBLE";
        StatusText = HideNetworkEnabled ? "Network status hidden" : "Online";
        OnPropertyChanged(nameof(HideNetworkEnabled));
        OnPropertyChanged(nameof(StatusDot));
        // A click sets IsChecked locally and drops the one-way binding, so set it explicitly.
        NetworkToggle.IsChecked = HideNetworkEnabled;
    }

    private static List<Guid> ParseAdapterGuids(IEnumerable<string> values) => values.Select(value => Guid.TryParse(value, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList();

    // Runs at startup when the switch was left on. Config written by an older build means the PC is
    // really offline (firewall + disabled adapters): undo that, then apply the status-only mode.
    private async Task ReassertHiddenStatusAsync()
    {
        if (_networkBusy) return;
        _networkBusy = true;
        NetworkToggle.IsEnabled = false;
        try
        {
            var migrating = !_settings.IndicatorSnapshotCaptured;
            if (migrating)
            {
                var (adaptersRestored, _) = await UndoNetworkChangesAsync();
                _settings.RegistrySnapshotCaptured = false;
                if (adaptersRestored) _settings.OriginalAdapterGuids.Clear();
                _settings.IndicatorOriginalValues = await Task.Run(_network.CaptureIndicatorValues);
                _settings.IndicatorSnapshotCaptured = true;
                _store.Save(_settings);
            }
            await Task.Run(() =>
            {
                _network.HideIndicator();
                if (migrating) { try { _adapters.RefreshConnectivityStatus(expectInternet: false); } catch { } }
            });
        }
        catch (Exception ex)
        {
            StatusText = "Network status — check";
            MessageBox.Show(this, "The hidden network status could not be reapplied. Use Get everything back to normal to recover.\n\n" + ex.Message, "Network status", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _networkBusy = false;
            NetworkToggle.IsEnabled = true;
        }
    }

    private RegistrySnapshot ToSnapshot() => new() { Captured = _settings.RegistrySnapshotCaptured, ValueExisted = _settings.OriginalProbeValueExisted, Value = _settings.OriginalProbeValue };

    private void AppToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle || toggle.DataContext is not AppEntry app) return;
        var shouldBlock = toggle.IsChecked == true;
        try
        {
            if (shouldBlock)
            {
                _firewall.Block(app.ExecutablePath);
                if (!_settings.BlockedAppPaths.Contains(app.ExecutablePath, StringComparer.OrdinalIgnoreCase)) _settings.BlockedAppPaths.Add(app.ExecutablePath);
            }
            else
            {
                _firewall.Allow(app.ExecutablePath);
                _settings.BlockedAppPaths.RemoveAll(p => p.Equals(app.ExecutablePath, StringComparison.OrdinalIgnoreCase));
            }
            app.IsBlocked = shouldBlock;
            _store.Save(_settings);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Firewall rule", MessageBoxButton.OK, MessageBoxImage.Error);
            RefreshApps_Click(this, new RoutedEventArgs());
        }
    }

    private void AddExe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Select an application", Filter = "Applications (*.exe)|*.exe", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        var path = Path.GetFullPath(dialog.FileName);
        if (Apps.Any(a => a.ExecutablePath.Equals(path, StringComparison.OrdinalIgnoreCase))) return;
        Apps.Insert(0, new AppEntry { Name = Path.GetFileNameWithoutExtension(path), FileName = Path.GetFileName(path), ExecutablePath = path });
        ApplyFilter();
    }

    private void AddDomain_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var domain = DomainPolicy.Normalize(DomainBox.Text);
            var additions = DomainPolicy.ExpandPreset(domain);
            foreach (var item in additions)
                if (!AllowedDomains.Contains(item, StringComparer.OrdinalIgnoreCase)) AllowedDomains.Add(item);
            _settings.AllowedDomains = AllowedDomains.ToList();
            _store.Save(_settings);
            DomainBox.Clear();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Domain", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void RemoveDomain_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: string domain }) return;
        AllowedDomains.Remove(domain);
        _settings.AllowedDomains = AllowedDomains.ToList();
        _store.Save(_settings);
    }

    private async void ProxyToggle_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_proxy.IsRunning)
            {
                await _proxy.StopAsync();
                ProxyButton.Content = "Start local proxy · 127.0.0.1:8899";
            }
            else
            {
                await _proxy.StartAsync(() => AllowedDomains.ToArray());
                ProxyButton.Content = "Stop local proxy · running";
            }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Local proxy", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void ProxyLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: AppEntry app }) return;
        if (!_proxy.IsRunning) { MessageBox.Show(this, "Start the local proxy first.", "Local proxy", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        var file = Path.GetFileNameWithoutExtension(app.ExecutablePath).ToLowerInvariant();
        if (file is not ("chrome" or "msedge" or "brave" or "chromium"))
        { MessageBox.Show(this, "The proxy launch shortcut supports Chromium-based Chrome, Edge, Brave, or Chromium only.", "Browser support", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        try
        {
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetStealth", "BrowserProfiles", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(app.ExecutablePath)))[..10]);
            Directory.CreateDirectory(profile);
            var psi = new ProcessStartInfo(app.ExecutablePath) { UseShellExecute = false };
            psi.ArgumentList.Add("--proxy-server=http://127.0.0.1:8899");
            psi.ArgumentList.Add("--proxy-bypass-list=<-loopback>");
            psi.ArgumentList.Add("--user-data-dir=" + profile);
            psi.ArgumentList.Add("--new-window");
            psi.ArgumentList.Add("about:blank");
            Process.Start(psi);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Launch browser", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        ConfirmEmergencyReset();
    }

    private void ConfirmEmergencyReset()
    {
        var result = MessageBox.Show(this,
            "Are you sure you want to get everything back to normal?\n\nYes will show the real network status again, unblock every app blocked by NetStealth, stop the local proxy, and clear NetStealth settings. Changes left by older versions (disabled adapters, a saved hosts file backup) are also undone; a restored hosts backup discards edits made after it. Unrelated firewall rules will not be removed.",
            "Get everything back to normal?", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result == MessageBoxResult.Yes) EmergencyReset();
    }

    public void EmergencyResetFromTray() => Dispatcher.Invoke(ConfirmEmergencyReset);
    private async void EmergencyReset()
    {
        if (_networkBusy) return;
        _networkBusy = true;
        NetworkToggle.IsEnabled = false;
        StatusText = "Restoring…";
        try
        {
            await _proxy.StopAsync();
            var blocked = _settings.BlockedAppPaths.ToList();
            // Run every step even if one fails.
            var (_, errors) = await UndoNetworkChangesAsync();
            try { await Task.Run(() => _firewall.RemoveKnown(blocked)); } catch (Exception ex) { errors.Add(ex.Message); }
            _settings = new AppSettings();
            _store.Delete();
            AllowedDomains.Clear();
            if (ProxyButton is not null) ProxyButton.Content = "Start local proxy · 127.0.0.1:8899";
            await ReloadAfterReset();
            UpdateNetworkUi();
            if (errors.Count > 0)
                MessageBox.Show(this, "Reset finished with issues:\n\n" + string.Join("\n", errors) + "\n\nIf an adapter is still off, enable it in Windows Network Connections (ncpa.cpl).", "Reset", MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                MessageBox.Show(this, "Network status and NetStealth changes were restored. Unrelated firewall rules were not removed.", "Everything back to normal", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show(this, "Reset encountered an issue: " + ex.Message, "Reset", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally
        {
            _networkBusy = false;
            NetworkToggle.IsEnabled = true;
            UpdateNetworkUi();
        }
    }

    private async Task ReloadAfterReset()
    {
        foreach (var app in Apps) app.IsBlocked = false;
        await Task.CompletedTask;
    }

    public void ToggleNetworkFromTray() => _ = SetNetworkMaskAsync(!HideNetworkEnabled);
    public void QuitApplication() { _closingToTray = false; Close(); System.Windows.Application.Current.Shutdown(); }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            _closingToTray = true;
            Hide();
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_closingToTray) { e.Cancel = true; _closingToTray = false; Hide(); return; }
        _ = _proxy.StopAsync();
        System.Windows.Application.Current.Shutdown();
    }
}
