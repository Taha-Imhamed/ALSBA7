using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using NetStealth.Models;

namespace NetStealth.Services;

public sealed class NetworkMaskService
{
    private const string StartMarker = "# BEGIN NETSTEALTH NCSI";
    private const string EndMarker = "# END NETSTEALTH NCSI";
    private const string RegistryPath = @"SYSTEM\CurrentControlSet\Services\NlaSvc\Parameters\Internet";
    private static string HostsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
    private static string BackupPath => HostsPath + ".netstealth.bak";

    private const string PolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\NetworkConnectivityStatusIndicator";

    // Windows decides "Internet" vs "No internet" with active probes (a web/DNS test) and passive
    // polling (watching real traffic). With both off it reports no internet while traffic still flows.
    private static readonly (string Id, string KeyPath, string ValueName, int HiddenValue)[] IndicatorValues =
    [
        ("EnableActiveProbing", RegistryPath, "EnableActiveProbing", 0),
        ("NoActiveProbe", PolicyPath, "NoActiveProbe", 1),
        ("DisablePassivePolling", PolicyPath, "DisablePassivePolling", 1)
    ];

    /// <summary>Reads the current indicator settings. A null entry means the value does not exist.</summary>
    public Dictionary<string, int?> CaptureIndicatorValues()
    {
        var result = new Dictionary<string, int?>();
        foreach (var (id, keyPath, valueName, _) in IndicatorValues)
        {
            using var key = Registry.LocalMachine.OpenSubKey(keyPath, writable: false);
            var raw = key?.GetValue(valueName);
            result[id] = raw is null ? null : Convert.ToInt32(raw);
        }
        return result;
    }

    /// <summary>Makes Windows report "No internet" without touching real connectivity.</summary>
    public void HideIndicator()
    {
        foreach (var (_, keyPath, valueName, hiddenValue) in IndicatorValues)
        {
            using var key = Registry.LocalMachine.CreateSubKey(keyPath, writable: true);
            key.SetValue(valueName, hiddenValue, RegistryValueKind.DWord);
        }
    }

    /// <summary>Puts back the values returned earlier by <see cref="CaptureIndicatorValues"/>.</summary>
    public void RestoreIndicator(IReadOnlyDictionary<string, int?> originals)
    {
        foreach (var (id, keyPath, valueName, _) in IndicatorValues)
        {
            if (!originals.TryGetValue(id, out var original)) continue;
            using var key = Registry.LocalMachine.CreateSubKey(keyPath, writable: true);
            if (original is int value) key.SetValue(valueName, value, RegistryValueKind.DWord);
            else key.DeleteValue(valueName, throwOnMissingValue: false);
        }
    }

    public RegistrySnapshot Enable()
    {
        if (!File.Exists(HostsPath)) throw new FileNotFoundException("Windows hosts file was not found.", HostsPath);
        if (!File.Exists(BackupPath)) File.Copy(HostsPath, BackupPath);
        var content = File.ReadAllText(HostsPath);
        if (!content.Contains(StartMarker, StringComparison.Ordinal))
        {
            var block = string.Join(Environment.NewLine,
                StartMarker,
                "127.0.0.1 www.msftconnecttest.com",
                "127.0.0.1 www.msftncsi.com",
                "127.0.0.1 dns.msftncsi.com",
                EndMarker);
            File.WriteAllText(HostsPath, content.TrimEnd() + Environment.NewLine + block + Environment.NewLine);
        }
        var snapshot = CaptureRegistry();
        using (var key = Registry.LocalMachine.OpenSubKey(RegistryPath, writable: true) ?? Registry.LocalMachine.CreateSubKey(RegistryPath, writable: true))
            key.SetValue("EnableActiveProbing", 0, RegistryValueKind.DWord);
        FlushDns();
        return snapshot;
    }

    public void Disable(RegistrySnapshot? snapshot)
    {
        var changed = false;
        if (File.Exists(BackupPath))
        {
            File.Copy(BackupPath, HostsPath, overwrite: true);
            File.Delete(BackupPath);
            changed = true;
        }
        else if (File.Exists(HostsPath))
        {
            var lines = File.ReadAllLines(HostsPath).ToList();
            var start = lines.FindIndex(l => l.Trim() == StartMarker);
            if (start >= 0)
            {
                var end = lines.FindIndex(start + 1, l => l.Trim() == EndMarker);
                if (end >= start) lines.RemoveRange(start, end - start + 1);
                else lines.RemoveAt(start);
                File.WriteAllText(HostsPath, string.Join(Environment.NewLine, lines).TrimEnd() + Environment.NewLine);
                changed = true;
            }
        }
        if (snapshot is { Captured: true })
        {
            using var key = Registry.LocalMachine.OpenSubKey(RegistryPath, writable: true) ?? Registry.LocalMachine.CreateSubKey(RegistryPath, writable: true);
            if (snapshot.ValueExisted) key.SetValue("EnableActiveProbing", snapshot.Value, RegistryValueKind.DWord);
            else key.DeleteValue("EnableActiveProbing", throwOnMissingValue: false);
            changed = true;
        }
        if (changed) FlushDns();
    }

    private static RegistrySnapshot CaptureRegistry()
    {
        using var key = Registry.LocalMachine.OpenSubKey(RegistryPath, writable: false);
        var raw = key?.GetValue("EnableActiveProbing", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return new RegistrySnapshot { Captured = true, ValueExisted = raw is not null, Value = raw is null ? 1 : Convert.ToInt32(raw) };
    }

    private static void FlushDns()
    {
        var psi = new ProcessStartInfo("ipconfig.exe", "/flushdns") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start ipconfig.exe.");
        // Best effort: a failed or slow flush must not abort restoring the network.
        if (!p.WaitForExit(10000)) { try { p.Kill(); } catch { } }
    }
}
