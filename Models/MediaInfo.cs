using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace HadIsland.Models;
public sealed class MediaInfo
{
public string Title { get; init; } = "Nothing Playing";
public string Artist { get; init; } = "Add local tracks or play from any app";
public string SourceApp { get; init; } = string.Empty;
public bool IsPlaying { get; init; }
public bool HasSession { get; init; }
public bool IsLocal { get; init; }
public bool CanSeek { get; init; }
public TimeSpan Position { get; init; }
public TimeSpan Duration { get; init; }
public DateTimeOffset PositionUpdatedUtc { get; init; } = DateTimeOffset.UtcNow;
public BitmapImage? Thumbnail { get; init; }
public Color AccentColor { get; init; } = Color.FromRgb(124, 134, 255);
}

public enum MusicLoopMode
{
    Off,
    RepeatAll,
    RepeatOne
}

public sealed class PlaylistTrackItem
{
    public int Index { get; init; }
    public string FilePath { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public bool IsCurrent { get; init; }
    public bool IsPlaying { get; init; }
    public string NumberLabel => $"{Index + 1}.";
}
