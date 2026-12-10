using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Windows.Storage.Streams;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using HadIsland.Models;
using HadIsland.Native;

namespace HadIsland.Services;

/// <summary>
/// Triple-engine Windows 10/11 notification listener:
/// 1) WinRT UserNotificationListener (when running with MSIX Package Identity).
/// 2) Lock-free SQLite WAL snapshot reader on %LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db
///    (handles NULL ExpiryTime, recycled WAL frames, UTF-8/UTF-16 XML payloads, and in-place toast updates).
/// 3) Zero-overhead Win32 SetWinEventHook + UIA listener on ShellExperienceHost toast popups
///    (instantly captures transient/ephemeral toasts from Telegram, Discord, NVIDIA App, browsers, etc.).
/// </summary>
public sealed partial class NotificationService : IDisposable
{
    private readonly string _wpnDir;
    private readonly string _wpnDbPath;
    private readonly string _wpnWalPath;
    private readonly string _snapDir;
    private readonly string _snapDbPath;
    private readonly string _snapWalPath;
    private readonly string _snapShmPath;

    // Engine 1 (MSIX WinRT)
    private UserNotificationListener? _winRtListener;
    private bool _usingWinRt;
    private bool _winRtAttached;

    // Engine 2 (WPN SQLite WAL)
    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _debounceTimer;
    private readonly DispatcherTimer _pollTimer;
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    // Engine 3 (Live Windows Toast Popup Hook)
    private IntPtr _winEventHook;
    private Win32Interop.WinEventDelegate? _winEventProc;

    // Tracking & cross-engine deduplication
    private readonly Dictionary<uint, long> _seenVersions = [];
    private readonly HashSet<uint> _dismissedIds = [];
    private readonly ConcurrentDictionary<string, DateTime> _recentFingerprints = new(StringComparer.OrdinalIgnoreCase);
    private uint _syntheticIdCounter = 900_000;
    private uint _liveToastIdCounter = 700_000;
    private bool _initialSyncDone;
    private bool _disposed;

    public ObservableCollection<NotificationItem> Items { get; } = [];
    public bool IsAccessGranted { get; private set; }

    public event Action<NotificationItem>? NewNotificationReceived;

    [GeneratedRegex(@"<text\b[^>]*>(.*?)</text>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TextTagRegex();

    [GeneratedRegex(@"<image\b[^>]*\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex ImageSrcRegex();

    public NotificationService()
    {
        _wpnDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Windows", "Notifications");
        _wpnDbPath = Path.Combine(_wpnDir, "wpndatabase.db");
        _wpnWalPath = Path.Combine(_wpnDir, "wpndatabase.db-wal");

        _snapDir = Path.Combine(Path.GetTempPath(), "HadIsland_WpnSnap");
        _snapDbPath = Path.Combine(_snapDir, "wpndatabase.db");
        _snapWalPath = Path.Combine(_snapDir, "wpndatabase.db-wal");
        _snapShmPath = Path.Combine(_snapDir, "wpndatabase.db-shm");

        _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _debounceTimer.Tick += async (_, _) =>
        {
            _debounceTimer.Stop();
            await SyncNotificationsAsync();
        };

        // Unconditional 1.8s poll avoids NTFS open-WAL metadata caching misses
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        _pollTimer.Tick += async (_, _) => await SyncNotificationsAsync();
    }

    public async Task InitializeAsync()
    {
        if (await TryInitializeWinRtAsync())
        {
            _usingWinRt = true;
            IsAccessGranted = true;
            await SyncNotificationsAsync();
            _pollTimer.Start();
            return;
        }

        _usingWinRt = false;
        IsAccessGranted = File.Exists(_wpnDbPath);
        StartWpnWatcher();
        StartLiveToastPopupHook();
        await SyncNotificationsAsync();
        _pollTimer.Start();
    }

    // =========================================================================
    // Engine 1: Packaged WinRT UserNotificationListener
    // =========================================================================

    private async Task<bool> TryInitializeWinRtAsync()
    {
        try
        {
            _winRtListener = UserNotificationListener.Current;
            var status = _winRtListener.GetAccessStatus();
            if (status != UserNotificationListenerAccessStatus.Allowed)
                status = await _winRtListener.RequestAccessAsync();

            if (status == UserNotificationListenerAccessStatus.Allowed)
            {
                _ = await _winRtListener.GetNotificationsAsync(NotificationKinds.Toast);
                if (!_winRtAttached)
                {
                    _winRtListener.NotificationChanged += OnWinRtNotificationChanged;
                    _winRtAttached = true;
                }
                return true;
            }
        }
        catch { }
        return false;
    }

    private void OnWinRtNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
        => _ = SyncNotificationsAsync();

    // =========================================================================
    // Engine 3: Real-Time Win32 Toast Popup Hook (Transient & Instant Capture)
    // =========================================================================

    private void StartLiveToastPopupHook()
    {
        try
        {
            _winEventProc = OnWinEventTriggered;
            _winEventHook = Win32Interop.SetWinEventHook(
                Win32Interop.EVENT_OBJECT_SHOW,
                Win32Interop.EVENT_OBJECT_SHOW,
                IntPtr.Zero,
                _winEventProc,
                0,
                0,
                Win32Interop.WINEVENT_OUTOFCONTEXT | Win32Interop.WINEVENT_SKIPOWNPROCESS);
        }
        catch { }
    }

    private void OnWinEventTriggered(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || hwnd == IntPtr.Zero || idObject != Win32Interop.OBJID_WINDOW || idChild != Win32Interop.CHILDID_SELF)
            return;

        // Ultra-fast class filter: Windows 10/11 Toast banners live inside Windows.UI.Core.CoreWindow
        var sb = new StringBuilder(64);
        int len = Win32Interop.GetClassName(hwnd, sb, sb.Capacity);
        if (len <= 0 || !sb.ToString().Equals("Windows.UI.Core.CoreWindow", StringComparison.Ordinal))
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                // Verify process is ShellExperienceHost (hosts Windows Toast popups)
                Win32Interop.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0) return;

                string procName;
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    procName = p.ProcessName;
                }
                catch { return; }

                if (!procName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase))
                    return;

                // Give XAML Toast visual tree a moment to populate text elements
                await Task.Delay(90);

                // First trigger an immediate DB sync so persistent notifications get their real DB row + icon
                _ = SyncNotificationsAsync();

                // Inspect UIA tree to catch transient/ephemeral toasts that never persist to wpndatabase.db
                var toastItem = TryExtractToastFromUia(hwnd);
                if (toastItem is null) return;

                // Wait briefly to let DB engine claim it with full avatar/icon if it was persisted
                await Task.Delay(260);
                if (IsRecentlySeen(toastItem.Title, toastItem.Body))
                    return;

                MarkRecentlySeen(toastItem.Title, toastItem.Body);

                var app = Application.Current;
                if (app is not null)
                {
                    await app.Dispatcher.InvokeAsync(() =>
                    {
                        Items.Insert(0, toastItem);
                        while (Items.Count > 50)
                            Items.RemoveAt(Items.Count - 1);
                        NewNotificationReceived?.Invoke(toastItem);
                    });
                }
            }
            catch { }
        });
    }

    private NotificationItem? TryExtractToastFromUia(IntPtr hwnd)
    {
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root is null) return null;

            // Ensure this CoreWindow is specifically a Toast Notification (not Start Menu / Calendar / Quick Settings)
            var toastMarker = root.FindFirst(
                TreeScope.Descendants,
                new OrCondition(
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "NormalToastView"),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "TitleText"),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "MessageText"),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "ToastCenterShortcut")));

            if (toastMarker is null)
                return null;

            var textElements = root.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));

            if (textElements is null || textElements.Count == 0)
                return null;

            string appName = "Windows";
            string? title = null;
            var bodyParts = new List<string>();
            var fallbackTexts = new List<string>();

            foreach (AutomationElement el in textElements)
            {
                string? name = el.Current.Name?.Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;

                string aid = el.Current.AutomationId ?? string.Empty;
                if (aid.Equals("AppNameText", StringComparison.OrdinalIgnoreCase) ||
                    aid.Equals("AttributionText", StringComparison.OrdinalIgnoreCase))
                {
                    appName = name;
                }
                else if (aid.Equals("TitleText", StringComparison.OrdinalIgnoreCase))
                {
                    title = name;
                }
                else if (aid.Equals("MessageText", StringComparison.OrdinalIgnoreCase))
                {
                    bodyParts.Add(name);
                }
                else if (!aid.Contains("Time", StringComparison.OrdinalIgnoreCase) &&
                         !aid.Contains("Dismiss", StringComparison.OrdinalIgnoreCase))
                {
                    fallbackTexts.Add(name);
                }
            }

            if (string.IsNullOrWhiteSpace(title) && fallbackTexts.Count > 0)
            {
                if (fallbackTexts.Count >= 3 && appName == "Windows")
                {
                    appName = fallbackTexts[0];
                    title = fallbackTexts[1];
                    bodyParts.AddRange(fallbackTexts.Skip(2));
                }
                else
                {
                    title = fallbackTexts[0];
                    if (fallbackTexts.Count > 1)
                        bodyParts.AddRange(fallbackTexts.Skip(1));
                }
            }

            string body = string.Join(" — ", bodyParts.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
                return null;

            return new NotificationItem
            {
                Id = Interlocked.Increment(ref _liveToastIdCounter),
                AppName = appName,
                Title = string.IsNullOrWhiteSpace(title) ? appName : title,
                Body = body,
                Timestamp = DateTime.Now,
                IsSynthetic = true // Keep in Alerts list even if Windows doesn't store it in wpndatabase.db
            };
        }
        catch
        {
            return null;
        }
    }

    // =========================================================================
    // Engine 2: Native Windows Notification Center SQLite WAL Reader
    // =========================================================================

    private void StartWpnWatcher()
    {
        try
        {
            if (!Directory.Exists(_wpnDir)) return;

            _watcher = new FileSystemWatcher(_wpnDir, "wpndatabase.db*")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };

            _watcher.Changed += OnWpnFileChanged;
            _watcher.Created += OnWpnFileChanged;
        }
        catch { }
    }

    private void OnWpnFileChanged(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            _debounceTimer.Stop();
            _debounceTimer.Start();
        });
    }

    public async Task SyncNotificationsAsync()
    {
        if (_disposed) return;
        if (!await _syncLock.WaitAsync(0)) return;

        try
        {
            if (_usingWinRt && _winRtListener is not null)
                await SyncFromWinRtAsync();
            else
                await SyncFromWpnDatabaseAsync();
        }
        catch { }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task SyncFromWinRtAsync()
    {
        if (_winRtListener is null) return;

        var toastList = await _winRtListener.GetNotificationsAsync(NotificationKinds.Toast);
        var activeIds = new HashSet<uint>();
        var newlyArrived = new List<NotificationItem>();

        foreach (var notif in toastList)
        {
            activeIds.Add(notif.Id);
            long version = notif.CreationTime.UtcTicks;

            if (_dismissedIds.Contains(notif.Id)) continue;
            if (_seenVersions.TryGetValue(notif.Id, out long prevVer) && prevVer == version) continue;

            _seenVersions[notif.Id] = version;
            var parsed = await ParseWinRtNotificationAsync(notif);
            if (parsed is not null)
            {
                MarkRecentlySeen(parsed.Title, parsed.Body);
                newlyArrived.Add(parsed);
            }
        }

        await ApplySyncedNotificationsAsync(activeIds, newlyArrived);
    }

    private async Task SyncFromWpnDatabaseAsync()
    {
        if (!File.Exists(_wpnDbPath)) return;

        var (activeIds, newlyArrived) = await Task.Run(ReadWpnDatabaseSnapshot);
        if (activeIds is null) return;

        IsAccessGranted = true;
        await ApplySyncedNotificationsAsync(activeIds, newlyArrived);
    }

    private (HashSet<uint>? ActiveIds, List<NotificationItem> NewlyArrived) ReadWpnDatabaseSnapshot()
    {
        var activeIds = new HashSet<uint>();
        var newlyArrived = new List<NotificationItem>();

        try
        {
            Directory.CreateDirectory(_snapDir);

            // Copy live DB + WAL with FileShare.ReadWrite | Delete (never blocks WpnUserService)
            CopyFileShared(_wpnDbPath, _snapDbPath);

            if (File.Exists(_wpnWalPath))
                CopyFileShared(_wpnWalPath, _snapWalPath);
            else if (File.Exists(_snapWalPath))
                TryDeleteFile(_snapWalPath);

            // Remove stale -shm so SQLite reconstructs fresh WAL index from copied -wal
            TryDeleteFile(_snapShmPath);

            string connStr = new SqliteConnectionStringBuilder
            {
                DataSource = _snapDbPath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString();

            using var conn = new SqliteConnection(connStr);
            conn.Open();

            // Load HandlerAssets (DisplayName & IconUri per HandlerId)
            var displayNames = new Dictionary<long, string>();
            var iconPaths = new Dictionary<long, string>();
            if (TableExists(conn, "HandlerAssets"))
            {
                using var assetCmd = conn.CreateCommand();
                assetCmd.CommandText = "SELECT HandlerId, AssetKey, AssetValue FROM HandlerAssets WHERE AssetKey IN ('DisplayName', 'IconUri', 'Square44x44Logo', 'Logo')";
                using var ar = assetCmd.ExecuteReader();
                while (ar.Read())
                {
                    if (ar.IsDBNull(0) || ar.IsDBNull(1) || ar.IsDBNull(2)) continue;
                    long hid = ar.GetInt64(0);
                    string key = ar.GetString(1);
                    string val = ar.GetString(2);

                    if (key == "DisplayName" && !string.IsNullOrWhiteSpace(val) && !val.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                        displayNames[hid] = val;
                    else if (!string.IsNullOrWhiteSpace(val) && !iconPaths.ContainsKey(hid))
                        iconPaths[hid] = val;
                }
            }

            // CRITICAL FIX: Include rows where ExpiryTime IS NULL or <= 0 (used by Telegram, Discord & Win32 desktop apps!)
            bool hasExpiry = ColumnExists(conn, "Notification", "ExpiryTime");
            long nowFileTime = DateTime.UtcNow.ToFileTimeUtc();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = hasExpiry
                ? @"SELECT n.Id, n.Payload, n.ArrivalTime, n.HandlerId, COALESCE(h.PrimaryId, '')
                    FROM Notification n
                    LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId
                    WHERE LOWER(COALESCE(n.Type, 'toast')) = 'toast'
                      AND (n.ExpiryTime IS NULL OR n.ExpiryTime <= 0 OR n.ExpiryTime > @nowFt)
                    ORDER BY n.ArrivalTime DESC, n.Id DESC
                    LIMIT 50"
                : @"SELECT n.Id, n.Payload, n.ArrivalTime, n.HandlerId, COALESCE(h.PrimaryId, '')
                    FROM Notification n
                    LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId
                    WHERE LOWER(COALESCE(n.Type, 'toast')) = 'toast'
                    ORDER BY n.ArrivalTime DESC, n.Id DESC
                    LIMIT 50";

            if (hasExpiry)
                cmd.Parameters.AddWithValue("@nowFt", nowFileTime);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                uint id = unchecked((uint)reader.GetInt64(0));
                long arrivalFt = reader.IsDBNull(2) ? 0 : reader.GetInt64(2);
                activeIds.Add(id);

                if (_dismissedIds.Contains(id))
                    continue;

                // Track (Id, ArrivalTime) so in-place updated notifications from Telegram/chats still pop up!
                if (_seenVersions.TryGetValue(id, out long prevArrival) && prevArrival == arrivalFt)
                    continue;

                _seenVersions[id] = arrivalFt;

                string xmlPayload = ReadPayloadString(reader, 1);
                long handlerId = reader.IsDBNull(3) ? 0 : reader.GetInt64(3);
                string primaryId = reader.IsDBNull(4) ? string.Empty : reader.GetString(4);

                displayNames.TryGetValue(handlerId, out string? assetDisplayName);
                iconPaths.TryGetValue(handlerId, out string? assetIconPath);

                var parsed = ParseWpnToastRow(id, xmlPayload, arrivalFt, primaryId, assetDisplayName, assetIconPath);
                if (parsed is not null)
                {
                    if (_initialSyncDone && IsRecentlySeen(parsed.Title, parsed.Body))
                        continue;

                    MarkRecentlySeen(parsed.Title, parsed.Body);
                    newlyArrived.Add(parsed);
                }
            }

            return (activeIds, newlyArrived);
        }
        catch
        {
            return (null, newlyArrived);
        }
    }

    private async Task ApplySyncedNotificationsAsync(HashSet<uint> activeIds, List<NotificationItem> newlyArrived)
    {
        var app = Application.Current;
        if (app is null) return;

        await app.Dispatcher.InvokeAsync(() =>
        {
            // Remove DB notifications dismissed externally in Windows Action Center
            for (int i = Items.Count - 1; i >= 0; i--)
            {
                if (!Items[i].IsSynthetic && !activeIds.Contains(Items[i].Id))
                    Items.RemoveAt(i);
            }

            foreach (var item in newlyArrived.OrderBy(n => n.Timestamp))
            {
                // Replace existing item if same Id was updated in-place
                var existing = Items.FirstOrDefault(x => !x.IsSynthetic && x.Id == item.Id);
                if (existing is not null)
                    Items.Remove(existing);

                Items.Insert(0, item);
                if (_initialSyncDone)
                    NewNotificationReceived?.Invoke(item);
            }

            while (Items.Count > 50)
                Items.RemoveAt(Items.Count - 1);
        });

        _initialSyncDone = true;
    }

    private static NotificationItem? ParseWpnToastRow(
        uint id,
        string xmlPayload,
        long arrivalFileTime,
        string primaryId,
        string? assetDisplayName,
        string? assetIconPath)
    {
        string appName = ResolveAppDisplayName(primaryId, assetDisplayName);
        string title = string.Empty;
        string body = string.Empty;
        string? xmlImagePath = null;

        if (!string.IsNullOrWhiteSpace(xmlPayload))
        {
            string cleanXml = SanitizeXmlString(xmlPayload);
            bool parsedByXDoc = false;

            try
            {
                var doc = XDocument.Parse(cleanXml);
                var textNodes = doc.Descendants()
                    .Where(e => e.Name.LocalName.Equals("text", StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.Value?.Trim())
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .ToList();

                if (textNodes.Count > 0) title = textNodes[0]!;
                if (textNodes.Count > 1) body = string.Join(" — ", textNodes.Skip(1));

                var images = doc.Descendants()
                    .Where(e => e.Name.LocalName.Equals("image", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var appLogo = images.FirstOrDefault(e =>
                    string.Equals(e.Attribute("placement")?.Value, "appLogoOverride", StringComparison.OrdinalIgnoreCase));
                xmlImagePath = (appLogo ?? images.FirstOrDefault())?.Attribute("src")?.Value;
                parsedByXDoc = true;
            }
            catch { }

            // Resilient Regex fallback if a 3rd-party app emitted malformed XML (unescaped '&', etc.)
            if (!parsedByXDoc)
            {
                var matches = TextTagRegex().Matches(cleanXml);
                var extracted = new List<string>();
                foreach (Match m in matches)
                {
                    string val = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
                    if (!string.IsNullOrWhiteSpace(val))
                        extracted.Add(val);
                }

                if (extracted.Count > 0) title = extracted[0];
                if (extracted.Count > 1) body = string.Join(" — ", extracted.Skip(1));

                var imgMatch = ImageSrcRegex().Match(cleanXml);
                if (imgMatch.Success)
                    xmlImagePath = WebUtility.HtmlDecode(imgMatch.Groups[1].Value);
            }
        }

        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
            return null;

        if (string.IsNullOrWhiteSpace(title))
            title = appName;

        DateTime timestamp;
        try
        {
            timestamp = arrivalFileTime > 100_000_000_000L && arrivalFileTime < 2_650_467_743_999_999_999L
                ? DateTime.FromFileTimeUtc(arrivalFileTime).ToLocalTime()
                : DateTime.Now;
        }
        catch
        {
            timestamp = DateTime.Now;
        }

        BitmapImage? icon = TryLoadImageFromPath(xmlImagePath)
            ?? TryLoadImageFromPath(assetIconPath)
            ?? TryExtractExeIcon(primaryId);

        return new NotificationItem
        {
            Id = id,
            AppName = appName,
            Title = title,
            Body = body,
            Timestamp = timestamp,
            AppIcon = icon,
            IsSynthetic = false
        };
    }

    private static string SanitizeXmlString(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (c == '\uFEFF') continue; // Strip BOM
            if (c >= 0x20 || c == '\t' || c == '\r' || c == '\n')
                sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    private static string ReadPayloadString(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return string.Empty;
        object val = reader.GetValue(ordinal);
        if (val is byte[] bytes && bytes.Length > 0)
        {
            // Detect UTF-16LE payload (BOM FF FE or ASCII '<' followed by 0x00)
            if ((bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) ||
                (bytes.Length >= 4 && bytes[0] == (byte)'<' && bytes[1] == 0x00))
            {
                return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
            }
            return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
        }
        return val?.ToString()?.TrimEnd('\0') ?? string.Empty;
    }

    private static string ResolveAppDisplayName(string primaryId, string? assetDisplayName)
    {
        if (!string.IsNullOrWhiteSpace(assetDisplayName))
            return assetDisplayName.Trim();

        if (string.IsNullOrWhiteSpace(primaryId))
            return "Windows";

        string lower = primaryId.ToLowerInvariant();
        if (lower.Contains("telegram")) return "Telegram";
        if (lower.Contains("screensketch") || lower.Contains("snipping")) return "Snipping Tool";
        if (lower.Contains("nvidia")) return "NVIDIA App";
        if (lower.Contains("discord")) return "Discord";
        if (lower.Contains("whatsapp")) return "WhatsApp";
        if (lower.Contains("chrome")) return "Google Chrome";
        if (lower.Contains("msedge")) return "Microsoft Edge";
        if (lower.Contains("firefox")) return "Firefox";
        if (lower.Contains("spotify")) return "Spotify";
        if (lower.Contains("steam")) return "Steam";
        if (lower.Contains("bale")) return "Bale";
        if (lower.Contains("eitaa")) return "Eitaa";
        if (lower.Contains("rubika")) return "Rubika";
        if (lower.Contains("securityandmaintenance") || lower.Contains("defender")) return "Windows Security";
        if (lower.Contains("windows.systemtoast")) return "Windows";

        string cleaned = primaryId;
        if (cleaned.Contains('\\') || cleaned.Contains('/'))
        {
            cleaned = Path.GetFileNameWithoutExtension(cleaned);
        }
        else
        {
            cleaned = cleaned.Split('!')[0];
            int underscore = cleaned.IndexOf('_');
            if (underscore > 0) cleaned = cleaned[..underscore];
            int lastDot = cleaned.LastIndexOf('.');
            if (lastDot >= 0 && lastDot < cleaned.Length - 1)
                cleaned = cleaned[(lastDot + 1)..];
        }

        return string.IsNullOrWhiteSpace(cleaned) ? "Windows" : cleaned;
    }

    private bool IsRecentlySeen(string title, string body)
    {
        string key = $"{title.Trim()}|{body.Trim()}";
        if (_recentFingerprints.TryGetValue(key, out DateTime seenAt))
        {
            if ((DateTime.UtcNow - seenAt).TotalSeconds < 12)
                return true;
        }
        return false;
    }

    private void MarkRecentlySeen(string title, string body)
    {
        string key = $"{title.Trim()}|{body.Trim()}";
        DateTime now = DateTime.UtcNow;
        _recentFingerprints[key] = now;

        if (_recentFingerprints.Count > 80)
        {
            foreach (var kv in _recentFingerprints)
            {
                if ((now - kv.Value).TotalSeconds > 30)
                    _recentFingerprints.TryRemove(kv.Key, out _);
            }
        }
    }

    private static BitmapImage? TryLoadImageFromPath(string? rawUriOrPath)
    {
        if (string.IsNullOrWhiteSpace(rawUriOrPath)) return null;

        try
        {
            string localPath = rawUriOrPath.Trim();
            if (localPath.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(localPath, UriKind.Absolute, out var uri))
                    localPath = uri.LocalPath;
            }
            else if (localPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     localPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                     localPath.StartsWith("ms-appx:", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            localPath = Environment.ExpandEnvironmentVariables(localPath);
            if (!File.Exists(localPath)) return null;

            byte[] bytes = File.ReadAllBytes(localPath);
            if (bytes.Length == 0 || bytes.Length > 4_000_000) return null;

            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 64;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private static BitmapImage? TryExtractExeIcon(string primaryId)
    {
        if (string.IsNullOrWhiteSpace(primaryId)) return null;
        try
        {
            string candidate = Environment.ExpandEnvironmentVariables(primaryId.Trim('"'));
            if (!File.Exists(candidate)) return null;

            var shfi = new Win32Interop.SHFILEINFO();
            IntPtr res = Win32Interop.SHGetFileInfo(
                candidate, 0, ref shfi, (uint)Marshal.SizeOf(shfi),
                Win32Interop.SHGFI_ICON | Win32Interop.SHGFI_LARGEICON);

            if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero) return null;

            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(shfi.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(src));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                ms.Position = 0;

                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 48;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            finally
            {
                Win32Interop.DestroyIcon(shfi.hIcon);
            }
        }
        catch { return null; }
    }

    private static bool TableExists(SqliteConnection conn, string tableName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = @name LIMIT 1";
        cmd.Parameters.AddWithValue("@name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool ColumnExists(SqliteConnection conn, string tableName, string columnName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({tableName})";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (!r.IsDBNull(1) && string.Equals(r.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void CopyFileShared(string sourcePath, string destPath)
    {
        using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
        src.CopyTo(dst);
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    // =========================================================================
    // Public Actions (Dismiss / Clear / Test)
    // =========================================================================

    public void Dismiss(NotificationItem item)
    {
        Items.Remove(item);
        _dismissedIds.Add(item.Id);

        if (!item.IsSynthetic && _usingWinRt && _winRtListener is not null)
        {
            try { _winRtListener.RemoveNotification(item.Id); } catch { }
        }
    }

    public void ClearAll()
    {
        var copy = Items.ToList();
        Items.Clear();

        foreach (var item in copy)
        {
            _dismissedIds.Add(item.Id);
            if (!item.IsSynthetic && _usingWinRt && _winRtListener is not null)
            {
                try { _winRtListener.RemoveNotification(item.Id); } catch { }
            }
        }
    }

    public void PushTestNotification()
    {
        var sample = new NotificationItem
        {
            Id = ++_syntheticIdCounter,
            AppName = "Had Island",
            Title = "Dynamic Island Live Alert",
            Body = "Windows notifications pop into the notch with smooth spring physics.",
            Timestamp = DateTime.Now,
            IsSynthetic = true
        };

        Items.Insert(0, sample);
        NewNotificationReceived?.Invoke(sample);
    }

    private static async Task<NotificationItem?> ParseWinRtNotificationAsync(UserNotification notif)
    {
        try
        {
            string appName = notif.AppInfo?.DisplayInfo?.DisplayName ?? "Windows";
            var binding = notif.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
            var textElements = binding?.GetTextElements()?.ToList() ?? [];

            string title = textElements.Count > 0 ? textElements[0].Text : appName;
            string body = textElements.Count > 1
                ? string.Join(" — ", textElements.Skip(1).Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)))
                : string.Empty;

            BitmapImage? logo = null;
            try
            {
                var logoRef = notif.AppInfo?.DisplayInfo?.GetLogo(new Windows.Foundation.Size(48, 48));
                if (logoRef is not null)
                    logo = await LoadWinRtLogoAsync(logoRef);
            }
            catch { }

            return new NotificationItem
            {
                Id = notif.Id,
                AppName = appName,
                Title = string.IsNullOrWhiteSpace(title) ? appName : title,
                Body = body,
                Timestamp = notif.CreationTime.LocalDateTime,
                AppIcon = logo,
                IsSynthetic = false
            };
        }
        catch { return null; }
    }

    private static async Task<BitmapImage?> LoadWinRtLogoAsync(RandomAccessStreamReference logoRef)
    {
        try
        {
            using var stream = await logoRef.OpenReadAsync();
            uint size = (uint)Math.Min(stream.Size, 1_000_000);
            if (size == 0) return null;

            byte[] buffer = new byte[size];
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync(size);
            reader.ReadBytes(buffer);

            using var ms = new MemoryStream(buffer);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 48;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    public void Dispose()
    {
        _disposed = true;
        _debounceTimer.Stop();
        _pollTimer.Stop();

        if (_winEventHook != IntPtr.Zero)
        {
            try { Win32Interop.UnhookWinEvent(_winEventHook); } catch { }
            _winEventHook = IntPtr.Zero;
        }

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnWpnFileChanged;
            _watcher.Created -= OnWpnFileChanged;
            _watcher.Dispose();
            _watcher = null;
        }

        if (_winRtListener is not null && _winRtAttached)
        {
            try { _winRtListener.NotificationChanged -= OnWinRtNotificationChanged; } catch { }
            _winRtAttached = false;
        }

        _syncLock.Dispose();
    }
}
