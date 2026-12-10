using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Storage.Streams;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using HadIsland.Models;

namespace HadIsland.Services;

/// <summary>
/// Automatically enables and connects to Windows Toast Notifications via WinRT UserNotificationListener
/// on startup and pushes real-time notification banners into the Dynamic Island.
/// </summary>
public sealed class NotificationService : IDisposable
{
    private const string ConsentStorePath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\userNotificationListener";
    private const string NonPackagedConsentPath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\userNotificationListener\NonPackaged";

    private UserNotificationListener? _listener;
    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _retryTimer;
    private readonly HashSet<uint> _seenIds = [];
    private uint _syntheticIdCounter = 900_000;
    private bool _initialSyncDone;
    private bool _listenerAttached;
    private int _retryAttempts;

    public ObservableCollection<NotificationItem> Items { get; } = [];
    public bool IsAccessGranted { get; private set; }

    public event Action<NotificationItem>? NewNotificationReceived;

    public NotificationService()
    {
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _pollTimer.Tick += async (_, _) => await SyncNotificationsAsync();

        _retryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        _retryTimer.Tick += async (_, _) =>
        {
            if (IsAccessGranted || ++_retryAttempts > 10)
            {
                _retryTimer.Stop();
                return;
            }
            await TryActivateListenerAsync();
        };
    }

    public async Task InitializeAsync()
    {
        EnsureUserNotificationConsentAllowed();
        await TryActivateListenerAsync();

        if (!IsAccessGranted)
            _retryTimer.Start();
    }

    private static void EnsureUserNotificationConsentAllowed()
    {
        try
        {
            using var rootKey = Registry.CurrentUser.CreateSubKey(ConsentStorePath, writable: true);
            if (rootKey is not null)
            {
                string? current = rootKey.GetValue("Value") as string;
                if (!string.Equals(current, "Allow", StringComparison.OrdinalIgnoreCase))
                    rootKey.SetValue("Value", "Allow", RegistryValueKind.String);
            }

            using var nonPkgKey = Registry.CurrentUser.CreateSubKey(NonPackagedConsentPath, writable: true);
            if (nonPkgKey is not null)
            {
                string? current = nonPkgKey.GetValue("Value") as string;
                if (!string.Equals(current, "Allow", StringComparison.OrdinalIgnoreCase))
                    nonPkgKey.SetValue("Value", "Allow", RegistryValueKind.String);
            }
        }
        catch
        {
            // Ignore registry write restrictions
        }
    }

    private async Task TryActivateListenerAsync()
    {
        try
        {
            _listener ??= UserNotificationListener.Current;
            var status = _listener.GetAccessStatus();
            if (status != UserNotificationListenerAccessStatus.Allowed)
            {
                status = await _listener.RequestAccessAsync();
            }

            if (status == UserNotificationListenerAccessStatus.Allowed)
            {
                IsAccessGranted = true;
                _retryTimer.Stop();

                if (!_listenerAttached)
                {
                    _listener.NotificationChanged += OnNotificationChanged;
                    _listenerAttached = true;
                }

                await SyncNotificationsAsync();
                if (!_pollTimer.IsEnabled)
                    _pollTimer.Start();
            }
            else
            {
                IsAccessGranted = false;
            }
        }
        catch
        {
            IsAccessGranted = false;
        }
    }

    private void OnNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
    {
        _ = SyncNotificationsAsync();
    }

    public async Task SyncNotificationsAsync()
    {
        if (_listener is null || !IsAccessGranted) return;

        try
        {
            var toastList = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
            var activeIds = new HashSet<uint>();
            var newlyArrived = new List<NotificationItem>();

            foreach (var notif in toastList)
            {
                activeIds.Add(notif.Id);
                if (_seenIds.Contains(notif.Id)) continue;

                _seenIds.Add(notif.Id);
                var parsed = await ParseNotificationAsync(notif);
                if (parsed is not null)
                    newlyArrived.Add(parsed);
            }

            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                for (int i = Items.Count - 1; i >= 0; i--)
                {
                    if (!Items[i].IsSynthetic && !activeIds.Contains(Items[i].Id))
                        Items.RemoveAt(i);
                }

                foreach (var item in newlyArrived.OrderBy(n => n.Timestamp))
                {
                    Items.Insert(0, item);
                    if (_initialSyncDone)
                        NewNotificationReceived?.Invoke(item);
                }
            });

            _initialSyncDone = true;
        }
        catch { }
    }

    public void Dismiss(NotificationItem item)
    {
        Items.Remove(item);
        if (!item.IsSynthetic && _listener is not null && IsAccessGranted)
        {
            try { _listener.RemoveNotification(item.Id); } catch { }
        }
    }

    public void ClearAll()
    {
        var copy = Items.ToList();
        Items.Clear();
        if (_listener is not null && IsAccessGranted)
        {
            foreach (var item in copy.Where(i => !i.IsSynthetic))
            {
                try { _listener.RemoveNotification(item.Id); } catch { }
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

    private static async Task<NotificationItem?> ParseNotificationAsync(UserNotification notif)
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
                    logo = await LoadLogoAsync(logoRef);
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
        catch
        {
            return null;
        }
    }

    private static async Task<BitmapImage?> LoadLogoAsync(RandomAccessStreamReference logoRef)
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
        _pollTimer.Stop();
        _retryTimer.Stop();
        if (_listener is not null && _listenerAttached)
        {
            try { _listener.NotificationChanged -= OnNotificationChanged; } catch { }
            _listenerAttached = false;
        }
    }
}
