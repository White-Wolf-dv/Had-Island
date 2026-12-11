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

public sealed class WifiNetworkItem
{
    public string Ssid { get; init; } = string.Empty;
    public int SignalBars { get; init; }
    public bool IsSecured { get; init; }
    public bool IsConnected { get; init; }
    public bool IsSavedProfile { get; init; }

    public string SignalLabel => SignalBars switch
    {
        >= 4 => "Excellent",
        3 => "Good",
        2 => "Fair",
        1 => "Weak",
        _ => "Saved"
    };

    public string Subtitle => IsConnected
        ? "Connected"
        : (IsSavedProfile ? $"Saved • {SignalLabel}" : (IsSecured ? $"Secured • {SignalLabel}" : $"Open • {SignalLabel}"));

    public string ActionLabel => IsConnected ? "Disconnect" : "Connect";
}

public sealed class BluetoothDeviceItem
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Category { get; init; } = "Device";
    public bool IsConnected { get; init; }
    public bool IsBle { get; init; }

    public string Subtitle => IsConnected ? $"Connected • {Category}" : $"Paired • {Category}";
    public string ActionLabel => IsConnected ? "Disconnect" : "Connect";
}

public sealed class VpnConnectionItem
{
    public string Name { get; init; } = string.Empty;
    public bool IsConnected { get; init; }
    public bool IsBuiltInProfile { get; init; }
    public string Subtitle => IsConnected
        ? (IsBuiltInProfile ? "Connected • Windows VPN" : "Connected • External VPN App")
        : "Disconnected • Windows VPN";
    public string ActionLabel => IsBuiltInProfile
        ? (IsConnected ? "Disconnect" : "Connect")
        : "Active";
}

public sealed class HotspotDetails
{
    public bool IsAvailable { get; init; }
    public bool IsEnabled { get; init; }
    public string StateLabel { get; init; } = "Off";
    public string Ssid { get; init; } = "—";
    public string Password { get; init; } = "—";
    public string BandLabel { get; init; } = "Auto";
    public uint ClientCount { get; init; }
    public uint MaxClientCount { get; init; } = 8;
    public string StatusNote { get; init; } = string.Empty;
}
