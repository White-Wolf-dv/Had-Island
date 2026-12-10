namespace HadIsland.Models;

public sealed class QuickSettingsSnapshot
{
    public bool WifiAvailable { get; init; }
    public bool WifiEnabled { get; init; }
    public string WifiLabel { get; init; } = "Wi-Fi";

    public bool BluetoothAvailable { get; init; }
    public bool BluetoothEnabled { get; init; }

    public bool AirplaneModeEnabled { get; init; }
    public bool NightLightEnabled { get; init; }

    public bool VpnConnected { get; init; }
    public string VpnLabel { get; init; } = "VPN";

    public bool MultiDisplayConnected { get; init; }
    public int DisplayCount { get; init; } = 1;

    public bool EnergySaverEnabled { get; init; }
    public bool HotspotEnabled { get; init; }
}

public sealed class AudioOutputDeviceInfo
{
    public string Id { get; init; } = string.Empty;
    public string FriendlyName { get; init; } = string.Empty;
    public bool IsDefault { get; init; }
}
