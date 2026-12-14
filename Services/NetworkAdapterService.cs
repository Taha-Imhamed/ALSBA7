using System.Diagnostics;

namespace NetStealth.Services;

public sealed class NetworkAdapterService
{
    private const int TimeoutMs = 90_000;

    // Hidden adapters (WAN Miniport, Wi-Fi Direct virtual, Teredo, kernel debug...) are Windows
    // pseudo-devices. They cannot be disabled reliably and carry no traffic on their own, so only
    // adapters visible in Network Connections are enumerated here.
    public List<Guid> GetEnabledAdapterGuids()
    {
        const string script = "$ErrorActionPreference='Stop'; Get-NetAdapter | Where-Object { $_.Status -ne 'Disabled' -and $_.Status -ne 'Not Present' -and $_.InterfaceDescription -notmatch 'loopback' } | ForEach-Object { [string]$_.InterfaceGuid }";
        var (exitCode, stdout, stderr) = RunPowerShell(script);
        if (exitCode != 0) throw new InvalidOperationException("Could not list network adapters. " + stderr.Trim());
        var result = new List<Guid>();
        foreach (var line in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Guid.TryParse(line, out var id) && !result.Contains(id)) result.Add(id);
        return result;
    }

    /// <summary>
    /// Disables the given adapters. Missing, hidden and already-disabled adapters are skipped.
    /// Returns a description of adapters that could not be disabled, or null if all succeeded.
    /// </summary>
    public string? Disable(IEnumerable<Guid> interfaceGuids)
    {
        var ids = interfaceGuids.Distinct().ToArray();
        if (ids.Length == 0) return null;
        var script = "$ids=@(" + ToPsArray(ids) + "); $fail=@(); $all=@(Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue); " +
                     "foreach($s in $ids){ $a=$all | Where-Object { ([string]$_.InterfaceGuid).Trim('{','}') -ieq $s } | Select-Object -First 1; " +
                     "if($null -eq $a -or $a.Hidden -or $a.Status -eq 'Disabled' -or $a.Status -eq 'Not Present'){ continue }; " +
                     "try { Disable-NetAdapter -Name $a.Name -Confirm:$false -ErrorAction Stop } catch { $fail += ($a.Name + ': ' + $_.Exception.Message) } }; " +
                     "if($fail.Count -gt 0){ [Console]::Error.WriteLine($fail -join '; '); exit 2 }";
        var (exitCode, _, stderr) = RunPowerShell(script);
        return exitCode == 0 ? null : (stderr.Trim().Length > 0 ? stderr.Trim() : "Some adapters could not be disabled.");
    }

    /// <summary>Re-enables the given adapters if they are currently disabled. Throws if any fail.</summary>
    public void Restore(IEnumerable<Guid> interfaceGuids)
    {
        var ids = interfaceGuids.Distinct().ToArray();
        if (ids.Length == 0) return;
        var script = "$ids=@(" + ToPsArray(ids) + "); $fail=@(); $all=@(Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue); " +
                     "foreach($s in $ids){ $a=$all | Where-Object { ([string]$_.InterfaceGuid).Trim('{','}') -ieq $s } | Select-Object -First 1; " +
                     "if($null -eq $a -or $a.Status -ne 'Disabled'){ continue }; " +
                     "try { Enable-NetAdapter -Name $a.Name -IncludeHidden -Confirm:$false -ErrorAction Stop } catch { $fail += ($a.Name + ': ' + $_.Exception.Message) } }; " +
                     "if($fail.Count -gt 0){ [Console]::Error.WriteLine($fail -join '; '); exit 2 }";
        var (exitCode, _, stderr) = RunPowerShell(script);
        if (exitCode != 0) throw new InvalidOperationException("Some network adapters could not be re-enabled. " + stderr.Trim());
    }

    /// <summary>
    /// Windows only re-evaluates "Internet / No internet" when a network changes, so restart the
    /// connected physical adapters. Connections drop for a few seconds. Best effort: never throws
    /// for an adapter that refuses to restart.
    /// </summary>
    public void RefreshConnectivityStatus()
    {
        const string script = "Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' } | ForEach-Object { try { Restart-NetAdapter -Name $_.Name -Confirm:$false -ErrorAction Stop } catch { } }";
        RunPowerShell(script);
    }

    private static string ToPsArray(IEnumerable<Guid> ids) => string.Join(",", ids.Select(id => "'" + id.ToString("D") + "'"));

    private static (int ExitCode, string Stdout, string Stderr) RunPowerShell(string script)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(script);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start Windows PowerShell.");
        // Read both pipes concurrently so a full stderr buffer can never deadlock the child.
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeoutMs))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("Network adapter operation timed out.");
        }
        process.WaitForExit();
        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }
}
