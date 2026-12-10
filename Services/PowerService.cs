using System.Windows.Threading;
using HadIsland.Native;

namespace HadIsland.Services;

public sealed class PowerService : IDisposable
{
    private readonly DispatcherTimer _timer;
    private bool _initialized;

    public bool HasBattery { get; private set; }
    public bool IsCharging { get; private set; }
    public int BatteryPercent { get; private set; } = 100;

    public event Action<int, bool, bool>? PowerStateChanged;

    public PowerService()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => Poll();
    }

    public void Start()
    {
        Poll();
        _timer.Start();
    }

    private void Poll()
    {
        if (!Win32Interop.GetSystemPowerStatus(out var status)) return;

        bool hasBattery = (status.BatteryFlag & 128) == 0 && status.BatteryLifePercent <= 100;
        bool isCharging = status.ACLineStatus == 1;
        int percent = hasBattery ? status.BatteryLifePercent : 100;

        bool chargerToggled = _initialized && hasBattery && (isCharging != IsCharging);
        bool percentChanged = _initialized && (percent != BatteryPercent || hasBattery != HasBattery);

        HasBattery = hasBattery;
        IsCharging = isCharging;
        BatteryPercent = percent;
        _initialized = true;

        if (chargerToggled || percentChanged)
            PowerStateChanged?.Invoke(BatteryPercent, IsCharging, chargerToggled);
    }

    public void Dispose() => _timer.Stop();
}
