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
    Apps,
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
    AccessibilityTools,
    WifiNetworks,
    BluetoothDevices,
    VpnConnections,
    HotspotPanel
}
