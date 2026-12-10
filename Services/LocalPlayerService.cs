using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.Wave;
using HadIsland.Models;

namespace HadIsland.Services;

/// <summary>
/// Standalone, independent local music player powered by NAudio.
/// Plays MP3, WAV, FLAC, M4A, AAC, WMA, and AIFF directly inside the Dynamic Island
/// without requiring Windows Media Player or any external application.
/// </summary>
public sealed class LocalPlayerService : IDisposable
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".wma", ".aiff", ".aif"
    };

    private readonly string _playlistPath;
    private readonly List<string> _playlist = [];
    private readonly object _audioLock = new();

    private WaveOutEvent? _outputDevice;
    private WaveStream? _reader;
    private int _currentIndex = -1;
    private bool _suppressAutoNext;
    private bool _disposed;

    public IReadOnlyList<string> Playlist => _playlist;
    public int CurrentIndex => _currentIndex;
    public bool HasTracks => _playlist.Count > 0;
    public bool IsPlaying => _outputDevice?.PlaybackState == PlaybackState.Playing;
    public MediaInfo Current { get; private set; } = new() { IsLocal = true };

    public event Action<MediaInfo>? MediaChanged;

    public LocalPlayerService()
    {
        string appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HadIsland");
        Directory.CreateDirectory(appDir);
        _playlistPath = Path.Combine(appDir, "playlist.json");
        LoadPlaylist();
    }

    public static bool IsSupportedAudioFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        return SupportedExtensions.Contains(Path.GetExtension(path));
    }

    public int AddFiles(IEnumerable<string> paths, bool autoPlayFirstAdded = true)
    {
        int firstAddedIndex = -1;
        int addedCount = 0;

        foreach (string rawPath in paths)
        {
            if (Directory.Exists(rawPath))
            {
                try
                {
                    foreach (string file in Directory.EnumerateFiles(rawPath, "*.*", SearchOption.AllDirectories))
                    {
                        if (TryAddSingleFile(file, out int idx))
                        {
                            if (firstAddedIndex < 0) firstAddedIndex = idx;
                            addedCount++;
                        }
                    }
                }
                catch { }
            }
            else if (TryAddSingleFile(rawPath, out int idx))
            {
                if (firstAddedIndex < 0) firstAddedIndex = idx;
                addedCount++;
            }
        }

        if (addedCount > 0)
        {
            SavePlaylist();
            if (autoPlayFirstAdded && firstAddedIndex >= 0)
            {
                PlayIndex(firstAddedIndex);
            }
            else if (_currentIndex < 0 && _playlist.Count > 0)
            {
                LoadTrackMetadataOnly(0);
            }
        }
        else if (autoPlayFirstAdded)
        {
            // If user picked an already-queued file, jump straight to it
            string? firstValid = paths.FirstOrDefault(IsSupportedAudioFile);
            if (firstValid is not null)
            {
                int existingIdx = _playlist.FindIndex(p => string.Equals(p, firstValid, StringComparison.OrdinalIgnoreCase));
                if (existingIdx >= 0)
                    PlayIndex(existingIdx);
            }
        }

        return addedCount;
    }

    private bool TryAddSingleFile(string path, out int index)
    {
        index = -1;
        if (!IsSupportedAudioFile(path)) return false;
        if (_playlist.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)))
            return false;

        _playlist.Add(path);
        index = _playlist.Count - 1;
        return true;
    }

    public void ClearPlaylist()
    {
        StopInternal();
        _playlist.Clear();
        _currentIndex = -1;
        SavePlaylist();

        Current = new MediaInfo
        {
            IsLocal = true,
            HasSession = false,
            Title = "No Local Tracks",
            Artist = "Click + or drop MP3/WAV/FLAC files here",
            SourceApp = "Local Player"
        };
        MediaChanged?.Invoke(Current);
    }

    public void PlayIndex(int index)
    {
        if (_playlist.Count == 0) return;
        index = ((index % _playlist.Count) + _playlist.Count) % _playlist.Count;
        string path = _playlist[index];

        if (!File.Exists(path))
        {
            _playlist.RemoveAt(index);
            SavePlaylist();
            if (_playlist.Count > 0) PlayIndex(index);
            else ClearPlaylist();
            return;
        }

        lock (_audioLock)
        {
            StopInternal();

            try
            {
                _reader = OpenWaveStream(path);
                _outputDevice = new WaveOutEvent { DesiredLatency = 120 };
                _outputDevice.PlaybackStopped += OnPlaybackStopped;
                _outputDevice.Init(_reader);
                _outputDevice.Play();
                _currentIndex = index;
            }
            catch
            {
                StopInternal();
                return;
            }
        }

        PublishState(path, isPlaying: true);
    }

    public void TogglePlayPause()
    {
        if (_playlist.Count == 0) return;

        lock (_audioLock)
        {
            if (_outputDevice is null || _reader is null)
            {
                int target = _currentIndex >= 0 ? _currentIndex : 0;
                PlayIndex(target);
                return;
            }

            if (_outputDevice.PlaybackState == PlaybackState.Playing)
            {
                _outputDevice.Pause();
                PublishState(_playlist[_currentIndex], isPlaying: false);
            }
            else
            {
                _outputDevice.Play();
                PublishState(_playlist[_currentIndex], isPlaying: true);
            }
        }
    }

    public void Pause()
    {
        lock (_audioLock)
        {
            if (_outputDevice?.PlaybackState == PlaybackState.Playing)
            {
                _outputDevice.Pause();
                if (_currentIndex >= 0 && _currentIndex < _playlist.Count)
                    PublishState(_playlist[_currentIndex], isPlaying: false);
            }
        }
    }

    public void NextTrack()
    {
        if (_playlist.Count == 0) return;
        PlayIndex(_currentIndex + 1);
    }

    public void PreviousTrack()
    {
        if (_playlist.Count == 0) return;

        // Restart track if more than 3 seconds in
        var (pos, _) = GetLiveTimeline();
        if (pos.TotalSeconds > 3.0 && _currentIndex >= 0)
        {
            Seek(TimeSpan.Zero);
            return;
        }

        PlayIndex(_currentIndex - 1);
    }

    public void Seek(TimeSpan position)
    {
        lock (_audioLock)
        {
            if (_reader is null) return;
            try
            {
                var clamped = TimeSpan.FromSeconds(Math.Clamp(position.TotalSeconds, 0, Math.Max(0, _reader.TotalTime.TotalSeconds - 0.1)));
                _reader.CurrentTime = clamped;
            }
            catch { }
        }

        if (_currentIndex >= 0 && _currentIndex < _playlist.Count)
            PublishState(_playlist[_currentIndex], IsPlaying);
    }

    public (TimeSpan Position, TimeSpan Duration) GetLiveTimeline()
    {
        lock (_audioLock)
        {
            if (_reader is null)
                return (Current.Position, Current.Duration);

            try
            {
                return (_reader.CurrentTime, _reader.TotalTime);
            }
            catch
            {
                return (Current.Position, Current.Duration);
            }
        }
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (_disposed || _suppressAutoNext) return;

        // Auto-advance only when track naturally reached the end
        bool reachedEnd = false;
        lock (_audioLock)
        {
            if (_reader is not null && _reader.TotalTime.TotalSeconds > 0)
            {
                reachedEnd = (_reader.TotalTime - _reader.CurrentTime).TotalSeconds <= 1.2;
            }
        }

        if (reachedEnd && _playlist.Count > 0)
        {
            PlayIndex(_currentIndex + 1);
        }
    }

    private void LoadTrackMetadataOnly(int index)
    {
        if (index < 0 || index >= _playlist.Count) return;
        _currentIndex = index;
        string path = _playlist[index];
        TimeSpan dur = TimeSpan.Zero;
        try
        {
            using var stream = OpenWaveStream(path);
            dur = stream.TotalTime;
        }
        catch { }

        PublishState(path, isPlaying: false, durationOverride: dur);
    }

    private void PublishState(string filePath, bool isPlaying, TimeSpan? durationOverride = null)
    {
        var (title, artist, art) = ReadTrackMetadata(filePath);
        Color accent = art is not null ? ExtractVibrantAccent(art) : Color.FromRgb(124, 134, 255);

        TimeSpan pos = TimeSpan.Zero;
        TimeSpan dur = durationOverride ?? TimeSpan.Zero;
        lock (_audioLock)
        {
            if (_reader is not null)
            {
                try
                {
                    pos = _reader.CurrentTime;
                    dur = _reader.TotalTime;
                }
                catch { }
            }
        }

        Current = new MediaInfo
        {
            HasSession = true,
            IsLocal = true,
            CanSeek = true,
            IsPlaying = isPlaying,
            Title = title,
            Artist = artist,
            SourceApp = $"Local • {_currentIndex + 1}/{_playlist.Count}",
            Position = pos,
            Duration = dur,
            PositionUpdatedUtc = DateTimeOffset.UtcNow,
            Thumbnail = art,
            AccentColor = accent
        };

        MediaChanged?.Invoke(Current);
    }

    private static WaveStream OpenWaveStream(string path)
    {
        try
        {
            return new AudioFileReader(path);
        }
        catch
        {
            return new MediaFoundationReader(path);
        }
    }

    private void StopInternal()
    {
        _suppressAutoNext = true;
        try
        {
            if (_outputDevice is not null)
            {
                _outputDevice.PlaybackStopped -= OnPlaybackStopped;
                _outputDevice.Stop();
                _outputDevice.Dispose();
                _outputDevice = null;
            }

            if (_reader is not null)
            {
                _reader.Dispose();
                _reader = null;
            }
        }
        catch { }
        finally
        {
            _suppressAutoNext = false;
        }
    }

    private void LoadPlaylist()
    {
        try
        {
            if (!File.Exists(_playlistPath)) return;
            var saved = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_playlistPath));
            if (saved is null) return;

            foreach (string path in saved)
            {
                if (IsSupportedAudioFile(path))
                    _playlist.Add(path);
            }

            if (_playlist.Count > 0)
            {
                LoadTrackMetadataOnly(0);
            }
        }
        catch { }
    }

    private void SavePlaylist()
    {
        try
        {
            File.WriteAllText(_playlistPath, JsonSerializer.Serialize(_playlist));
        }
        catch { }
    }

    // =========================================================================
    // Pure C# ID3v2 Tag & Embedded Cover Art Reader (Zero Extra Dependencies)
    // =========================================================================

    private static (string Title, string Artist, BitmapImage? Art) ReadTrackMetadata(string filePath)
    {
        string? title = null;
        string? artist = null;
        BitmapImage? cover = null;

        try
        {
            if (Path.GetExtension(filePath).Equals(".mp3", StringComparison.OrdinalIgnoreCase))
            {
                ParseId3v2(filePath, out title, out artist, out cover);
            }
        }
        catch { }

        // Fallback to clean filename parsing ("Artist - Song Title.mp3")
        string fileName = Path.GetFileNameWithoutExtension(filePath);
        if (string.IsNullOrWhiteSpace(title))
        {
            int dash = fileName.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0 && dash + 3 < fileName.Length)
            {
                artist ??= fileName[..dash].Trim();
                title = fileName[(dash + 3)..].Trim();
            }
            else
            {
                title = fileName;
            }
        }

        if (string.IsNullOrWhiteSpace(artist))
            artist = "Local Audio";

        return (title, artist, cover);
    }

    private static void ParseId3v2(string path, out string? title, out string? artist, out BitmapImage? cover)
    {
        title = null;
        artist = null;
        cover = null;

        using var fs = File.OpenRead(path);
        byte[] header = new byte[10];
        if (fs.Read(header, 0, 10) < 10) return;
        if (header[0] != 'I' || header[1] != 'D' || header[2] != '3') return;

        byte version = header[3]; // 3 = ID3v2.3, 4 = ID3v2.4
        if (version < 3 || version > 4) return;

        int tagSize = ((header[6] & 0x7F) << 21) | ((header[7] & 0x7F) << 14) | ((header[8] & 0x7F) << 7) | (header[9] & 0x7F);
        int maxRead = Math.Min(tagSize, 4_000_000);
        byte[] data = new byte[maxRead];
        int bytesRead = fs.Read(data, 0, maxRead);

        int offset = 0;
        while (offset + 10 < bytesRead)
        {
            if (data[offset] == 0) break;

            string frameId = Encoding.ASCII.GetString(data, offset, 4);
            int frameSize = version == 4
                ? ((data[offset + 4] & 0x7F) << 21) | ((data[offset + 5] & 0x7F) << 14) | ((data[offset + 6] & 0x7F) << 7) | (data[offset + 7] & 0x7F)
                : (data[offset + 4] << 24) | (data[offset + 5] << 16) | (data[offset + 6] << 8) | data[offset + 7];

            offset += 10;
            if (frameSize <= 0 || offset + frameSize > bytesRead) break;

            if (frameId == "TIT2" && title is null)
                title = DecodeId3Text(data, offset, frameSize);
            else if (frameId == "TPE1" && artist is null)
                artist = DecodeId3Text(data, offset, frameSize);
            else if (frameId == "APIC" && cover is null)
                cover = DecodeId3Picture(data, offset, frameSize);

            offset += frameSize;
            if (title is not null && artist is not null && cover is not null) break;
        }
    }

    private static string? DecodeId3Text(byte[] data, int offset, int length)
    {
        if (length <= 1) return null;
        byte enc = data[offset];
        int start = offset + 1;
        int len = length - 1;

        string raw = enc switch
        {
            1 => DecodeUtf16WithBom(data, start, len),
            2 => Encoding.BigEndianUnicode.GetString(data, start, len),
            3 => Encoding.UTF8.GetString(data, start, len),
            _ => Encoding.Latin1.GetString(data, start, len)
        };

        return raw.Trim('\0', ' ');
    }

    private static string DecodeUtf16WithBom(byte[] data, int start, int len)
    {
        if (len >= 2 && data[start] == 0xFE && data[start + 1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(data, start + 2, len - 2);
        if (len >= 2 && data[start] == 0xFF && data[start + 1] == 0xFE)
            return Encoding.Unicode.GetString(data, start + 2, len - 2);
        return Encoding.Unicode.GetString(data, start, len);
    }

    private static BitmapImage? DecodeId3Picture(byte[] data, int offset, int length)
    {
        try
        {
            if (length < 16) return null;
            byte enc = data[offset];
            int pos = offset + 1;
            int end = offset + length;

            // Skip MIME type (null-terminated ASCII)
            while (pos < end && data[pos] != 0) pos++;
            pos++; // null
            pos++; // picture type byte

            // Skip description (null-terminated according to text encoding)
            if (enc == 1 || enc == 2)
            {
                while (pos + 1 < end && !(data[pos] == 0 && data[pos + 1] == 0)) pos += 2;
                pos += 2;
            }
            else
            {
                while (pos < end && data[pos] != 0) pos++;
                pos++;
            }

            if (pos >= end) return null;

            using var ms = new MemoryStream(data, pos, end - pos);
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

    public void Dispose()
    {
        _disposed = true;
        StopInternal();
    }
}
