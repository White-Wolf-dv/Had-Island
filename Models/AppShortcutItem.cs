using System.Windows.Media;

namespace HadIsland.Models;

public sealed class AppShortcutItem
{
    public string Name { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
    public ImageSource? Icon { get; init; }
    public bool IsPinned { get; set; }

    public string ActionLabel => IsPinned ? "Pinned" : "+ Add";
}

public sealed class AppShortcutEntry
{
    public string Name { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
}
