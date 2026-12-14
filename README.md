# NetStealth (Windows)

NetStealth is a Windows 10/11 administrator desktop control panel built with .NET 8 WPF. The main switch **hides the network status**: Windows shows "No internet" in the taskbar while real traffic keeps working. A separate per-app firewall list cuts the internet for only the apps you choose.

## Download and install

1. Open the [latest release](https://github.com/Taha-Imhamed/ALSBA7/releases/latest) and download `NetStealth-Setup-x64.exe`.
2. Run it and approve the administrator (UAC) prompt. The installer is not code-signed, so Windows SmartScreen may show a warning: choose **More info**, then **Run anyway**.
3. Start NetStealth from the Start Menu or desktop shortcut. No separate .NET install is needed.

Requires Windows 10 or 11, 64-bit. Before uninstalling, switch **Hide network status** off or use **Get everything back to normal**.

## Uninstall

Download and double-click `Uninstall-NetStealth.cmd`, then approve the administrator prompt. It checks whether NetStealth is on the PC, lists what it found, and after you answer **Y** it restores the network settings NetStealth changed, removes NetStealth firewall rules, and deletes the app, its shortcuts and its settings.

## Build on Windows

Install the .NET 8 SDK, open PowerShell in this folder, then run:

```powershell
dotnet restore
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

The publish folder is `bin\Release\net8.0-windows\win-x64\publish\`. It contains `NetStealth.exe` plus WPF runtime support DLLs; distribute/run the entire folder together. Launch `NetStealth.exe`; Windows will request administrator approval through UAC. The project was cross-built for Windows x64, but adapter/firewall operations must be validated on the target Windows version.

## Hide network status behavior

- The switch turns off the Windows connectivity checks (NCSI): it sets `EnableActiveProbing=0` under `HKLM\SYSTEM\CurrentControlSet\Services\NlaSvc\Parameters\Internet`, and `NoActiveProbe=1` and `DisablePassivePolling=1` under `HKLM\SOFTWARE\Policies\Microsoft\Windows\NetworkConnectivityStatusIndicator`. Windows then reports "No internet" although nothing is blocked.
- The connection itself is never touched: no adapter is disabled or restarted. Windows re-reads these settings when Group Policy is refreshed, so the switch runs `gpupdate /target:computer /force` (with a throwaway route and a restart of the network status services as fallbacks). If the icon still has not changed, the app offers to reconnect.
- Apps that ask Windows whether the PC is online (Microsoft Store, Outlook, Teams, Spotify and similar) may behave as if offline while the switch is on. Browsers and most other apps work normally.
- **Reconnect** button: if Windows has not changed its icon yet, this disconnects and rejoins the current network (Wi-Fi rejoins the same saved profile, wired adapters restart) so the icon updates at once. The connection drops for a few seconds. The app also offers this right after the switch when needed. On a network with a sign-in page you may have to sign in again.
- Switching off restores the three original registry values and asks Windows to re-check. App-specific rules and allowed domains are not cleared by the main switch.
- **Get everything back to normal** asks for Yes/No confirmation, then restores the network status, removes NetStealth app firewall rules, stops the local proxy and deletes the config file. It also undoes changes left by older builds (global firewall block rules, disabled adapters, a saved hosts file backup; restoring that backup discards hosts edits made after it). Unrelated firewall rules are left alone.
- State is persisted at `%APPDATA%\NetStealth\config.json`. Quitting with the switch on leaves the status hidden; reopen NetStealth to switch it off.

## Other controls

- **App firewall:** creates inbound and outbound Windows Defender Firewall block rules scoped to an executable path. Rule names use a `NetStealth_Block_` prefix plus a hash of the full path.
- **Discovery:** lists processes with visible windows, common Program Files/local app folders, and a subset of uninstall registry entries. Use **Add .exe** for an executable that is not found automatically.
- **Allowed domains:** the local proxy validates hostnames. Adding `youtube.com` also adds common YouTube media/CDN domains (`youtu.be`, `googlevideo.com`, `ytimg.com`, `ggpht.com`, and `googleapis.com`).
- **Local proxy:** listens only on `127.0.0.1:8899`, supports HTTP and HTTPS CONNECT, and denies hostnames outside the allowlist. The Chromium **Via proxy** shortcut uses a separate profile directory under `%LOCALAPPDATA%\NetStealth\BrowserProfiles`.
- **Tray:** minimize to tray; the menu includes Toggle hidden network status, Get everything back to normal (with the same confirmation), Open and Quit.

## Important safety notes

1. The UAC administrator manifest is required for registry and firewall management.
2. The main switch changes only what Windows reports. It does not block, disable or restart any network adapter.
3. If Windows Firewall is disabled by policy or a third-party security suite controls filtering, per-app block rules may have no effect.
4. Domain exceptions remain separate: standard firewall rules cannot filter by DNS hostname. Exceptions work only for requests deliberately sent through the local proxy; they are not transparent for arbitrary apps. Restart a target app if an already-established session appears to persist.

## Project structure

```text
NetStealth.csproj
app.manifest
App.xaml / App.xaml.cs
MainWindow.xaml / MainWindow.xaml.cs
Models/                         settings and view models
Services/                       adapter, firewall, discovery, NCSI, proxy, tray
```
