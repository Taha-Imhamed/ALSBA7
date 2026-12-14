using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace NetStealth.Services;

public sealed class FirewallManager
{
    private const string Prefix = "NetStealth_Block_";
    private const string OfflineOutboundRule = "NetStealth_Offline_Global_Block_Out";
    private const string OfflineInboundRule = "NetStealth_Offline_Global_Block_In";

    public void EnableGlobalOffline()
    {
        // netsh "add rule" never de-duplicates, so clear any earlier copies first.
        RemoveGlobalOffline();
        RunNetsh(["advfirewall", "firewall", "add", "rule", $"name={OfflineOutboundRule}", "dir=out", "action=block", "protocol=any", "enable=yes", "profile=any"]);
        try { RunNetsh(["advfirewall", "firewall", "add", "rule", $"name={OfflineInboundRule}", "dir=in", "action=block", "protocol=any", "enable=yes", "profile=any"]); }
        catch { try { RemoveGlobalOffline(); } catch { } throw; }
    }

    public void RemoveGlobalOffline()
    {
        RunNetsh(["advfirewall", "firewall", "delete", "rule", $"name={OfflineOutboundRule}"], allowFailure: true);
        RunNetsh(["advfirewall", "firewall", "delete", "rule", $"name={OfflineInboundRule}"], allowFailure: true);
    }

    public void Block(string executablePath)
    {
        if (!File.Exists(executablePath)) throw new FileNotFoundException("The executable no longer exists.", executablePath);
        var stem = RuleStem(executablePath);
        RunNetsh(["advfirewall", "firewall", "add", "rule", $"name={stem}_Outbound", "dir=out", "action=block", $"program={executablePath}", "enable=yes", "profile=any"]);
        try
        {
            RunNetsh(["advfirewall", "firewall", "add", "rule", $"name={stem}_Inbound", "dir=in", "action=block", $"program={executablePath}", "enable=yes", "profile=any"]);
        }
        catch
        {
            try { Remove(executablePath); } catch { }
            throw;
        }
    }

    public void Allow(string executablePath) => Remove(executablePath);

    public void Remove(string executablePath)
    {
        var stem = RuleStem(executablePath);
        RunNetsh(["advfirewall", "firewall", "delete", "rule", $"name={stem}_Outbound"], allowFailure: true);
        RunNetsh(["advfirewall", "firewall", "delete", "rule", $"name={stem}_Inbound"], allowFailure: true);
    }

    public void RemoveKnown(IEnumerable<string> paths)
    {
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            try { Remove(path); } catch { }
    }

    private static string RuleStem(string path)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToLowerInvariant())))[..12];
        var label = Path.GetFileNameWithoutExtension(path);
        var safe = new string(label.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').Take(24).ToArray());
        if (string.IsNullOrWhiteSpace(safe)) safe = "App";
        return Prefix + safe + "_" + hash;
    }

    // allowFailure: "delete rule" exits non-zero when no rule matches, which is not an error for us.
    private static void RunNetsh(IEnumerable<string> args, bool allowFailure = false)
    {
        var psi = new ProcessStartInfo("netsh.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start netsh.exe.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("Windows Firewall operation timed out.");
        }
        process.WaitForExit();
        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();
        if (process.ExitCode != 0 && !allowFailure)
            throw new InvalidOperationException($"Windows Firewall operation failed ({process.ExitCode}): {stderr} {stdout}".Trim());
    }
}
