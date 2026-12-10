using System.Runtime.InteropServices;
using HadIsland.Native;

namespace HadIsland.Services;

/// <summary>
/// Universal 3-tier brightness controller:
/// 1) Laptop internal backlight via \\.\LCD IOCTL
/// 2) Desktop external monitor hardware brightness via DXVA2 DDC/CI
/// 3) Universal GDI Gamma Ramp fallback (also integrates smooth warm Night Light tint)
/// </summary>
public sealed class BrightnessService
{
    public enum BackendMode { LcdBacklight, DdcCiMonitor, SoftwareGamma }

    public int CurrentBrightness { get; private set; } = 85;
    public bool WarmNightFilter { get; private set; }
    public BackendMode ActiveBackend { get; private set; } = BackendMode.SoftwareGamma;

    public void Initialize(IntPtr windowHandle)
    {
        if (TryQueryLcdBrightness(out int lcdLevel))
        {
            ActiveBackend = BackendMode.LcdBacklight;
            CurrentBrightness = lcdLevel;
            return;
        }

        if (TryQueryDdcBrightness(windowHandle, out int ddcLevel))
        {
            ActiveBackend = BackendMode.DdcCiMonitor;
            CurrentBrightness = ddcLevel;
            return;
        }

        ActiveBackend = BackendMode.SoftwareGamma;
        CurrentBrightness = 100;
    }

    public void SetBrightness(int percent, IntPtr windowHandle)
    {
        int clamped = Math.Clamp(percent, 10, 100);
        CurrentBrightness = clamped;

        if (ActiveBackend == BackendMode.LcdBacklight && TrySetLcdBrightness(clamped))
            return;

        if (ActiveBackend == BackendMode.DdcCiMonitor && TrySetDdcBrightness(windowHandle, clamped))
            return;

        // Fallback to software gamma ramp
        ActiveBackend = BackendMode.SoftwareGamma;
        ApplyGammaRamp(clamped, WarmNightFilter);
    }

    public void SetSoftwareWarmFilter(bool enabled)
    {
        WarmNightFilter = enabled;
        ApplyGammaRamp(ActiveBackend == BackendMode.SoftwareGamma ? CurrentBrightness : 100, enabled);
    }

    private static bool TryQueryLcdBrightness(out int percent)
    {
        percent = 80;
        IntPtr handle = Win32Interop.CreateFile(
            @"\\.\LCD",
            Win32Interop.GENERIC_READ | Win32Interop.GENERIC_WRITE,
            Win32Interop.FILE_SHARE_READ | Win32Interop.FILE_SHARE_WRITE,
            IntPtr.Zero,
            Win32Interop.OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            return false;

        try
        {
            bool ok = Win32Interop.DeviceIoControl(
                handle,
                Win32Interop.IOCTL_VIDEO_QUERY_DISPLAY_BRIGHTNESS,
                IntPtr.Zero,
                0,
                out var brightness,
                (uint)Marshal.SizeOf<Win32Interop.DISPLAY_BRIGHTNESS>(),
                out _,
                IntPtr.Zero);

            if (ok)
            {
                percent = Math.Clamp((int)brightness.ucACBrightness, 5, 100);
                return true;
            }
            return false;
        }
        finally
        {
            Win32Interop.CloseHandle(handle);
        }
    }

    private static bool TrySetLcdBrightness(int percent)
    {
        IntPtr handle = Win32Interop.CreateFile(
            @"\\.\LCD",
            Win32Interop.GENERIC_READ | Win32Interop.GENERIC_WRITE,
            Win32Interop.FILE_SHARE_READ | Win32Interop.FILE_SHARE_WRITE,
            IntPtr.Zero,
            Win32Interop.OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            return false;

        try
        {
            byte val = (byte)Math.Clamp(percent, 5, 100);
            var payload = new Win32Interop.DISPLAY_BRIGHTNESS
            {
                ucDisplayPolicy = 3, // Both AC & DC
                ucACBrightness = val,
                ucDCBrightness = val
            };

            return Win32Interop.DeviceIoControl(
                handle,
                Win32Interop.IOCTL_VIDEO_SET_DISPLAY_BRIGHTNESS,
                ref payload,
                (uint)Marshal.SizeOf<Win32Interop.DISPLAY_BRIGHTNESS>(),
                IntPtr.Zero,
                0,
                out _,
                IntPtr.Zero);
        }
        finally
        {
            Win32Interop.CloseHandle(handle);
        }
    }

    private static bool TryQueryDdcBrightness(IntPtr hwnd, out int percent)
    {
        percent = 80;
        try
        {
            IntPtr hMonitor = Win32Interop.MonitorFromWindow(hwnd, Win32Interop.MONITOR_DEFAULTTOPRIMARY);
            if (!Win32Interop.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
                return false;

            var monitors = new Win32Interop.PHYSICAL_MONITOR[count];
            if (!Win32Interop.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                return false;

            try
            {
                if (Win32Interop.GetMonitorBrightness(monitors[0].hPhysicalMonitor, out uint min, out uint cur, out uint max) && max > min)
                {
                    percent = (int)Math.Round((cur - min) * 100.0 / (max - min));
                    return true;
                }
            }
            finally
            {
                Win32Interop.DestroyPhysicalMonitors(count, monitors);
            }
        }
        catch { }
        return false;
    }

    private static bool TrySetDdcBrightness(IntPtr hwnd, int percent)
    {
        try
        {
            IntPtr hMonitor = Win32Interop.MonitorFromWindow(hwnd, Win32Interop.MONITOR_DEFAULTTOPRIMARY);
            if (!Win32Interop.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
                return false;

            var monitors = new Win32Interop.PHYSICAL_MONITOR[count];
            if (!Win32Interop.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                return false;

            try
            {
                bool anySuccess = false;
                for (int i = 0; i < count; i++)
                {
                    if (Win32Interop.GetMonitorBrightness(monitors[i].hPhysicalMonitor, out uint min, out _, out uint max) && max > min)
                    {
                        uint target = min + (uint)Math.Round((max - min) * (percent / 100.0));
                        if (Win32Interop.SetMonitorBrightness(monitors[i].hPhysicalMonitor, target))
                            anySuccess = true;
                    }
                }
                return anySuccess;
            }
            finally
            {
                Win32Interop.DestroyPhysicalMonitors(count, monitors);
            }
        }
        catch
        {
            return false;
        }
    }

    private static void ApplyGammaRamp(int brightnessPercent, bool warmNightTint)
    {
        IntPtr hdc = Win32Interop.CreateDC("DISPLAY", null, null, IntPtr.Zero);
        if (hdc == IntPtr.Zero) return;

        try
        {
            double scale = Math.Clamp(brightnessPercent / 100.0, 0.25, 1.0);
            double rMul = scale;
            double gMul = scale * (warmNightTint ? 0.84 : 1.0);
            double bMul = scale * (warmNightTint ? 0.62 : 1.0);

            var ramp = new Win32Interop.RAMP
            {
                Red = new ushort[256],
                Green = new ushort[256],
                Blue = new ushort[256]
            };

            for (int i = 0; i < 256; i++)
            {
                double baseVal = i * 257.0;
                ramp.Red[i] = (ushort)Math.Clamp(baseVal * rMul, 0, 65535);
                ramp.Green[i] = (ushort)Math.Clamp(baseVal * gMul, 0, 65535);
                ramp.Blue[i] = (ushort)Math.Clamp(baseVal * bMul, 0, 65535);
            }

            Win32Interop.SetDeviceGammaRamp(hdc, ref ramp);
        }
        finally
        {
            Win32Interop.DeleteDC(hdc);
        }
    }
}
