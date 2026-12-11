using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using Windows.Security.Credentials;
using HadIsland.Models;
using HadIsland.Native;

namespace HadIsland.Services;

/// <summary>
/// Provides real Windows 10/11 Quick Settings control AND inline management panels:
/// Wi-Fi networks, Bluetooth paired devices, VPN connections, Mobile Hotspot details,
/// Airplane Mode, Night Light, Project, Wired Display/Cast, and Accessibility tools.
/// </summary>
public sealed partial class QuickSettingsService
{
    private const string RadioStateRegPath = @"SYSTEM\CurrentControlSet\Control\RadioManagement\SystemRadioState";
    private const string NightLightRegPath = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    private readonly BrightnessService _brightness;
    private bool _nightLightSoftwareState;
    private bool _airplaneFallbackState;
    private WiFiAdapter? _cachedWifiAdapter;

    public QuickSettingsSnapshot Current { get; private set; } = new();
    public event Action<QuickSettingsSnapshot>? StateChanged;

    [GeneratedRegex(@"^\s*All User Profile\s*:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex NetshProfileRegex();

    [GeneratedRegex(@"^\s*SSID\s+\d+\s*:\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex NetshSsidRegex();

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

    // =========================================================================
    // Radio Toggles (Inline — never unexpectedly opens Windows Settings)
    // =========================================================================

    public async Task<bool> ToggleWifiAsync()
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
                    return true;
                }
            }
        }
        catch { }

        await RefreshAsync();
        return false;
    }

    public async Task<bool> ToggleBluetoothAsync()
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
                    return true;
                }
            }
        }
        catch { }

        await RefreshAsync();
        return false;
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
                        try { await radio.SetStateAsync(targetOn ? RadioState.Off : RadioState.On); } catch { }
                    }
                    await RefreshAsync();
                    return;
                }
            }
        }
        catch { }

        await RefreshAsync();
    }

    public async Task ToggleNightLightAsync()
    {
        bool nextState = !Current.NightLightEnabled;
        _nightLightSoftwareState = nextState;
        _brightness.SetSoftwareWarmFilter(nextState);
        await RefreshAsync();
    }

    // =========================================================================
    // Inline Panel 1: Wi-Fi Networks (Scan, List, Connect, Disconnect)
    // =========================================================================

    public async Task<(List<WifiNetworkItem> Networks, string StatusNote)> GetWifiNetworksAsync(bool triggerScan = true)
    {
        var results = new Dictionary<string, WifiNetworkItem>(StringComparer.OrdinalIgnoreCase);
        string? connectedSsid = GetConnectedWifiSsid();
        var savedProfiles = await GetSavedWifiProfilesAsync();
        string note = string.Empty;

        // 1. Try WinRT WiFiAdapter for live nearby networks + signal strength
        try
        {
            var access = await WiFiAdapter.RequestAccessAsync();
            if (access == WiFiAccessStatus.Allowed)
            {
                if (_cachedWifiAdapter is null)
                {
                    var adapters = await WiFiAdapter.FindAllAdaptersAsync();
                    _cachedWifiAdapter = adapters.FirstOrDefault();
                }

                if (_cachedWifiAdapter is not null)
                {
                    if (triggerScan)
                    {
                        try { await _cachedWifiAdapter.ScanAsync(); } catch { }
                    }

                    foreach (var net in _cachedWifiAdapter.NetworkReport.AvailableNetworks)
                    {
                        string ssid = net.Ssid?.Trim() ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(ssid)) continue;

                        bool isConnected = string.Equals(ssid, connectedSsid, StringComparison.OrdinalIgnoreCase);
                        bool isSaved = savedProfiles.Contains(ssid);
                        bool isSecured = net.SecuritySettings.NetworkAuthenticationType != NetworkAuthenticationType.None &&
                                         net.SecuritySettings.NetworkAuthenticationType != NetworkAuthenticationType.Open80211;

                        if (!results.TryGetValue(ssid, out var existing) || net.SignalBars > existing.SignalBars)
                        {
                            results[ssid] = new WifiNetworkItem
                            {
                                Ssid = ssid,
                                SignalBars = net.SignalBars,
                                IsSecured = isSecured,
                                IsConnected = isConnected,
                                IsSavedProfile = isSaved
                            };
                        }
                    }
                }
            }
        }
        catch { }

        // 2. Fallback to netsh nearby scan if WinRT returned nothing
        if (results.Count == 0 && Current.WifiEnabled)
        {
            try
            {
                string netshOut = await RunHiddenProcessAsync("netsh", "wlan show networks mode=bssid");
                foreach (Match m in NetshSsidRegex().Matches(netshOut))
                {
                    string ssid = m.Groups[1].Value.Trim();
                    if (string.IsNullOrWhiteSpace(ssid) || results.ContainsKey(ssid)) continue;

                    results[ssid] = new WifiNetworkItem
                    {
                        Ssid = ssid,
                        SignalBars = 3,
                        IsSecured = true,
                        IsConnected = string.Equals(ssid, connectedSsid, StringComparison.OrdinalIgnoreCase),
                        IsSavedProfile = savedProfiles.Contains(ssid)
                    };
                }
            }
            catch { }
        }

        // 3. Always merge saved profiles (works even when Windows Location privacy blocks live scanning)
        if (!string.IsNullOrWhiteSpace(connectedSsid) && !results.ContainsKey(connectedSsid))
        {
            results[connectedSsid] = new WifiNetworkItem
            {
                Ssid = connectedSsid,
                SignalBars = 4,
                IsSecured = true,
                IsConnected = true,
                IsSavedProfile = true
            };
        }

        foreach (string profile in savedProfiles)
        {
            if (!results.ContainsKey(profile))
            {
                results[profile] = new WifiNetworkItem
                {
                    Ssid = profile,
                    SignalBars = 0,
                    IsSecured = true,
                    IsConnected = string.Equals(profile, connectedSsid, StringComparison.OrdinalIgnoreCase),
                    IsSavedProfile = true
                };
            }
        }

        if (!Current.WifiAvailable)
            note = "No Wi-Fi adapter detected on this PC.";
        else if (!Current.WifiEnabled)
            note = "Wi-Fi is turned off. Turn it on to connect.";
        else if (results.Count == 0)
            note = "No networks found. Click Refresh to scan again.";

        var ordered = results.Values
            .OrderByDescending(n => n.IsConnected)
            .ThenByDescending(n => n.SignalBars)
            .ThenByDescending(n => n.IsSavedProfile)
            .ThenBy(n => n.Ssid, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return (ordered, note);
    }

    public async Task<(bool Success, string Message)> ConnectWifiAsync(WifiNetworkItem item, string? password = null)
    {
        try
        {
            // Case 1: Saved profile & no new password -> connect directly via Windows profile
            if (item.IsSavedProfile && string.IsNullOrWhiteSpace(password))
            {
                string output = await RunHiddenProcessAsync("netsh", $"wlan connect name=\"{EscapeArg(item.Ssid)}\"");
                await Task.Delay(700);
                await RefreshAsync();
                bool ok = string.Equals(GetConnectedWifiSsid(), item.Ssid, StringComparison.OrdinalIgnoreCase) ||
                          output.Contains("successfully", StringComparison.OrdinalIgnoreCase);
                return (ok, ok ? $"Connected to {item.Ssid}" : "Connecting...");
            }

            // Case 2: WinRT WiFiAdapter connect (open or newly entered password)
            if (_cachedWifiAdapter is null)
            {
                var access = await WiFiAdapter.RequestAccessAsync();
                if (access == WiFiAccessStatus.Allowed)
                {
                    var adapters = await WiFiAdapter.FindAllAdaptersAsync();
                    _cachedWifiAdapter = adapters.FirstOrDefault();
                }
            }

            if (_cachedWifiAdapter is not null)
            {
                var target = _cachedWifiAdapter.NetworkReport.AvailableNetworks
                    .FirstOrDefault(n => string.Equals(n.Ssid, item.Ssid, StringComparison.OrdinalIgnoreCase));

                if (target is not null)
                {
                    WiFiConnectionResult res = string.IsNullOrEmpty(password)
                        ? await _cachedWifiAdapter.ConnectAsync(target, WiFiReconnectionKind.Automatic)
                        : await _cachedWifiAdapter.ConnectAsync(target, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });

                    await RefreshAsync();
                    return res.ConnectionStatus == WiFiConnectionStatus.Success
                        ? (true, $"Connected to {item.Ssid}")
                        : (false, $"Failed: {res.ConnectionStatus}");
                }
            }

            // Fallback netsh attempt
            await RunHiddenProcessAsync("netsh", $"wlan connect name=\"{EscapeArg(item.Ssid)}\"");
            await Task.Delay(600);
            await RefreshAsync();
            return (true, $"Connecting to {item.Ssid}...");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task DisconnectWifiAsync()
    {
        try
        {
            _cachedWifiAdapter?.Disconnect();
        }
        catch { }

        await RunHiddenProcessAsync("netsh", "wlan disconnect");
        await Task.Delay(350);
        await RefreshAsync();
    }

    private static async Task<HashSet<string>> GetSavedWifiProfilesAsync()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string output = await RunHiddenProcessAsync("netsh", "wlan show profiles");
            foreach (Match m in NetshProfileRegex().Matches(output))
            {
                string name = m.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                    set.Add(name);
            }
        }
        catch { }
        return set;
    }

    // =========================================================================
    // Inline Panel 2: Bluetooth Devices (Paired List, Connect & Disconnect)
    // =========================================================================

    public async Task<(List<BluetoothDeviceItem> Devices, string StatusNote)> GetBluetoothDevicesAsync()
    {
        var map = new Dictionary<string, BluetoothDeviceItem>(StringComparer.OrdinalIgnoreCase);

        if (!Current.BluetoothAvailable)
            return ([], "No Bluetooth adapter detected on this PC.");

        if (!Current.BluetoothEnabled)
            return ([], "Bluetooth is turned off. Turn it on to see devices.");

        string[] props =
        [
            "System.Devices.Aep.IsConnected",
            "System.Devices.Aep.Category",
            "System.Devices.Aep.DeviceAddress"
        ];

        // 1. Classic paired Bluetooth devices (headphones, speakers, controllers, etc.)
        try
        {
            string classicSelector = BluetoothDevice.GetDeviceSelectorFromPairingState(true);
            var devices = await DeviceInformation.FindAllAsync(classicSelector, props);
            foreach (var d in devices)
            {
                if (string.IsNullOrWhiteSpace(d.Name)) continue;
                bool connected = d.Properties.TryGetValue("System.Devices.Aep.IsConnected", out var c) && c is true;
                string cat = ParseBluetoothCategory(d.Properties.TryGetValue("System.Devices.Aep.Category", out var catObj) ? catObj : null);

                map[d.Name] = new BluetoothDeviceItem
                {
                    Id = d.Id,
                    Name = d.Name,
                    Category = cat,
                    IsConnected = connected,
                    IsBle = false
                };
            }
        }
        catch { }

        // 2. Paired Bluetooth LE devices (mice, keyboards, earbuds, trackers)
        try
        {
            string bleSelector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
            var bleDevices = await DeviceInformation.FindAllAsync(bleSelector, props);
            foreach (var d in bleDevices)
            {
                if (string.IsNullOrWhiteSpace(d.Name)) continue;
                bool connected = d.Properties.TryGetValue("System.Devices.Aep.IsConnected", out var c) && c is true;
                string cat = ParseBluetoothCategory(d.Properties.TryGetValue("System.Devices.Aep.Category", out var catObj) ? catObj : null);

                if (!map.TryGetValue(d.Name, out var existing) || (connected && !existing.IsConnected))
                {
                    map[d.Name] = new BluetoothDeviceItem
                    {
                        Id = d.Id,
                        Name = d.Name,
                        Category = cat,
                        IsConnected = connected,
                        IsBle = true
                    };
                }
            }
        }
        catch { }

        var list = map.Values
            .OrderByDescending(x => x.IsConnected)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        string note = list.Count == 0 ? "No paired Bluetooth devices found." : string.Empty;
        return (list, note);
    }

    public async Task<(bool Success, string Message)> ToggleBluetoothDeviceAsync(BluetoothDeviceItem device)
    {
        try
        {
            if (device.IsConnected)
            {
                // Clean kernel ACL link disconnect via IOCTL_BTH_DISCONNECT_DEVICE (preserves pairing & drivers)
                ulong btAddr = 0;
                if (device.IsBle)
                {
                    using var ble = await BluetoothLEDevice.FromIdAsync(device.Id);
                    if (ble is not null) btAddr = ble.BluetoothAddress;
                }
                else
                {
                    using var bt = await BluetoothDevice.FromIdAsync(device.Id);
                    if (bt is not null) btAddr = bt.BluetoothAddress;
                }

                bool ok = btAddr != 0 && TryDisconnectBluetoothAddress(btAddr);
                await Task.Delay(450);
                return (ok, ok ? $"Disconnected {device.Name}" : $"Disconnect requested for {device.Name}");
            }
            else
            {
                if (device.IsBle)
                {
                    using var ble = await BluetoothLEDevice.FromIdAsync(device.Id);
                    if (ble is not null)
                    {
                        var gatt = await ble.GetGattServicesAsync(BluetoothCacheMode.Uncached);
                        bool ok = ble.ConnectionStatus == BluetoothConnectionStatus.Connected ||
                                  gatt.Status == Windows.Devices.Bluetooth.GenericAttributeProfile.GattCommunicationStatus.Success;
                        return (ok, ok ? $"Connected to {device.Name}" : $"Make sure {device.Name} is awake & nearby");
                    }
                }
                else
                {
                    using var bt = await BluetoothDevice.FromIdAsync(device.Id);
                    if (bt is not null)
                    {
                        _ = await bt.GetRfcommServicesAsync(BluetoothCacheMode.Uncached);
                        await Task.Delay(500);
                        bool ok = bt.ConnectionStatus == BluetoothConnectionStatus.Connected;
                        return (ok, ok ? $"Connected to {device.Name}" : $"Connection requested for {device.Name}");
                    }
                }
            }
        }
        catch { }

        return (false, $"Could not reach {device.Name}");
    }

    private static bool TryDisconnectBluetoothAddress(ulong btAddress)
    {
        try
        {
            var param = new Win32Interop.BLUETOOTH_FIND_RADIO_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf<Win32Interop.BLUETOOTH_FIND_RADIO_PARAMS>()
            };

            IntPtr findHandle = Win32Interop.BluetoothFindFirstRadio(ref param, out IntPtr radioHandle);
            if (findHandle == IntPtr.Zero || radioHandle == IntPtr.Zero)
                return false;

            try
            {
                return Win32Interop.DeviceIoControl(
                    radioHandle,
                    Win32Interop.IOCTL_BTH_DISCONNECT_DEVICE,
                    ref btAddress,
                    (uint)Marshal.SizeOf<ulong>(),
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero);
            }
            finally
            {
                Win32Interop.CloseHandle(radioHandle);
                Win32Interop.BluetoothFindRadioClose(findHandle);
            }
        }
        catch
        {
            return false;
        }
    }

    private static string ParseBluetoothCategory(object? raw)
    {
        string text = raw switch
        {
            string[] arr when arr.Length > 0 => string.Join(" ", arr),
            string s => s,
            _ => string.Empty
        };

        string lower = text.ToLowerInvariant();
        if (lower.Contains("audio") || lower.Contains("headphone") || lower.Contains("headset") || lower.Contains("speaker"))
            return "Audio";
        if (lower.Contains("mouse")) return "Mouse";
        if (lower.Contains("keyboard")) return "Keyboard";
        if (lower.Contains("gamepad") || lower.Contains("controller") || lower.Contains("gaming")) return "Controller";
        if (lower.Contains("phone")) return "Phone";
        return "Bluetooth";
    }

    // =========================================================================
    // Inline Panel 3: VPN Connections (Windows .pbk Profiles + External VPNs)
    // =========================================================================

    public Task<(List<VpnConnectionItem> Connections, string StatusNote)> GetVpnConnectionsAsync()
    {
        return Task.Run(() =>
        {
            var items = new Dictionary<string, VpnConnectionItem>(StringComparer.OrdinalIgnoreCase);
            var activeNics = new Dictionary<string, NetworkInterface>(StringComparer.OrdinalIgnoreCase);

            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    activeNics[nic.Name] = nic;
                }
            }
            catch { }

            // 1. Read all configured Windows VPN profiles from rasphone.pbk (user + system)
            string[] pbkPaths =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Network", "Connections", "Pbk", "rasphone.pbk"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Network", "Connections", "Pbk", "rasphone.pbk")
            ];

            foreach (string pbk in pbkPaths)
            {
                if (!File.Exists(pbk)) continue;
                try
                {
                    foreach (string rawLine in File.ReadAllLines(pbk))
                    {
                        string line = rawLine.Trim();
                        if (line.Length > 2 && line.StartsWith('[') && line.EndsWith(']'))
                        {
                            string profileName = line[1..^1].Trim();
                            if (string.IsNullOrWhiteSpace(profileName)) continue;

                            bool isUp = activeNics.ContainsKey(profileName);
                            items[profileName] = new VpnConnectionItem
                            {
                                Name = profileName,
                                IsConnected = isUp,
                                IsBuiltInProfile = true
                            };
                        }
                    }
                }
                catch { }
            }

            // 2. Include active third-party VPN tunnels (WireGuard, OpenVPN, WARP, Tailscale, Sing-Box, etc.)
            foreach (var nic in activeNics.Values)
            {
                if (items.ContainsKey(nic.Name)) continue;
                string desc = $"{nic.Name} {nic.Description}".ToLowerInvariant();
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Ppp ||
                    desc.Contains("vpn") ||
                    desc.Contains("wireguard") ||
                    desc.Contains("openvpn") ||
                    desc.Contains("wintun") ||
                    desc.Contains("tailscale") ||
                    desc.Contains("warp") ||
                    desc.Contains("sing-box") ||
                    desc.Contains("hiddify") ||
                    desc.Contains("nekoray"))
                {
                    items[nic.Name] = new VpnConnectionItem
                    {
                        Name = nic.Name,
                        IsConnected = true,
                        IsBuiltInProfile = false
                    };
                }
            }

            var ordered = items.Values
                .OrderByDescending(v => v.IsConnected)
                .ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            string note = ordered.Count == 0
                ? "No VPN connections configured on Windows."
                : string.Empty;

            return (ordered, note);
        });
    }

    public async Task<(bool Success, string Message)> ToggleVpnConnectionAsync(VpnConnectionItem vpn)
    {
        if (!vpn.IsBuiltInProfile)
            return (true, $"{vpn.Name} is managed by its VPN app.");

        try
        {
            string args = vpn.IsConnected
                ? $"\"{EscapeArg(vpn.Name)}\" /disconnect"
                : $"\"{EscapeArg(vpn.Name)}\"";

            string output = await RunHiddenProcessAsync("rasdial.exe", args, timeoutMs: 12000);
            await Task.Delay(350);
            await RefreshAsync();

            if (vpn.IsConnected)
                return (true, $"Disconnected {vpn.Name}");

            bool ok = output.Contains("Successfully connected", StringComparison.OrdinalIgnoreCase) ||
                      DetectActiveVpn().Connected;
            if (ok)
                return (true, $"Connected to {vpn.Name}");

            // If rasdial needs interactive credentials, show tiny native rasphone dial prompt
            if (output.Contains("691") || output.Contains("password", StringComparison.OrdinalIgnoreCase) || output.Contains("credential", StringComparison.OrdinalIgnoreCase))
            {
                try { Process.Start(new ProcessStartInfo("rasphone.exe", $"-d \"{EscapeArg(vpn.Name)}\"") { UseShellExecute = true }); } catch { }
                return (false, "Credentials required — dial prompt opened.");
            }

            return (false, $"Could not connect to {vpn.Name}");
        }
        catch
        {
            return (false, $"Failed to toggle {vpn.Name}");
        }
    }

    // =========================================================================
    // Inline Panel 4: Mobile Hotspot (SSID, Password, Clients, Toggle On/Off)
    // =========================================================================

    public HotspotDetails GetHotspotDetails()
    {
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (profile is null)
            {
                return new HotspotDetails
                {
                    IsAvailable = false,
                    IsEnabled = false,
                    StateLabel = "Unavailable",
                    StatusNote = "Connect to Wi-Fi or Ethernet first to share Mobile Hotspot."
                };
            }

            var manager = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
            var state = manager.TetheringOperationalState;
            var cfg = manager.GetCurrentAccessPointConfiguration();

            string band = cfg.Band switch
            {
                TetheringWiFiBand.TwoPointFourGigahertz => "2.4 GHz",
                TetheringWiFiBand.FiveGigahertz => "5 GHz",
                _ => "Auto (2.4 / 5 GHz)"
            };

            return new HotspotDetails
            {
                IsAvailable = true,
                IsEnabled = state == TetheringOperationalState.On,
                StateLabel = state switch
                {
                    TetheringOperationalState.On => "On",
                    TetheringOperationalState.InTransition => "Updating...",
                    _ => "Off"
                },
                Ssid = string.IsNullOrWhiteSpace(cfg.Ssid) ? "Windows Hotspot" : cfg.Ssid,
                Password = string.IsNullOrWhiteSpace(cfg.Passphrase) ? "—" : cfg.Passphrase,
                BandLabel = band,
                ClientCount = manager.ClientCount,
                MaxClientCount = manager.MaxClientCount
            };
        }
        catch
        {
            return new HotspotDetails
            {
                IsAvailable = false,
                IsEnabled = false,
                StateLabel = "Unavailable",
                StatusNote = "Mobile Hotspot hardware is unavailable on this PC."
            };
        }
    }

    public async Task<(bool Success, string Message)> ToggleHotspotInlineAsync()
    {
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (profile is null)
                return (false, "No active internet connection to share.");

            var manager = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
            if (manager.TetheringOperationalState == TetheringOperationalState.On)
            {
                var res = await manager.StopTetheringAsync();
                await RefreshAsync();
                return res.Status == TetheringOperationStatus.Success
                    ? (true, "Mobile Hotspot turned off.")
                    : (false, $"Stop failed: {res.Status}");
            }
            else
            {
                var res = await manager.StartTetheringAsync();
                await RefreshAsync();
                return res.Status == TetheringOperationStatus.Success
                    ? (true, "Mobile Hotspot is active.")
                    : (false, $"Start failed: {res.Status}");
            }
        }
        catch (Exception ex)
        {
            await RefreshAsync();
            return (false, ex.Message);
        }
    }

    // =========================================================================
    // Project, Cast, Accessibility & Settings Helpers
    // =========================================================================

    public void ApplyProjectMode(string switchArg)
    {
        try
        {
            Process.Start(new ProcessStartInfo("DisplaySwitch.exe", switchArg) { UseShellExecute = true });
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
    public void OpenHotspotSettings() => LaunchUri("ms-settings:network-mobilehotspot");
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

    // =========================================================================
    // Internal Helpers
    // =========================================================================

    private static async Task<string> RunHiddenProcessAsync(string fileName, string arguments, int timeoutMs = 6000)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };

            proc.Start();
            var readTask = proc.StandardOutput.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeoutMs);
            try { await proc.WaitForExitAsync(cts.Token); } catch { }
            return readTask.IsCompleted ? readTask.Result : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string EscapeArg(string value) => value.Replace("\"", "\\\"");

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
                    desc.Contains("warp") ||
                    desc.Contains("sing-box") ||
                    desc.Contains("hiddify"))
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
