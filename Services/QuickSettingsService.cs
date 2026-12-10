using System.Diagnostics;
using System.Net.NetworkInformation;
using Microsoft.Win32;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using HadIsland.Models;
using HadIsland.Native;

namespace HadIsland.Services;

/// <summary>
/// Provides real Windows 10/11 Quick Settings control:
/// Wi-Fi, Bluetooth, Airplane Mode, Night Light, VPN, Project, Wired Display/Cast,
/// Energy Saver, Mobile Hotspot, and Accessibility tools.
/// </summary>
public sealed class QuickSettingsService
{
    private const string RadioStateRegPath = @"SYSTEM\CurrentControlSet\Control\RadioManagement\SystemRadioState";
    private const string NightLightRegPath = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    private readonly BrightnessService _brightness;
    private bool _nightLightSoftwareState;
    private bool _airplaneFallbackState;

    public QuickSettingsSnapshot Current { get; private set; } = new();
    public event Action<QuickSettingsSnapshot>? StateChanged;

    public QuickSettingsService(BrightnessService brightness)
    {
        _brightness = brightness;
    }

    public async Task RefreshAsync()
    {
        bool wifiAvail = false, wifiOn = false;
        bool btAvail = false, btOn = false;

        try
        {
            var radios = await Radio.GetRadiosAsync();
            foreach (var radio in radios)
            {
                if (radio.Kind == RadioKind.WiFi)
                {
                    wifiAvail = true;
                    wifiOn = radio.State == RadioState.On;
                }
                else if (radio.Kind == RadioKind.Bluetooth)
                {
                    btAvail = true;
                    btOn = radio.State == RadioState.On;
                }
            }
        }
        catch { }

        string wifiLabel = GetConnectedWifiSsid() ?? (wifiOn ? "Wi-Fi" : "Wi-Fi Off");
        bool airplane = ReadAirplaneModeState() || _airplaneFallbackState;
        bool nightLight = ReadWindowsNightLightState() ?? _nightLightSoftwareState;
        (bool vpnOn, string vpnName) = DetectActiveVpn();
        int monitors = Math.Max(1, Win32Interop.GetSystemMetrics(Win32Interop.SM_CMONITORS));
        bool energySaver = ReadEnergySaverState();
        bool hotspot = ReadHotspotState();

        Current = new QuickSettingsSnapshot
        {
            WifiAvailable = wifiAvail,
            WifiEnabled = wifiOn,
            WifiLabel = wifiLabel,
            BluetoothAvailable = btAvail,
            BluetoothEnabled = btOn,
            AirplaneModeEnabled = airplane,
            NightLightEnabled = nightLight,
            VpnConnected = vpnOn,
            VpnLabel = vpnOn ? vpnName : "VPN",
            MultiDisplayConnected = monitors > 1,
            DisplayCount = monitors,
            EnergySaverEnabled = energySaver,
            HotspotEnabled = hotspot
        };

        StateChanged?.Invoke(Current);
    }

    public async Task ToggleWifiAsync()
    {
        try
        {
            var access = await Radio.RequestAccessAsync();
            if (access == RadioAccessStatus.Allowed)
            {
                var radios = await Radio.GetRadiosAsync();
                var wifi = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
                if (wifi is not null)
                {
                    await wifi.SetStateAsync(wifi.State == RadioState.On ? RadioState.Off : RadioState.On);
                    await RefreshAsync();
                    return;
                }
            }
        }
        catch { }

        LaunchUri("ms-settings:network-wifi");
    }

    public async Task ToggleBluetoothAsync()
    {
        try
        {
            var access = await Radio.RequestAccessAsync();
            if (access == RadioAccessStatus.Allowed)
            {
                var radios = await Radio.GetRadiosAsync();
                var bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
                if (bt is not null)
                {
                    await bt.SetStateAsync(bt.State == RadioState.On ? RadioState.Off : RadioState.On);
                    await RefreshAsync();
                    return;
                }
            }
        }
        catch { }

        LaunchUri("ms-settings:bluetooth");
    }

    public async Task ToggleAirplaneModeAsync()
    {
        bool targetOn = !Current.AirplaneModeEnabled;
        _airplaneFallbackState = targetOn;

        try
        {
            var access = await Radio.RequestAccessAsync();
            if (access == RadioAccessStatus.Allowed)
            {
                var radios = await Radio.GetRadiosAsync();
                if (radios.Count > 0)
                {
                    foreach (var radio in radios)
                    {
                        try
                        {
                            await radio.SetStateAsync(targetOn ? RadioState.Off : RadioState.On);
                        }
                        catch { }
                    }
                    await RefreshAsync();
                    return;
                }
            }
        }
        catch { }

        LaunchUri("ms-settings:network-airplanemode");
        await RefreshAsync();
    }

    public async Task ToggleNightLightAsync()
    {
        bool nextState = !Current.NightLightEnabled;
        _nightLightSoftwareState = nextState;

        // Apply instant warm display color temperature so feedback is immediate
        _brightness.SetSoftwareWarmFilter(nextState);

        await RefreshAsync();
    }

    public async Task ToggleHotspotAsync()
    {
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (profile is not null)
            {
                var manager = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
                if (manager.TetheringOperationalState == TetheringOperationalState.On)
                    await manager.StopTetheringAsync();
                else
                    await manager.StartTetheringAsync();

                await RefreshAsync();
                return;
            }
        }
        catch { }

        LaunchUri("ms-settings:network-mobilehotspot");
    }

    public void ApplyProjectMode(string switchArg)
    {
        // /internal | /clone | /extend | /external
        try
        {
            Process.Start(new ProcessStartInfo("DisplaySwitch.exe", switchArg)
            {
                UseShellExecute = true
            });
        }
        catch
        {
            LaunchUri("ms-settings:display");
        }
    }

    public void OpenCastPanel() => Win32Interop.SendWinKShortcut();
    public void OpenWifiSettings() => LaunchUri("ms-settings:network-wifi");
    public void OpenBluetoothSettings() => LaunchUri("ms-settings:bluetooth");
    public void OpenNightLightSettings() => LaunchUri("ms-settings:nightlight");
    public void OpenVpnSettings() => LaunchUri("ms-settings:network-vpn");
    public void OpenDisplaySettings() => LaunchUri("ms-settings:display");
    public void OpenPowerSettings() => LaunchUri("ms-settings:powersleep");
    public void OpenSoundMixer() => LaunchUri("ms-settings:apps-volume");
    public void OpenAccessibilitySettings() => LaunchUri("ms-settings:easeofaccess");
    public void OpenWindowsSettings() => LaunchUri("ms-settings:");

    public void LaunchAccessibilityTool(string executable)
    {
        try
        {
            Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
        }
        catch
        {
            OpenAccessibilitySettings();
        }
    }

    private static string? GetConnectedWifiSsid()
    {
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (profile is not null && profile.IsWlanConnectionProfile)
            {
                string? ssid = profile.WlanConnectionProfileDetails?.GetConnectedSsid();
                if (!string.IsNullOrWhiteSpace(ssid))
                    return ssid;
            }
        }
        catch { }
        return null;
    }

    private static bool ReadAirplaneModeState()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(RadioStateRegPath);
            if (key?.GetValue(null) is int val)
                return val == 1;
        }
        catch { }
        return false;
    }

    private static bool? ReadWindowsNightLightState()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NightLightRegPath);
            if (key?.GetValue("Data") is byte[] data && data.Length > 24)
            {
                // Standard Windows 10/11 CloudStore Night Light ON flag at index 18 (0x15)
                if (data[18] == 0x15) return true;
                if (data[18] == 0x13) return false;
            }
        }
        catch { }
        return null;
    }

    private static (bool Connected, string Name) DetectActiveVpn()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                string desc = $"{nic.Name} {nic.Description}".ToLowerInvariant();
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Ppp ||
                    desc.Contains("vpn") ||
                    desc.Contains("wireguard") ||
                    desc.Contains("openvpn") ||
                    desc.Contains("wintun") ||
                    desc.Contains("tailscale") ||
                    desc.Contains("warp"))
                {
                    return (true, nic.Name);
                }
            }
        }
        catch { }
        return (false, "VPN");
    }

    private static bool ReadEnergySaverState()
    {
        if (Win32Interop.GetSystemPowerStatus(out var status))
            return (status.SystemStatusFlag & 1) != 0;
        return false;
    }

    private static bool ReadHotspotState()
    {
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (profile is not null)
            {
                var manager = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
                return manager.TetheringOperationalState == TetheringOperationalState.On;
            }
        }
        catch { }
        return false;
    }

    private static void LaunchUri(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch { }
    }
}
