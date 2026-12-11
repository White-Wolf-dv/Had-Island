using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using HadIsland.Native;

namespace HadIsland.Services;

/// <summary>
/// Pure Win32 system tray icon + global Gaming Mode hotkey (Ctrl+Alt+G).
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const uint TrayIconId = 1;
    private const int HotkeyGamingModeId = 9001;

    private const uint CmdToggleExpand = 1001;
    private const uint CmdToggleGamingMode = 1002;
    private const uint CmdOpenControlCenter = 1003;
    private const uint CmdOpenApps = 1009;
    private const uint CmdOpenNotifications = 1004;
    private const uint CmdToggleLiquidGlass = 1005;
    private const uint CmdAutoHide = 1006;
    private const uint CmdStartup = 1007;
    private const uint CmdExit = 1008;

    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private bool _ownsIcon;
    private bool _added;
    private bool _hotkeyRegistered;
    private bool _gamingModeEnabled;
    private HwndSource? _hwndSource;
    private readonly SettingsService _settings;

    public bool AllowWindowActivation { get; set; }

    public event Action? ToggleExpandRequested;
    public event Action? ToggleGamingModeRequested;
    public event Action? OpenControlCenterRequested;
    public event Action? OpenAppsRequested;
    public event Action? OpenNotificationsRequested;
    public event Action? SettingsChanged;
    public event Action? ExitRequested;

    public TrayIconService(SettingsService settings)
    {
        _settings = settings;
    }

    public void Initialize(Window window)
    {
        _hwnd = new WindowInteropHelper(window).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(iconPath))
        {
            _hIcon = Win32Interop.LoadImage(
                IntPtr.Zero,
                iconPath,
                Win32Interop.IMAGE_ICON,
                32,
                32,
                Win32Interop.LR_LOADFROMFILE);
            _ownsIcon = _hIcon != IntPtr.Zero;
        }

        if (_hIcon == IntPtr.Zero)
        {
            _hIcon = Win32Interop.LoadIcon(IntPtr.Zero, Win32Interop.IDI_APPLICATION);
            _ownsIcon = false;
        }

        var data = new Win32Interop.NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = Win32Interop.NIF_MESSAGE | Win32Interop.NIF_ICON | Win32Interop.NIF_TIP,
            uCallbackMessage = Win32Interop.WM_TRAYICON,
            hIcon = _hIcon,
            szTip = "Had Island"
        };

        _added = Win32Interop.Shell_NotifyIcon(Win32Interop.NIM_ADD, ref data);

        // Register global Ctrl+Alt+G hotkey for instant Gaming Mode toggle
        _hotkeyRegistered = Win32Interop.RegisterHotKey(
            _hwnd,
            HotkeyGamingModeId,
            Win32Interop.MOD_CONTROL | Win32Interop.MOD_ALT | Win32Interop.MOD_NOREPEAT,
            Win32Interop.VK_G);
    }

    public void SetGamingModeState(bool enabled)
    {
        _gamingModeEnabled = enabled;
        if (!_added) return;

        var data = new Win32Interop.NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = Win32Interop.NIF_TIP,
            szTip = enabled
                ? "Had Island — Gaming Mode ON (Disabled)"
                : "Had Island"
        };
        Win32Interop.Shell_NotifyIcon(Win32Interop.NIM_MODIFY, ref data);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Prevent clicking inside the island from stealing focus unless inline text input is open
        if (msg == Win32Interop.WM_MOUSEACTIVATE && !AllowWindowActivation)
        {
            handled = true;
            return new IntPtr(Win32Interop.MA_NOACTIVATE);
        }

        if (msg == Win32Interop.WM_HOTKEY && wParam.ToInt32() == HotkeyGamingModeId)
        {
            ToggleGamingModeRequested?.Invoke();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == Win32Interop.WM_TRAYICON)
        {
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == Win32Interop.WM_LBUTTONUP || mouseMsg == Win32Interop.WM_LBUTTONDBLCLK)
            {
                if (_gamingModeEnabled)
                    ToggleGamingModeRequested?.Invoke();
                else
                    ToggleExpandRequested?.Invoke();
                handled = true;
            }
            else if (mouseMsg == Win32Interop.WM_RBUTTONUP)
            {
                ShowContextMenu();
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        IntPtr menu = Win32Interop.CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            uint gamingFlags = Win32Interop.MF_STRING | (_gamingModeEnabled ? Win32Interop.MF_CHECKED : 0);
            Win32Interop.AppendMenu(menu, gamingFlags, new UIntPtr(CmdToggleGamingMode), "Gaming Mode — Disable Island (Ctrl+Alt+G)");
            Win32Interop.AppendMenu(menu, Win32Interop.MF_SEPARATOR, UIntPtr.Zero, null);

            Win32Interop.AppendMenu(menu, Win32Interop.MF_STRING, new UIntPtr(CmdToggleExpand), "Toggle Had Island");
            Win32Interop.AppendMenu(menu, Win32Interop.MF_STRING, new UIntPtr(CmdOpenControlCenter), "Open Control Center");
            Win32Interop.AppendMenu(menu, Win32Interop.MF_STRING, new UIntPtr(CmdOpenApps), "Open App Launcher");
            Win32Interop.AppendMenu(menu, Win32Interop.MF_STRING, new UIntPtr(CmdOpenNotifications), "Open Notifications");
            Win32Interop.AppendMenu(menu, Win32Interop.MF_SEPARATOR, UIntPtr.Zero, null);

            uint glassFlags = Win32Interop.MF_STRING | (_settings.Current.UseLiquidGlass ? Win32Interop.MF_CHECKED : 0);
            Win32Interop.AppendMenu(menu, glassFlags, new UIntPtr(CmdToggleLiquidGlass), "Liquid Glass Theme");

            uint hideFlags = Win32Interop.MF_STRING | (_settings.Current.AutoHideInFullscreen ? Win32Interop.MF_CHECKED : 0);
            Win32Interop.AppendMenu(menu, hideFlags, new UIntPtr(CmdAutoHide), "Auto-hide in fullscreen & games");

            uint startupFlags = Win32Interop.MF_STRING | (_settings.Current.LaunchAtStartup ? Win32Interop.MF_CHECKED : 0);
            Win32Interop.AppendMenu(menu, startupFlags, new UIntPtr(CmdStartup), "Launch at Windows startup");

            Win32Interop.AppendMenu(menu, Win32Interop.MF_SEPARATOR, UIntPtr.Zero, null);
            Win32Interop.AppendMenu(menu, Win32Interop.MF_STRING, new UIntPtr(CmdExit), "Quit");

            Win32Interop.GetCursorPos(out var pt);
            Win32Interop.SetForegroundWindow(_hwnd);

            uint selected = Win32Interop.TrackPopupMenuEx(
                menu,
                Win32Interop.TPM_RETURNCMD | Win32Interop.TPM_RIGHTBUTTON,
                pt.X,
                pt.Y,
                _hwnd,
                IntPtr.Zero);

            Win32Interop.PostMessage(_hwnd, Win32Interop.WM_NULL, IntPtr.Zero, IntPtr.Zero);

            switch (selected)
            {
                case CmdToggleGamingMode:
                    ToggleGamingModeRequested?.Invoke();
                    break;
                case CmdToggleExpand:
                    ToggleExpandRequested?.Invoke();
                    break;
                case CmdOpenControlCenter:
                    OpenControlCenterRequested?.Invoke();
                    break;
                case CmdOpenApps:
                    OpenAppsRequested?.Invoke();
                    break;
                case CmdOpenNotifications:
                    OpenNotificationsRequested?.Invoke();
                    break;
                case CmdToggleLiquidGlass:
                    _settings.Current.UseLiquidGlass = !_settings.Current.UseLiquidGlass;
                    _settings.Save();
                    SettingsChanged?.Invoke();
                    break;
                case CmdAutoHide:
                    _settings.Current.AutoHideInFullscreen = !_settings.Current.AutoHideInFullscreen;
                    _settings.Save();
                    SettingsChanged?.Invoke();
                    break;
                case CmdStartup:
                    _settings.Current.LaunchAtStartup = !_settings.Current.LaunchAtStartup;
                    _settings.Save();
                    SettingsChanged?.Invoke();
                    break;
                case CmdExit:
                    ExitRequested?.Invoke();
                    break;
            }
        }
        finally
        {
            Win32Interop.DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_hotkeyRegistered && _hwnd != IntPtr.Zero)
        {
            Win32Interop.UnregisterHotKey(_hwnd, HotkeyGamingModeId);
            _hotkeyRegistered = false;
        }

        if (_added)
        {
            var data = new Win32Interop.NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = TrayIconId
            };
            Win32Interop.Shell_NotifyIcon(Win32Interop.NIM_DELETE, ref data);
            _added = false;
        }

        if (_ownsIcon && _hIcon != IntPtr.Zero)
        {
            Win32Interop.DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }

        _hwndSource?.RemoveHook(WndProc);
    }
}
