using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HadIsland.Models;
using HadIsland.Native;

namespace HadIsland.Services;

/// <summary>
/// Manages user-pinned application shortcuts for the Had Island "App" launcher tab.
/// Supports scanning installed Start Menu & Desktop apps, browsing .exe/.lnk files,
/// extracting crisp Windows shell icons, persisting to %LocalAppData%\HadIsland\apps.json,
/// and 1-click launching.
/// </summary>
public sealed class AppLauncherService
{
    private static readonly HashSet<string> LaunchableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".lnk", ".url", ".bat", ".cmd", ".appref-ms", ".msc"
    };

    private static readonly string[] ExcludedShortcutKeywords =
    [
        "uninstall", "unins0", "readme", "help", "manual", "documentation",
        "license", "changelog", "release notes", "website", "homepage",
        "repair", "modify", "support", "feedback", "check for updates"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _appsFilePath;

    public ObservableCollection<AppShortcutItem> PinnedApps { get; } = [];

    public AppLauncherService()
    {
        string appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HadIsland");
        Directory.CreateDirectory(appDir);
        _appsFilePath = Path.Combine(appDir, "apps.json");
        Load();
    }

    public static bool IsLaunchableFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;
        return LaunchableExtensions.Contains(Path.GetExtension(path));
    }

    public bool IsPinned(string executablePath) =>
        PinnedApps.Any(a => string.Equals(a.ExecutablePath, executablePath, StringComparison.OrdinalIgnoreCase));

    public bool AddApp(string executablePath, string? displayName = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            return false;

        if (IsPinned(executablePath))
            return false;

        string name = string.IsNullOrWhiteSpace(displayName)
            ? Path.GetFileNameWithoutExtension(executablePath)
            : displayName.Trim();

        PinnedApps.Add(new AppShortcutItem
        {
            Name = string.IsNullOrWhiteSpace(name) ? "App" : name,
            ExecutablePath = executablePath,
            Icon = GetShellIcon(executablePath),
            IsPinned = true
        });

        Save();
        return true;
    }

    public int AddPaths(IEnumerable<string> paths)
    {
        int added = 0;
        foreach (string p in paths)
        {
            if (IsLaunchableFile(p) && AddApp(p))
                added++;
        }
        return added;
    }

    public void Remove(AppShortcutItem item)
    {
        if (PinnedApps.Remove(item))
            Save();
    }

    public bool RemoveByPath(string executablePath)
    {
        var existing = PinnedApps.FirstOrDefault(a =>
            string.Equals(a.ExecutablePath, executablePath, StringComparison.OrdinalIgnoreCase));
        if (existing is null) return false;

        PinnedApps.Remove(existing);
        Save();
        return true;
    }

    public void MoveApp(AppShortcutItem source, AppShortcutItem target, bool save = true)
    {
        int oldIndex = PinnedApps.IndexOf(source);
        int newIndex = PinnedApps.IndexOf(target);
        if (oldIndex < 0 || newIndex < 0 || oldIndex == newIndex)
            return;

        PinnedApps.Move(oldIndex, newIndex);
        if (save)
            Save();
    }

    public void SaveOrder() => Save();

    public void Clear()
    {
        if (PinnedApps.Count == 0) return;
        PinnedApps.Clear();
        Save();
    }

    public bool Launch(AppShortcutItem item)
    {
        if (string.IsNullOrWhiteSpace(item.ExecutablePath) || !File.Exists(item.ExecutablePath))
            return false;

        try
        {
            string? workDir = Path.GetDirectoryName(item.ExecutablePath);
            Process.Start(new ProcessStartInfo(item.ExecutablePath)
            {
                UseShellExecute = true,
                WorkingDirectory = !string.IsNullOrWhiteSpace(workDir) ? workDir : string.Empty
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Scans Windows Start Menu (All Users + Current User) and Desktop for installed apps (.lnk)
    /// so the user can pick apps directly inside the notch without hunting through Program Files.
    /// </summary>
    public Task<List<AppShortcutItem>> DiscoverInstalledAppsAsync()
    {
        var pinnedSet = PinnedApps
            .Select(p => p.ExecutablePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return Task.Run(() =>
        {
            var discovered = new Dictionary<string, AppShortcutItem>(StringComparer.OrdinalIgnoreCase);

            string[] roots =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            ];

            foreach (string root in roots)
            {
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                    continue;

                try
                {
                    foreach (string file in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                    {
                        string name = Path.GetFileNameWithoutExtension(file).Trim();
                        if (string.IsNullOrWhiteSpace(name)) continue;

                        string lower = name.ToLowerInvariant();
                        if (ExcludedShortcutKeywords.Any(k => lower.Contains(k)))
                            continue;

                        if (discovered.ContainsKey(name))
                            continue;

                        discovered[name] = new AppShortcutItem
                        {
                            Name = name,
                            ExecutablePath = file,
                            Icon = GetShellIcon(file),
                            IsPinned = pinnedSet.Contains(file)
                        };
                    }
                }
                catch { }
            }

            return discovered.Values
                .OrderByDescending(a => a.IsPinned)
                .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        });
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_appsFilePath)) return;
            var entries = JsonSerializer.Deserialize<List<AppShortcutEntry>>(File.ReadAllText(_appsFilePath));
            if (entries is null) return;

            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.ExecutablePath) || !File.Exists(entry.ExecutablePath))
                    continue;
                if (IsPinned(entry.ExecutablePath))
                    continue;

                string name = string.IsNullOrWhiteSpace(entry.Name)
                    ? Path.GetFileNameWithoutExtension(entry.ExecutablePath)
                    : entry.Name;

                PinnedApps.Add(new AppShortcutItem
                {
                    Name = name,
                    ExecutablePath = entry.ExecutablePath,
                    Icon = GetShellIcon(entry.ExecutablePath),
                    IsPinned = true
                });
            }
        }
        catch { }
    }

    private void Save()
    {
        try
        {
            var entries = PinnedApps
                .Select(a => new AppShortcutEntry { Name = a.Name, ExecutablePath = a.ExecutablePath })
                .ToList();
            File.WriteAllText(_appsFilePath, JsonSerializer.Serialize(entries, JsonOptions));
        }
        catch { }
    }

    private static ImageSource? GetShellIcon(string path)
    {
        try
        {
            var shfi = new Win32Interop.SHFILEINFO();
            IntPtr res = Win32Interop.SHGetFileInfo(
                path,
                0,
                ref shfi,
                (uint)Marshal.SizeOf(shfi),
                Win32Interop.SHGFI_ICON | Win32Interop.SHGFI_LARGEICON);

            if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
                return null;

            try
            {
                var bmp = Imaging.CreateBitmapSourceFromHIcon(
                    shfi.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();
                return bmp;
            }
            finally
            {
                Win32Interop.DestroyIcon(shfi.hIcon);
            }
        }
        catch
        {
            return null;
        }
    }
}
