<# : batch part: asks for administrator rights, then runs the PowerShell part of this same file
@echo off
setlocal
set "NS_SELF=%~f0"
fltmc >nul 2>&1
if not errorlevel 1 goto admin
echo Requesting administrator rights...
powershell -NoProfile -Command "Start-Process -FilePath $env:ComSpec -ArgumentList ('/c \"\"' + $env:NS_SELF + '\"\"') -Verb RunAs"
exit /b
:admin
powershell -NoProfile -ExecutionPolicy Bypass -Command "Invoke-Expression (Get-Content -Raw -LiteralPath $env:NS_SELF)"
echo.
pause
exit /b
#>

# NetStealth uninstaller.
# Checks whether NetStealth is on this PC, puts the network settings it changed back to normal,
# then deletes the app, its shortcuts and its settings.

$ErrorActionPreference = 'Continue'
$uninstallKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\NetStealth'
$ncsiKey      = 'HKLM:\SYSTEM\CurrentControlSet\Services\NlaSvc\Parameters\Internet'
$policyKey    = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\NetworkConnectivityStatusIndicator'
$hostsPath    = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
$hostsBackup  = $hostsPath + '.netstealth.bak'
$configDir    = Join-Path $env:APPDATA 'NetStealth'
$configFile   = Join-Path $configDir 'config.json'
$localDir     = Join-Path $env:LOCALAPPDATA 'NetStealth'
$startMenuDir = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\NetStealth'
$desktopLink  = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'NetStealth.lnk'

function Write-Step($text) { Write-Host ('  - ' + $text) }

# ---- 1. Look for the app -------------------------------------------------------------------

$installDir = $null
$reg = Get-ItemProperty -Path $uninstallKey -ErrorAction SilentlyContinue
if ($reg -and $reg.InstallLocation) { $installDir = $reg.InstallLocation.Trim('"').TrimEnd('\') }
if (-not $installDir) { $installDir = Join-Path $env:ProgramFiles 'NetStealth' }
$installDirExists = Test-Path -LiteralPath (Join-Path $installDir 'NetStealth.exe')

$rules = @(Get-NetFirewallRule -DisplayName 'NetStealth_*' -ErrorAction SilentlyContinue)

$found = @()
if ($installDirExists)                    { $found += "Program files: $installDir" }
if ($reg)                                 { $found += 'Entry in Windows "Installed apps"' }
if (Test-Path -LiteralPath $desktopLink)  { $found += 'Desktop shortcut' }
if (Test-Path -LiteralPath $startMenuDir) { $found += 'Start Menu shortcuts' }
if (Test-Path -LiteralPath $configDir)    { $found += "Settings: $configDir" }
if (Test-Path -LiteralPath $localDir)     { $found += "Browser profiles: $localDir" }
if ($rules.Count -gt 0)                   { $found += "$($rules.Count) NetStealth firewall rule(s)" }
if (Test-Path -LiteralPath $hostsBackup)  { $found += 'Hosts file backup from an older version' }

Write-Host ''
Write-Host 'NetStealth uninstaller'
Write-Host '----------------------'
if ($found.Count -eq 0) {
    Write-Host 'NetStealth is not installed on this PC. Nothing to remove.'
    return
}
Write-Host 'Found:'
$found | ForEach-Object { Write-Step $_ }
Write-Host ''
$answer = Read-Host 'Remove NetStealth and undo its network changes? (Y/N)'
if ($answer -notmatch '^(y|yes)$') { Write-Host 'Cancelled. Nothing was changed.'; return }
Write-Host ''

# ---- 2. Close the app ----------------------------------------------------------------------

$running = @(Get-Process -Name 'NetStealth' -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    Write-Step 'Closed the running app'
}

# ---- 3. Put network settings back ----------------------------------------------------------

$config = $null
if (Test-Path -LiteralPath $configFile) {
    try { $config = Get-Content -Raw -LiteralPath $configFile | ConvertFrom-Json } catch { }
}

$statusRestored = $false
if ($config -and $config.IndicatorSnapshotCaptured -and $config.IndicatorOriginalValues) {
    # Values saved by the app before it hid the network status. null = the value did not exist.
    $targets = @(
        @{ Id = 'EnableActiveProbing';   Key = $ncsiKey;   Name = 'EnableActiveProbing' },
        @{ Id = 'NoActiveProbe';         Key = $policyKey; Name = 'NoActiveProbe' },
        @{ Id = 'DisablePassivePolling'; Key = $policyKey; Name = 'DisablePassivePolling' }
    )
    foreach ($t in $targets) {
        $prop = $config.IndicatorOriginalValues.PSObject.Properties[$t.Id]
        if ($null -eq $prop) { continue }
        if ($null -eq $prop.Value) { Remove-ItemProperty -Path $t.Key -Name $t.Name -ErrorAction SilentlyContinue }
        else {
            if (-not (Test-Path $t.Key)) { New-Item -Path $t.Key -Force | Out-Null }
            Set-ItemProperty -Path $t.Key -Name $t.Name -Value ([int]$prop.Value) -Type DWord
        }
    }
    $statusRestored = $true
    Write-Step 'Restored the Windows network status settings'
}
if ($config -and $config.RegistrySnapshotCaptured) {
    # Saved by older versions.
    if ($config.OriginalProbeValueExisted) { Set-ItemProperty -Path $ncsiKey -Name 'EnableActiveProbing' -Value ([int]$config.OriginalProbeValue) -Type DWord }
    else { Remove-ItemProperty -Path $ncsiKey -Name 'EnableActiveProbing' -ErrorAction SilentlyContinue }
    $statusRestored = $true
    Write-Step 'Restored the network status setting saved by an older version'
}

if ($rules.Count -gt 0) {
    $rules | Remove-NetFirewallRule -ErrorAction SilentlyContinue
    Write-Step "Removed $($rules.Count) NetStealth firewall rule(s)"
}

if ($config -and $config.OriginalAdapterGuids) {
    # Adapters an older version disabled for its offline mode.
    $all = @(Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue)
    foreach ($id in $config.OriginalAdapterGuids) {
        $adapter = $all | Where-Object { ([string]$_.InterfaceGuid).Trim('{', '}') -ieq ([string]$id).Trim('{', '}') } | Select-Object -First 1
        if ($adapter -and $adapter.Status -eq 'Disabled') {
            try { Enable-NetAdapter -Name $adapter.Name -IncludeHidden -Confirm:$false -ErrorAction Stop; Write-Step "Re-enabled adapter: $($adapter.Name)" }
            catch { Write-Step "Could not re-enable adapter $($adapter.Name). Enable it in Network Connections (ncpa.cpl)." }
        }
    }
}

# Older versions added a marked block to the hosts file. Remove only that block.
if (Test-Path -LiteralPath $hostsPath) {
    $lines = @(Get-Content -LiteralPath $hostsPath)
    $start = -1; $end = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($start -lt 0 -and $lines[$i].Trim() -eq '# BEGIN NETSTEALTH NCSI') { $start = $i }
        elseif ($start -ge 0 -and $lines[$i].Trim() -eq '# END NETSTEALTH NCSI') { $end = $i; break }
    }
    if ($start -ge 0) {
        if ($end -lt $start) { $end = $start }
        $kept = @()
        for ($i = 0; $i -lt $lines.Count; $i++) { if ($i -lt $start -or $i -gt $end) { $kept += $lines[$i] } }
        Set-Content -LiteralPath $hostsPath -Value $kept -Encoding ASCII
        ipconfig /flushdns | Out-Null
        $statusRestored = $true
        Write-Step 'Removed NetStealth entries from the hosts file'
    }
}
if (Test-Path -LiteralPath $hostsBackup) { Remove-Item -LiteralPath $hostsBackup -Force -ErrorAction SilentlyContinue }

if ($statusRestored) {
    # Ask Windows to re-check "Internet / No internet". The connection itself is not touched.
    foreach ($name in 'NlaSvc', 'netprofm') {
        $svc = Get-Service -Name $name -ErrorAction SilentlyContinue
        if ($svc -and $svc.Status -eq 'Running') { try { Restart-Service -Name $name -Force -ErrorAction Stop } catch { } }
    }
    Write-Step 'Asked Windows to re-check the connection (the icon may take a moment to update)'
}

# ---- 4. Delete the app ---------------------------------------------------------------------

if (Test-Path -LiteralPath $desktopLink)  { Remove-Item -LiteralPath $desktopLink -Force -ErrorAction SilentlyContinue; Write-Step 'Removed desktop shortcut' }
if (Test-Path -LiteralPath $startMenuDir) { Remove-Item -LiteralPath $startMenuDir -Recurse -Force -ErrorAction SilentlyContinue; Write-Step 'Removed Start Menu shortcuts' }

if ($installDirExists) {
    # Only delete a folder that is clearly the NetStealth folder, never a drive root or a shared folder.
    $isRoot = ([IO.Path]::GetPathRoot($installDir).TrimEnd('\') -ieq $installDir)
    if (-not $isRoot -and (Split-Path -Leaf $installDir) -ieq 'NetStealth') {
        Remove-Item -LiteralPath $installDir -Recurse -Force -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath $installDir) { Write-Step "Could not fully delete $installDir. Delete it by hand after a restart." }
        else { Write-Step "Deleted $installDir" }
    }
    else {
        # Installed into a custom folder: remove only the files the installer placed there.
        'NetStealth.exe', 'Uninstall.exe', 'README.md', 'D3DCompiler_47_cor3.dll', 'PresentationNative_cor3.dll', 'PenImc_cor3.dll', 'vcruntime140_cor3.dll', 'wpfgfx_cor3.dll' |
            ForEach-Object { Remove-Item -LiteralPath (Join-Path $installDir $_) -Force -ErrorAction SilentlyContinue }
        Write-Step "Deleted NetStealth files from $installDir (folder kept)"
    }
}

if ($reg) { Remove-Item -Path $uninstallKey -Recurse -Force -ErrorAction SilentlyContinue; Write-Step 'Removed entry from "Installed apps"' }
if (Test-Path -LiteralPath $configDir) { Remove-Item -LiteralPath $configDir -Recurse -Force -ErrorAction SilentlyContinue; Write-Step 'Deleted settings' }
if (Test-Path -LiteralPath $localDir)  { Remove-Item -LiteralPath $localDir -Recurse -Force -ErrorAction SilentlyContinue; Write-Step 'Deleted browser profiles' }

Write-Host ''
Write-Host 'Done. NetStealth was removed.'
