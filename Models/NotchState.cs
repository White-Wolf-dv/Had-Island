namespace HadIsland.Models;

public enum NotchState
{
    Closed,
    Compact,
    TransientHud,
    NotificationBanner,
    Expanded
}

public enum ExpandedTab
{
    Media,
    ControlCenter,
    Notifications,
    Shelf,
    Timer,
    Settings
}

public enum ControlSubPanel
{
    None,
    AudioDevices,
    ProjectModes,
    AccessibilityTools
}
