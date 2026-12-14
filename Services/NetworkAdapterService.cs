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
    /// Asks Windows to re-evaluate "Internet / No internet" without touching the connection:
    /// adapters are never restarted or disabled. It refreshes Group Policy, then nudges with a
    /// throwaway route, then restarts the network status services, checking after each step. Returns true once Windows reports the wanted state, false if it has not
    /// refreshed yet (it will on the next reconnect or reboot).
    /// </summary>
    public bool RefreshConnectivityStatus(bool expectInternet)
    {
        var script =
            "$want=$" + (expectInternet ? "true" : "false") + "; " +
            "function Test-Internet { @(Get-NetConnectionProfile -ErrorAction SilentlyContinue | Where-Object { $_.IPv4Connectivity -eq 'Internet' -or $_.IPv6Connectivity -eq 'Internet' }).Count -gt 0 }; " +
            "function Wait-State($sec){ for($i=0;$i -lt $sec;$i++){ if((Test-Internet) -eq $want){ return $true }; Start-Sleep -Seconds 1 }; return $false }; " +
            "if(Wait-State 2){ 'OK'; exit 0 }; " +
            // Windows re-reads the connectivity-indicator settings when Group Policy is refreshed.
            // This is the trigger that was observed to work; the later steps are fallbacks.
            "try { & gpupdate.exe /target:computer /force /wait:0 2>&1 | Out-Null } catch { }; " +
            "if(Wait-State 15){ 'OK'; exit 0 }; " +
            // 192.0.2.0/24 is reserved for documentation, so this route never carries real traffic.
            "$gw=Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Sort-Object RouteMetric | Select-Object -First 1; " +
            "if($gw){ try { New-NetRoute -DestinationPrefix '192.0.2.123/32' -InterfaceIndex $gw.InterfaceIndex -NextHop $gw.NextHop -PolicyStore ActiveStore -ErrorAction Stop | Out-Null; Start-Sleep -Milliseconds 500 } catch { }; " +
            "Remove-NetRoute -DestinationPrefix '192.0.2.123/32' -InterfaceIndex $gw.InterfaceIndex -Confirm:$false -ErrorAction SilentlyContinue }; " +
            "if(Wait-State 5){ 'OK'; exit 0 }; " +
            "foreach($s in 'NlaSvc','netprofm'){ $svc=Get-Service -Name $s -ErrorAction SilentlyContinue; if($svc -and $svc.Status -eq 'Running'){ try { Restart-Service -Name $s -Force -ErrorAction Stop } catch { } } }; " +
            "if(Wait-State 10){ 'OK'; exit 0 }; 'PENDING'";
        var (_, stdout, _) = RunPowerShell(script);
        return stdout.Contains("OK", StringComparison.Ordinal);
    }

    public enum ReconnectResult { Ok, StatusPending, NoAdapter, LinkNotRestored }

    /// <summary>
    /// Drops and re-establishes the current connection so Windows re-evaluates its network status
    /// straight away. Wi-Fi is disconnected and reconnected to the same saved profile (explicitly,
    /// because networks without auto-connect would otherwise stay down); wired adapters are
    /// restarted. The connection is down for a few seconds.
    /// </summary>
    public ReconnectResult Reconnect(bool expectInternet)
    {
        var script =
            "$want=$" + (expectInternet ? "true" : "false") + "; " +
            "$up=@(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' }); " +
            "if($up.Count -eq 0){ 'NOADAPTER'; exit 0 }; " +
            "$wlan=@(netsh wlan show interfaces 2>$null); " +
            "foreach($a in $up){ " +
            "  $isWifi=($a.NdisPhysicalMedium -eq 9 -or [string]$a.PhysicalMediaType -match '802\\.11'); $p=$null; " +
            "  if($isWifi){ $cur=$null; foreach($line in $wlan){ if($line -match '^\\s*Name\\s*:\\s*(.+?)\\s*$'){ $cur=$Matches[1] } elseif($cur -eq $a.Name -and $line -match '^\\s*Profile\\s*:\\s*(.+?)\\s*$'){ $p=$Matches[1]; break } }; " +
            "    if(-not $p){ $p=(Get-NetConnectionProfile -InterfaceIndex $a.ifIndex -ErrorAction SilentlyContinue | Select-Object -First 1).Name } }; " +
            "  if($isWifi -and $p){ netsh wlan disconnect ('interface=' + $a.Name) | Out-Null; Start-Sleep -Seconds 2; netsh wlan connect ('name=' + $p) ('interface=' + $a.Name) | Out-Null } " +
            "  else { try { Restart-NetAdapter -Name $a.Name -Confirm:$false -ErrorAction Stop } catch { } } }; " +
            // Wait until every adapter is up again and has an IPv4 address.
            "$linked=$false; for($i=0;$i -lt 30;$i++){ Start-Sleep -Seconds 1; $ok=$true; " +
            "  foreach($a in $up){ $n=Get-NetAdapter -Name $a.Name -ErrorAction SilentlyContinue; " +
            "    if(-not $n -or $n.Status -ne 'Up' -or -not (Get-NetIPAddress -InterfaceIndex $n.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -notlike '169.254.*' })){ $ok=$false } }; " +
            "  if($ok){ $linked=$true; break } }; " +
            "if(-not $linked){ 'NOLINK'; exit 0 }; " +
            "for($i=0;$i -lt 15;$i++){ $has=@(Get-NetConnectionProfile -ErrorAction SilentlyContinue | Where-Object { $_.IPv4Connectivity -eq 'Internet' -or $_.IPv6Connectivity -eq 'Internet' }).Count -gt 0; if($has -eq $want){ 'OK'; exit 0 }; Start-Sleep -Seconds 1 }; " +
            "'PENDING'";
        var (_, stdout, stderr) = RunPowerShell(script);
        if (stdout.Contains("NOADAPTER", StringComparison.Ordinal)) return ReconnectResult.NoAdapter;
        if (stdout.Contains("NOLINK", StringComparison.Ordinal)) return ReconnectResult.LinkNotRestored;
        if (stdout.Contains("OK", StringComparison.Ordinal)) return ReconnectResult.Ok;
        if (stdout.Contains("PENDING", StringComparison.Ordinal)) return ReconnectResult.StatusPending;
        throw new InvalidOperationException("Reconnect failed. " + stderr.Trim());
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
