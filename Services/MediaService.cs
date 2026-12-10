using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;
using HadIsland.Models;

namespace HadIsland.Services;

/// <summary>
/// Connects to Windows Global System Media Transport Controls (GSMTC).
/// Scans all active sessions (Spotify, Chrome, Edge, VLC, Apple Music, etc.)
/// to prioritize any actively playing player and provides smooth real-time timeline extrapolation.
/// </summary>
public sealed class MediaService : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    public MediaInfo Current { get; private set; } = new();
    public event Action<MediaInfo>? MediaChanged;

    public async Task InitializeAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            _manager.SessionsChanged += OnSessionsChanged;

            AttachSession(SelectBestSession());
            await RefreshAsync();
        }
        catch { }
    }

    private GlobalSystemMediaTransportControlsSession? SelectBestSession()
    {
        if (_manager is null) return null;
        try
        {
            var sessions = _manager.GetSessions();
            // Prefer any session that is actively playing right now
            foreach (var s in sessions)
            {
                try
                {
                    if (s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        return s;
                }
                catch { }
            }
        }
        catch { }

        return _manager.GetCurrentSession();
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        AttachSession(SelectBestSession());
        _ = RefreshAsync();
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        AttachSession(SelectBestSession());
        _ = RefreshAsync();
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (ReferenceEquals(_currentSession, session)) return;

        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            _currentSession.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
        }

        _currentSession = session;

        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
            _currentSession.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => _ = RefreshAsync();
    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => _ = RefreshAsync();
    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) => _ = RefreshAsync();

    public async Task RefreshAsync()
    {
        if (!await _refreshLock.WaitAsync(0)) return;

        try
        {
            var best = SelectBestSession();
            AttachSession(best);

            var session = _currentSession;
            if (session is null)
            {
                Current = new MediaInfo();
                MediaChanged?.Invoke(Current);
                return;
            }

            var props = await session.TryGetMediaPropertiesAsync();
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();

            bool isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            string title = string.IsNullOrWhiteSpace(props?.Title) ? "Now Playing" : props.Title;
            string artist = string.IsNullOrWhiteSpace(props?.Artist) ? (props?.AlbumTitle ?? "System Media") : props.Artist;

            BitmapImage? thumb = null;
            Color accent = Color.FromRgb(124, 134, 255);

            if (props?.Thumbnail is not null)
            {
                thumb = await LoadThumbnailAsync(props.Thumbnail);
                if (thumb is not null)
                    accent = ExtractVibrantAccent(thumb);
            }

            TimeSpan rawPos = timeline?.Position ?? TimeSpan.Zero;
            TimeSpan duration = timeline?.EndTime ?? TimeSpan.Zero;
            DateTimeOffset updatedUtc = (timeline is not null && timeline.LastUpdatedTime.Year > 2000)
                ? timeline.LastUpdatedTime.ToUniversalTime()
                : DateTimeOffset.UtcNow;

            Current = new MediaInfo
            {
                HasSession = true,
                IsLocal = false,
                CanSeek = playback?.Controls?.IsPlaybackPositionEnabled ?? false,
                IsPlaying = isPlaying,
                Title = title,
                Artist = artist,
                SourceApp = CleanAppId(session.SourceAppUserModelId),
                Position = rawPos,
                Duration = duration,
                PositionUpdatedUtc = updatedUtc,
                Thumbnail = thumb,
                AccentColor = accent
            };

            MediaChanged?.Invoke(Current);
        }
        catch { }
        finally
        {
            _refreshLock.Release();
        }
    }

    public (TimeSpan Position, TimeSpan Duration) GetLiveTimeline()
    {
        var info = Current;
        if (!info.HasSession) return (TimeSpan.Zero, TimeSpan.Zero);

        TimeSpan pos = info.Position;
        if (info.IsPlaying)
        {
            TimeSpan elapsed = DateTimeOffset.UtcNow - info.PositionUpdatedUtc;
            if (elapsed > TimeSpan.Zero)
                pos += elapsed;
        }

        if (info.Duration > TimeSpan.Zero && pos > info.Duration)
            pos = info.Duration;

        if (pos < TimeSpan.Zero)
            pos = TimeSpan.Zero;

        return (pos, info.Duration);
    }

    public async Task TogglePlayPauseAsync()
    {
        try { if (_currentSession is not null) await _currentSession.TryTogglePlayPauseAsync(); } catch { }
    }

    public async Task NextTrackAsync()
    {
        try { if (_currentSession is not null) await _currentSession.TrySkipNextAsync(); } catch { }
    }

    public async Task PreviousTrackAsync()
    {
        try { if (_currentSession is not null) await _currentSession.TrySkipPreviousAsync(); } catch { }
    }

    public async Task SeekAsync(TimeSpan position)
    {
        try
        {
            if (_currentSession is not null)
            {
                await _currentSession.TryChangePlaybackPositionAsync(position.Ticks);
                await RefreshAsync();
            }
        }
        catch { }
    }

    private static async Task<BitmapImage?> LoadThumbnailAsync(IRandomAccessStreamReference thumbRef)
    {
        try
        {
            using var stream = await thumbRef.OpenReadAsync();
            uint size = (uint)Math.Min(stream.Size, 8_000_000);
            if (size == 0) return null;

            byte[] buffer = new byte[size];
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync(size);
            reader.ReadBytes(buffer);

            using var ms = new MemoryStream(buffer);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 160;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private static Color ExtractVibrantAccent(BitmapSource source)
    {
        try
        {
            var formatted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int w = formatted.PixelWidth;
            int h = formatted.PixelHeight;
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            formatted.CopyPixels(pixels, stride, 0);

            long sumR = 0, sumG = 0, sumB = 0, count = 0;
            int stepY = Math.Max(1, h / 16);
            int stepX = Math.Max(1, w / 16);

            for (int y = 0; y < h; y += stepY)
            {
                for (int x = 0; x < w; x += stepX)
                {
                    int idx = (y * stride) + (x * 4);
                    byte b = pixels[idx];
                    byte g = pixels[idx + 1];
                    byte r = pixels[idx + 2];

                    int max = Math.Max(r, Math.Max(g, b));
                    int min = Math.Min(r, Math.Min(g, b));
                    if (max > 55 && (max - min) > 25)
                    {
                        sumR += r;
                        sumG += g;
                        sumB += b;
                        count++;
                    }
                }
            }

            if (count == 0) return Color.FromRgb(124, 134, 255);

            return Color.FromRgb(
                (byte)Math.Clamp(sumR / count + 28, 70, 255),
                (byte)Math.Clamp(sumG / count + 28, 70, 255),
                (byte)Math.Clamp(sumB / count + 28, 70, 255));
        }
        catch { return Color.FromRgb(124, 134, 255); }
    }

    private static string CleanAppId(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return "Media";
        string cleaned = appId.Split('!')[0];
        if (cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[..^4];
        int lastDot = cleaned.LastIndexOf('.');
        if (lastDot >= 0 && lastDot < cleaned.Length - 1)
            cleaned = cleaned[(lastDot + 1)..];
        return cleaned;
    }

    public void Dispose()
    {
        AttachSession(null);
        if (_manager is not null)
        {
            _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            _manager.SessionsChanged -= OnSessionsChanged;
        }
        _refreshLock.Dispose();
    }
}
