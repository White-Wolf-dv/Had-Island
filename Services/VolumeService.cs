using NAudio.CoreAudioApi;
using HadIsland.Models;
using HadIsland.Native;

namespace HadIsland.Services;

/// <summary>
/// Controls Windows master volume, monitors external changes, and lists/switches audio output devices.
/// </summary>
public sealed class VolumeService : IDisposable
{
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private AudioEndpointVolume? _endpointVolume;

    public float CurrentVolume { get; private set; }
    public bool IsMuted { get; private set; }
    public string ActiveDeviceName { get; private set; } = "Audio Output";

    public event Action<float, bool>? VolumeChanged;

    public void Initialize()
    {
        RebindDefaultEndpoint();
    }

    public void RebindDefaultEndpoint()
    {
        try
        {
            if (_endpointVolume is not null)
            {
                try { _endpointVolume.OnVolumeNotification -= OnVolumeNotification; } catch { }
            }
            _device?.Dispose();
            _enumerator ??= new MMDeviceEnumerator();

            _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            ActiveDeviceName = _device.FriendlyName;
            _endpointVolume = _device.AudioEndpointVolume;

            CurrentVolume = _endpointVolume.MasterVolumeLevelScalar;
            IsMuted = _endpointVolume.Mute;
            _endpointVolume.OnVolumeNotification += OnVolumeNotification;
        }
        catch
        {
            ActiveDeviceName = "Audio Output";
        }
    }

    private void OnVolumeNotification(AudioVolumeNotificationData data)
    {
        CurrentVolume = data.MasterVolume;
        IsMuted = data.Muted;
        VolumeChanged?.Invoke(CurrentVolume, IsMuted);
    }

    public void SetVolume(float scalar)
    {
        if (_endpointVolume is null) return;
        try
        {
            float clamped = Math.Clamp(scalar, 0f, 1f);
            if (_endpointVolume.Mute && clamped > 0.01f)
                _endpointVolume.Mute = false;
            _endpointVolume.MasterVolumeLevelScalar = clamped;
            CurrentVolume = clamped;
        }
        catch { }
    }

    public void StepVolume(float delta)
    {
        if (_endpointVolume is null) return;
        SetVolume(_endpointVolume.MasterVolumeLevelScalar + delta);
    }

    public void ToggleMute()
    {
        if (_endpointVolume is null) return;
        try
        {
            _endpointVolume.Mute = !_endpointVolume.Mute;
            IsMuted = _endpointVolume.Mute;
        }
        catch { }
    }

    public List<AudioOutputDeviceInfo> GetOutputDevices()
    {
        var result = new List<AudioOutputDeviceInfo>();
        try
        {
            _enumerator ??= new MMDeviceEnumerator();
            string defaultId = string.Empty;
            try
            {
                using var def = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                defaultId = def.ID;
            }
            catch { }

            var endpoints = _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            foreach (var ep in endpoints)
            {
                result.Add(new AudioOutputDeviceInfo
                {
                    Id = ep.ID,
                    FriendlyName = ep.FriendlyName,
                    IsDefault = string.Equals(ep.ID, defaultId, StringComparison.OrdinalIgnoreCase)
                });
                ep.Dispose();
            }
        }
        catch { }
        return result;
    }

    public bool SwitchOutputDevice(string deviceId)
    {
        bool ok = AudioPolicyConfig.TrySetDefaultPlaybackDevice(deviceId);
        if (ok) RebindDefaultEndpoint();
        return ok;
    }

    public void Dispose()
    {
        if (_endpointVolume is not null)
        {
            try { _endpointVolume.OnVolumeNotification -= OnVolumeNotification; } catch { }
        }
        _device?.Dispose();
        _enumerator?.Dispose();
    }
}
