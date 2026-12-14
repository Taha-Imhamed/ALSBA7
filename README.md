# NetStealth (Windows)

NetStealth is a Windows 10/11 administrator desktop control panel built with .NET 8 WPF. The main switch is now a **real Offline Mode**, not an NCSI-only status spoof: it adds Windows Defender Firewall block rules for all inbound and outbound traffic, then disables every enabled network adapter except loopback. When turned off, it re-enables only adapters that were enabled before the switch. The active state and adapter GUIDs are saved so the offline lock can be re-applied when the app starts again.

## Download and install

1. Open the [latest release](https://github.com/Taha-Imhamed/ALSBA7/releases/latest) and download `NetStealth-Setup-x64.exe`.
2. Run it and approve the administrator (UAC) prompt. The installer is not code-signed, so Windows SmartScreen may show a warning: choose **More info**, then **Run anyway**.
3. Start NetStealth from the Start Menu or desktop shortcut. No separate .NET install is needed.

Requires Windows 10 or 11, 64-bit. Before uninstalling, switch Offline Mode off or use **Get everything back to normal**.

## Build on Windows

Install the .NET 8 SDK, open PowerShell in this folder, then run:

```powershell
dotnet restore
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

The publish folder is `bin\Release\net8.0-windows\win-x64\publish\`. It contains `NetStealth.exe` plus WPF runtime support DLLs; distribute/run the entire folder together. Launch `NetStealth.exe`; Windows will request administrator approval through UAC. The project was cross-built for Windows x64, but adapter/firewall operations must be validated on the target Windows version.

## Offline Mode behavior

- The switch adds inbound and outbound `NetStealth_Offline_Global_Block_*` firewall rules with all profiles selected. These deny all protocols, not only browser traffic.
- It enumerates enabled and disconnected-but-enabled network adapters via `Get-NetAdapter -IncludeHidden`, excluding loopback, saves their interface GUIDs, and disables them. Disabling adapters helps Windows show a disconnected/no-network state; firewall block rules also guard against an adapter being turned back on or a new adapter appearing while the mode is active.
- On deactivation, it re-enables the saved adapters, removes only the two named NetStealth global rules, then cleans up any NCSI host/registry changes left by an older build. App-specific rules and allowed domains are not cleared by the main switch.
- **Get everything back to normal** asks for Yes/No confirmation, then re-enables the adapters that were enabled before Offline Mode, removes NetStealth global and app-specific firewall rules, stops the local proxy, restores any saved original hosts file and NCSI registry value from older builds, and deletes NetStealth's config file. If an older-build hosts backup exists, it replaces the current hosts file; edits made after that backup are discarded. Unrelated firewall rules are left alone.
- The rule and adapter state are persisted at `%APPDATA%\NetStealth\config.json`. Quitting while offline leaves the lock in force; reopen NetStealth as administrator and switch Offline Mode off or choose **Get everything back to normal** to reconnect.

## Other controls

- **App firewall:** creates inbound and outbound Windows Defender Firewall block rules scoped to an executable path. Rule names use a `NetStealth_Block_` prefix plus a hash of the full path.
- **Discovery:** lists processes with visible windows, common Program Files/local app folders, and a subset of uninstall registry entries. Use **Add .exe** for an executable that is not found automatically.
- **Allowed domains:** the local proxy validates hostnames. Adding `youtube.com` also adds common YouTube media/CDN domains (`youtu.be`, `googlevideo.com`, `ytimg.com`, `ggpht.com`, and `googleapis.com`).
- **Local proxy:** listens only on `127.0.0.1:8899`, supports HTTP and HTTPS CONNECT, and denies hostnames outside the allowlist. The Chromium **Via proxy** shortcut uses a separate profile directory under `%LOCALAPPDATA%\NetStealth\BrowserProfiles`.
- **Tray:** minimize to tray; the menu includes Toggle Offline Mode, Get everything back to normal (with the same confirmation), Open and Quit.

## Important safety notes

1. This is a significant system change. Test on a local Windows laptop/VM with physical access. **Do not enable Offline Mode over Remote Desktop or while relying on the machine for remote access**; your session will be disconnected. The UAC administrator manifest is required for adapter and firewall management.
2. If Windows Firewall is disabled by policy or a third-party security suite controls filtering, the adapter shutdown still cuts the adapters found by Windows, but policy can prevent restoration or block rule management. If something fails, keep local access and use **Get everything back to normal**. If needed, restore adapters from Windows Device Manager / Network Connections.
3. Loopback connections on `127.0.0.1` remain available for local apps; the goal is to eliminate external/LAN/Wi-Fi connectivity, not disable the computer itself.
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
