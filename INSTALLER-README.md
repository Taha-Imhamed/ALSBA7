# NetStealth Installer — Windows x64

1. Extract `NetStealth-Setup-x64.exe` from this ZIP and run it. Windows will ask for administrator approval (UAC).
2. The installer places NetStealth in Program Files, includes its Windows/.NET runtime support files, and creates Start Menu and desktop shortcuts. A separate .NET runtime installation is not required.
3. The installer may offer to launch NetStealth when finished; the app itself also requests administrator approval.
4. To show the real network status again and unblock all apps, open NetStealth and choose **Get everything back to normal**, then confirm **Yes**.
5. Before uninstalling, use that restore button first. The uninstaller asks whether you already restored. Choose **No** to cancel uninstall and open NetStealth if you still need to restore.

The application and installer were cross-built for Windows x64 and package integrity was checked. This build environment cannot run Windows WPF, UAC, Windows Defender Firewall, or NetAdapter cmdlets, so it cannot certify live install/uninstall or adapter behavior on your laptop. Test with local physical access and not over Remote Desktop.
