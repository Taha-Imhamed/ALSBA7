using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NetStealth.Models;

namespace NetStealth.Services;

public sealed class AppDiscovery
{
    public Task<List<AppEntry>> ScanAsync(IEnumerable<string> blockedPaths, CancellationToken cancellationToken = default) =>
        Task.Run(() => Scan(blockedPaths, cancellationToken), cancellationToken);

    private static List<AppEntry> Scan(IEnumerable<string> blockedPaths, CancellationToken token)
    {
        var blocked = new HashSet<string>(blockedPaths.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            token.ThrowIfCancellationRequested();
            try { if (process.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(process.MainModule?.FileName)) paths.Add(process.MainModule!.FileName!); }
            catch { }
            finally { process.Dispose(); }
        }
        foreach (var path in InstalledExecutables()) paths.Add(path);
        var entries = new List<AppEntry>();
        foreach (var path in paths.Where(File.Exists).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var filename = Path.GetFileName(path);
            var name = Path.GetFileNameWithoutExtension(path);
            try { name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 0 } desc ? desc : name; } catch { }
            entries.Add(new AppEntry { Name = name, FileName = filename, ExecutablePath = path, Icon = ExtractIcon(path), IsBlocked = blocked.Contains(Normalize(path)) });
        }
        return entries;
    }

    private static List<string> InstalledExecutables()
    {
        var result = new List<string>();
        var roots = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
        var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            string[] dirs;
            try { dirs = Directory.EnumerateDirectories(root).Take(120).ToArray(); } catch { continue; }
            foreach (var dir in dirs)
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly).Take(40)) if (yielded.Add(file)) result.Add(file);
                    foreach (var sub in Directory.EnumerateDirectories(dir).Take(12))
                        foreach (var file in Directory.EnumerateFiles(sub, "*.exe", SearchOption.TopDirectoryOnly).Take(20)) if (yielded.Add(file)) result.Add(file);
                }
                catch { }
            }
        }
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall is null) continue;
                foreach (var subName in uninstall.GetSubKeyNames().Take(1000))
                {
                    try
                    {
                        using var sub = uninstall.OpenSubKey(subName);
                        var location = sub?.GetValue("InstallLocation") as string;
                        if (string.IsNullOrWhiteSpace(location) || !Directory.Exists(location)) continue;
                        foreach (var file in Directory.EnumerateFiles(location, "*.exe", SearchOption.TopDirectoryOnly).Take(10))
                            if (yielded.Add(file)) result.Add(file);
                    }
                    catch { }
                }
            }
            catch { }
        }
        return result;
    }

    private static ImageSource? ExtractIcon(string path)
    {
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(path);
            if (icon is null) return null;
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
            bitmap.Freeze();
            return bitmap;
        }
        catch { return null; }
    }

    private static string Normalize(string path) { try { return Path.GetFullPath(path); } catch { return path; } }
}
