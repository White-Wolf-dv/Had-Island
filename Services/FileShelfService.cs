using System.Collections.ObjectModel;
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

public sealed class FileShelfService
{
    private readonly string _shelfFilePath;
    public ObservableCollection<ShelfItem> Items { get; } = [];

    public FileShelfService()
    {
        string appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HadIsland");
        Directory.CreateDirectory(appDir);
        _shelfFilePath = Path.Combine(appDir, "shelf.json");
        Load();
    }

    public void AddPaths(IEnumerable<string> paths)
    {
        bool changed = false;
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (!File.Exists(path) && !Directory.Exists(path)) continue;
            if (Items.Any(i => string.Equals(i.FullPath, path, StringComparison.OrdinalIgnoreCase)))
                continue;

            Items.Insert(0, CreateItem(path));
            changed = true;
        }
        if (changed) Save();
    }

    public void Remove(ShelfItem item)
    {
        if (Items.Remove(item)) Save();
    }

    public void Clear()
    {
        if (Items.Count == 0) return;
        Items.Clear();
        Save();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_shelfFilePath)) return;
            var savedPaths = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_shelfFilePath));
            if (savedPaths is null) return;

            foreach (string path in savedPaths)
            {
                if (File.Exists(path) || Directory.Exists(path))
                    Items.Add(CreateItem(path));
            }
        }
        catch { }
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_shelfFilePath, JsonSerializer.Serialize(Items.Select(i => i.FullPath).ToList()));
        }
        catch { }
    }

    private static ShelfItem CreateItem(string fullPath)
    {
        string sizeLabel = File.Exists(fullPath) ? FormatBytes(new FileInfo(fullPath).Length) : "Folder";
        return new ShelfItem
        {
            FullPath = fullPath,
            SizeLabel = sizeLabel,
            Icon = GetShellIcon(fullPath)
        };
    }

    private static ImageSource? GetShellIcon(string path)
    {
        var shfi = new Win32Interop.SHFILEINFO();
        IntPtr res = Win32Interop.SHGetFileInfo(
            path, 0, ref shfi, (uint)Marshal.SizeOf(shfi),
            Win32Interop.SHGFI_ICON | Win32Interop.SHGFI_LARGEICON);

        if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero) return null;

        try
        {
            var bmp = Imaging.CreateBitmapSourceFromHIcon(shfi.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            return bmp;
        }
        finally
        {
            Win32Interop.DestroyIcon(shfi.hIcon);
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        int idx = 0;
        while (value >= 1024 && idx < units.Length - 1)
        {
            value /= 1024;
            idx++;
        }
        return $"{value:0.#} {units[idx]}";
    }
}
