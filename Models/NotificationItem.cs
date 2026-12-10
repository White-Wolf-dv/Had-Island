using System.Windows.Media.Imaging;

namespace HadIsland.Models;

public sealed class NotificationItem
{
    public uint Id { get; init; }
    public string AppName { get; init; } = "Windows";
    public string Title { get; init; } = string.Empty;
    public string Body { get; init; } = string.Empty;
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public string TimeLabel => Timestamp.ToString("HH:mm");
    public BitmapImage? AppIcon { get; init; }
    public bool IsSynthetic { get; init; }
}
