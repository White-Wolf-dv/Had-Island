namespace HadIsland.Models;

public sealed class AppSettings
{
    public bool UseLiquidGlass { get; set; } = false;
    public string AccentColorName { get; set; } = "Violet";
    public bool AutoHideInFullscreen { get; set; } = true;
    public bool OpenOnHover { get; set; } = true;
    public bool LaunchAtStartup { get; set; } = false;
    public bool ShowAudioVisualizer { get; set; } = true;
    public bool ShowVolumeHud { get; set; } = true;
    public bool ShowNotificationBanners { get; set; } = true;
    public int HoverOpenDelayMs { get; set; } = 130;
    public double ClosedWidth { get; set; } = 196;
    public double ClosedHeight { get; set; } = 32;
}
