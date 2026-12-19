using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Niobe.Helpers;

namespace Niobe.Services
{
    public class AudioSessionItem
    {
        public uint ProcessId { get; set; }
        public string ProcessName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public float Volume { get; set; }
        public bool IsMuted { get; set; }
        public AudioSourceInfo SourceInfo { get; set; } = null!;
        public bool IsPinned { get; set; }
    }

    public sealed record AudioOutputDeviceInfo(
        string Id,
        string Name,
        string FullName,
        bool IsDefault,
        string Category);

    [ComImport]
    [Guid("f8679f50-850a-41cf-9c72-430f290290c8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr ppFormat);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr MixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, Role eRole);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, int bVisible);
    }

    public class SystemAudioService : IDisposable
    {
        private readonly object _deviceLock = new();
        private MMDeviceEnumerator? _deviceEnumerator;
        private MMDeviceNotificationClient? _notificationClient;
        private MMDevice? _defaultPlaybackDevice;
        private string? _currentDeviceId;
        private DateTime _lastDeviceCheckUtc = DateTime.MinValue;
        private bool _disposed;

        public event EventHandler<(float volume, bool isMuted)>? MasterVolumeChanged;

        public SystemAudioService()
        {
            try
            {
                _deviceEnumerator = new MMDeviceEnumerator();
                AttachNotificationClient_Locked();
                RebindPlaybackDevice();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to init NAudio audio device: {ex.Message}");
            }
        }

        private void AttachNotificationClient_Locked()
        {
            if (_deviceEnumerator == null || _notificationClient != null) return;
            try
            {
                var client = _deviceEnumerator.CreateNotificationClient(useSynchronizationContext: true);
                client.DefaultDeviceChanged += OnNotificationDefaultDeviceChanged;
                client.DeviceStateChanged += OnNotificationDeviceStateChanged;
                client.DeviceRemoved += OnNotificationDeviceRemoved;
                _notificationClient = client;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to attach MMDeviceNotificationClient: {ex.Message}");
            }
        }

        private void DetachNotificationClient_Locked()
        {
            if (_notificationClient != null)
            {
                try
                {
                    _notificationClient.DefaultDeviceChanged -= OnNotificationDefaultDeviceChanged;
                    _notificationClient.DeviceStateChanged -= OnNotificationDeviceStateChanged;
                    _notificationClient.DeviceRemoved -= OnNotificationDeviceRemoved;
                    _notificationClient.Dispose();
                }
                catch { }
                _notificationClient = null;
            }
        }

        private void DetachPlaybackDevice_Locked()
        {
            if (_defaultPlaybackDevice != null)
            {
                try
                {
                    _defaultPlaybackDevice.AudioEndpointVolume.OnVolumeNotification -= AudioEndpointVolume_OnVolumeNotification;
                }
                catch { }
                try
                {
                    _defaultPlaybackDevice.Dispose();
                }
                catch { }
                _defaultPlaybackDevice = null;
                _currentDeviceId = null;
            }
        }

        private void RebindPlaybackDevice()
        {
            (float vol, bool muted)? initialState = null;

            lock (_deviceLock)
            {
                if (_disposed) return;

                try
                {
                    if (_deviceEnumerator == null)
                    {
                        _deviceEnumerator = new MMDeviceEnumerator();
                    }
                    AttachNotificationClient_Locked();

                    DetachPlaybackDevice_Locked();

                    var next = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    if (next != null)
                    {
                        _defaultPlaybackDevice = next;
                        _currentDeviceId = next.ID;
                        _lastDeviceCheckUtc = DateTime.UtcNow;
                        _defaultPlaybackDevice.AudioEndpointVolume.OnVolumeNotification += AudioEndpointVolume_OnVolumeNotification;
                        initialState = (
                            _defaultPlaybackDevice.AudioEndpointVolume.MasterVolumeLevelScalar * 100f,
                            _defaultPlaybackDevice.AudioEndpointVolume.Mute
                        );
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"RebindPlaybackDevice failed: {ex.Message}");
                }
            }

            if (initialState.HasValue)
            {
                try { MasterVolumeChanged?.Invoke(this, initialState.Value); } catch { }
            }
        }

        private void AudioEndpointVolume_OnVolumeNotification(AudioVolumeNotificationData data)
        {
            try
            {
                MasterVolumeChanged?.Invoke(this, (data.MasterVolume * 100f, data.Muted));
            }
            catch { }
        }

        private MMDevice? GetPlaybackDevice(bool forceRebind = false)
        {
            bool needsRebind = forceRebind;

            lock (_deviceLock)
            {
                if (_disposed) return null;

                if (!needsRebind && _defaultPlaybackDevice == null)
                {
                    needsRebind = true;
                }
                else if (!needsRebind && _defaultPlaybackDevice != null)
                {
                    var now = DateTime.UtcNow;
                    if ((now - _lastDeviceCheckUtc).TotalSeconds >= 2.0)
                    {
                        _lastDeviceCheckUtc = now;
                        try
                        {
                            if (_defaultPlaybackDevice.State != DeviceState.Active)
                            {
                                needsRebind = true;
                            }
                            else if (_deviceEnumerator != null)
                            {
                                using var currentDefault = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                                if (currentDefault == null || !string.Equals(currentDefault.ID, _currentDeviceId, StringComparison.OrdinalIgnoreCase))
                                {
                                    needsRebind = true;
                                }
                            }
                        }
                        catch
                        {
                            needsRebind = true;
                        }
                    }
                }
            }

            if (needsRebind)
            {
                RebindPlaybackDevice();
            }

            lock (_deviceLock)
            {
                return _defaultPlaybackDevice;
            }
        }

        private void OnNotificationDefaultDeviceChanged(object? sender, DefaultDeviceChangedEventArgs e)
        {
            if (e.Flow == DataFlow.Render && (e.Role == Role.Multimedia || e.Role == Role.Console))
            {
                RebindPlaybackDevice();
            }
        }

        private void OnNotificationDeviceStateChanged(object? sender, DeviceStateChangedEventArgs e)
        {
            if (string.Equals(e.DeviceId, _currentDeviceId, StringComparison.OrdinalIgnoreCase) && e.NewState != DeviceState.Active)
            {
                RebindPlaybackDevice();
            }
        }

        private void OnNotificationDeviceRemoved(object? sender, DeviceNotificationEventArgs e)
        {
            if (string.Equals(e.DeviceId, _currentDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                RebindPlaybackDevice();
            }
        }

        public float GetVolume()
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var dev = GetPlaybackDevice(forceRebind: attempt > 0);
                    if (dev != null)
                    {
                        return dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100f;
                    }
                }
                catch { }
            }
            return 62f;
        }

        public void SetVolume(float volumePercent)
        {
            float scalar = Math.Clamp(volumePercent / 100f, 0f, 1f);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var dev = GetPlaybackDevice(forceRebind: attempt > 0);
                    if (dev != null)
                    {
                        dev.AudioEndpointVolume.MasterVolumeLevelScalar = scalar;
                        if (volumePercent > 0.5f && dev.AudioEndpointVolume.Mute)
                        {
                            dev.AudioEndpointVolume.Mute = false;
                        }
                        return;
                    }
                }
                catch { }
            }
        }

        public bool IsMuted()
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var dev = GetPlaybackDevice(forceRebind: attempt > 0);
                    if (dev != null)
                    {
                        return dev.AudioEndpointVolume.Mute;
                    }
                }
                catch { }
            }
            return false;
        }

        public void SetMuted(bool mute)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var dev = GetPlaybackDevice(forceRebind: attempt > 0);
                    if (dev != null)
                    {
                        dev.AudioEndpointVolume.Mute = mute;
                        return;
                    }
                }
                catch { }
            }
        }

        public bool ToggleMute()
        {
            bool newMute = !IsMuted();
            SetMuted(newMute);
            return newMute;
        }

        /// <summary>
        /// Scans active audio sessions to find which process is currently producing audio output (peak > 0.001)
        /// </summary>
        public (string procName, float peak)? GetActiveAudioProcess()
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var dev = GetPlaybackDevice(forceRebind: attempt > 0);
                    if (dev == null) return null;

                    dev.AudioSessionManager.RefreshSessions();
                    var sessions = dev.AudioSessionManager.Sessions;
                    string? bestProc = null;
                    float maxPeak = 0.001f;

                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var s = sessions[i];
                        if (s.State != AudioSessionState.AudioSessionStateActive) continue;

                        float peak = 0f;
                        try
                        {
                            peak = s.AudioMeterInformation.MasterPeakValue;
                        }
                        catch { }

                        if (peak > maxPeak)
                        {
                            uint pid = s.GetProcessID;
                            if (pid == 0) continue;
                            var procName = ProcessHelper.TryGetProcessNameById(pid);
                            if (!string.IsNullOrEmpty(procName))
                            {
                                bestProc = procName;
                                maxPeak = peak;
                            }
                        }
                    }

                    if (!string.IsNullOrEmpty(bestProc))
                    {
                        return (bestProc, maxPeak);
                    }
                    return null;
                }
                catch { }
            }
            return null;
        }

        public List<AudioSessionItem> GetAllAudioSessions()
        {
            var list = new List<AudioSessionItem>();
            for (int attempt = 0; attempt < 2; attempt++)
            {
                list.Clear();
                try
                {
                    var dev = GetPlaybackDevice(forceRebind: attempt > 0);
                    if (dev == null) return list;

                    dev.AudioSessionManager.RefreshSessions();
                    var sessions = dev.AudioSessionManager.Sessions;

                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var s = sessions[i];
                        uint pid = s.GetProcessID;
                        if (pid == 0) continue;

                        string procName = ProcessHelper.TryGetProcessNameById(pid) ?? "";
                        if (string.IsNullOrEmpty(procName)) continue;
                        if (procName.Equals("Niobe", StringComparison.OrdinalIgnoreCase)) continue;

                        string winTitle = "";
                        try
                        {
                            using var proc = Process.GetProcessById((int)pid);
                            winTitle = proc.MainWindowTitle;
                        }
                        catch { }

                        var srcInfo = AudioSourceInfo.FromAppIdOrProcess("", procName);
                        string display = !string.IsNullOrEmpty(winTitle) && winTitle.Length < 45
                            ? winTitle
                            : srcInfo.VolumeLabel;

                        list.Add(new AudioSessionItem
                        {
                            ProcessId = pid,
                            ProcessName = procName,
                            DisplayName = display,
                            Volume = s.SimpleAudioVolume.Volume * 100f,
                            IsMuted = s.SimpleAudioVolume.Mute,
                            SourceInfo = srcInfo
                        });
                    }
                    return list;
                }
                catch { }
            }
            return list;
        }

        public bool SetSessionVolumeByPid(uint pid, float volumePercent)
        {
            float scalar = Math.Clamp(volumePercent / 100f, 0f, 1f);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var dev = GetPlaybackDevice(forceRebind: attempt > 0);
                    if (dev == null) return false;
                    dev.AudioSessionManager.RefreshSessions();
                    var sessions = dev.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        if (sessions[i].GetProcessID == pid)
                        {
                            sessions[i].SimpleAudioVolume.Volume = scalar;
                            sessions[i].SimpleAudioVolume.Mute = false;
                            return true;
                        }
                    }
                    return false;
                }
                catch { }
            }
            return false;
        }

        public bool ToggleSessionMuteByPid(uint pid)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var dev = GetPlaybackDevice(forceRebind: attempt > 0);
                    if (dev == null) return false;
                    dev.AudioSessionManager.RefreshSessions();
                    var sessions = dev.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        if (sessions[i].GetProcessID == pid)
                        {
                            sessions[i].SimpleAudioVolume.Mute = !sessions[i].SimpleAudioVolume.Mute;
                            return sessions[i].SimpleAudioVolume.Mute;
                        }
                    }
                    return false;
                }
                catch { }
            }
            return false;
        }

        public float GetAppVolume(string appKeyword)
        {
            return GetAppVolume(null, appKeyword);
        }

        public float GetAppVolume(string[]? processKeywords, string fallbackKeyword)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var dev = GetPlaybackDevice(forceRebind: attempt > 0);
                    if (dev == null) return 100f;

                    dev.AudioSessionManager.RefreshSessions();
                    var sessions = dev.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var session = sessions[i];
                        uint pid = session.GetProcessID;
                        if (pid == 0) continue;

                        string procName = ProcessHelper.TryGetProcessNameById(pid) ?? "";
                        if (IsMatch(procName, processKeywords, fallbackKeyword))
                        {
                            return session.SimpleAudioVolume.Volume * 100f;
                        }
                    }
                    return 100f;
                }
                catch { }
            }

            return 100f;
        }

        public bool SetAppVolume(string appKeyword, float volumePercent)
        {
            return SetAppVolume(null, appKeyword, volumePercent);
        }

        public bool SetAppVolume(string[]? processKeywords, string fallbackKeyword, float volumePercent)
        {
            float scalar = Math.Clamp(volumePercent / 100f, 0f, 1f);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool found = false;
                try
                {
                    var dev = GetPlaybackDevice(forceRebind: attempt > 0);
                    if (dev == null) return false;

                    dev.AudioSessionManager.RefreshSessions();
                    var sessions = dev.AudioSessionManager.Sessions;

                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var session = sessions[i];
                        uint pid = session.GetProcessID;
                        if (pid == 0) continue;

                        string procName = ProcessHelper.TryGetProcessNameById(pid) ?? "";
                        if (IsMatch(procName, processKeywords, fallbackKeyword))
                        {
                            session.SimpleAudioVolume.Volume = scalar;
                            session.SimpleAudioVolume.Mute = false;
                            found = true;
                        }
                    }

                    return found;
                }
                catch { }
            }

            return false;
        }

        public bool ToggleAppMute(string[]? processKeywords, string fallbackKeyword)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var dev = GetPlaybackDevice(forceRebind: attempt > 0);
                    if (dev == null) return false;

                    dev.AudioSessionManager.RefreshSessions();
                    var sessions = dev.AudioSessionManager.Sessions;

                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var session = sessions[i];
                        uint pid = session.GetProcessID;
                        if (pid == 0) continue;

                        string procName = ProcessHelper.TryGetProcessNameById(pid) ?? "";
                        if (IsMatch(procName, processKeywords, fallbackKeyword))
                        {
                            session.SimpleAudioVolume.Mute = !session.SimpleAudioVolume.Mute;
                            return session.SimpleAudioVolume.Mute;
                        }
                    }
                    return false;
                }
                catch { }
            }
            return false;
        }

        private static bool IsMatch(string procName, string[]? processKeywords, string fallbackKeyword)
        {
            if (string.IsNullOrEmpty(procName)) return false;

            if (processKeywords != null && processKeywords.Length > 0)
            {
                foreach (var kw in processKeywords)
                {
                    if (string.IsNullOrEmpty(kw)) continue;
                    if (procName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            if (!string.IsNullOrEmpty(fallbackKeyword))
            {
                if (fallbackKeyword.Contains("Яндекс", StringComparison.OrdinalIgnoreCase) || 
                    fallbackKeyword.Contains("Yandex", StringComparison.OrdinalIgnoreCase))
                {
                    return procName.Contains("Яндекс", StringComparison.OrdinalIgnoreCase) ||
                           procName.Contains("Yandex", StringComparison.OrdinalIgnoreCase) ||
                           procName.Contains("browser", StringComparison.OrdinalIgnoreCase);
                }

                if (fallbackKeyword.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
                {
                    return procName.Contains("Spotify", StringComparison.OrdinalIgnoreCase);
                }

                if (fallbackKeyword.Contains("Opera", StringComparison.OrdinalIgnoreCase))
                {
                    return procName.Contains("opera", StringComparison.OrdinalIgnoreCase);
                }

                return procName.Contains(fallbackKeyword, StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        public List<AudioOutputDeviceInfo> GetOutputDevices()
        {
            var result = new List<AudioOutputDeviceInfo>();
            lock (_deviceLock)
            {
                if (_disposed || _deviceEnumerator == null) return result;
                try
                {
                    string defaultId = string.Empty;
                    try
                    {
                        using var def = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                        defaultId = def?.ID ?? string.Empty;
                    }
                    catch { }

                    var endpoints = _deviceEnumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                    foreach (var ep in endpoints)
                    {
                        try
                        {
                            string id = ep.ID;
                            string full = ep.FriendlyName ?? "Аудиоустройство";
                            string shortName = full;
                            int paren = full.IndexOf('(');
                            if (paren > 2) shortName = full.Substring(0, paren).Trim();

                            bool isDef = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                            string cat = ClassifyOutputCategory(full);
                            result.Add(new AudioOutputDeviceInfo(id, shortName, full, isDef, cat));
                        }
                        catch { }
                        finally
                        {
                            try { ep.Dispose(); } catch { }
                        }
                    }
                }
                catch { }
            }

            result.Sort((a, b) =>
            {
                if (a.IsDefault != b.IsDefault) return a.IsDefault ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        public bool SetDefaultOutputDevice(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return false;
            try
            {
                var clsid = new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9");
                var policyType = Type.GetTypeFromCLSID(clsid);
                if (policyType == null) return false;
                var obj = Activator.CreateInstance(policyType);
                if (obj is not IPolicyConfig policy) return false;

                int hr1 = policy.SetDefaultEndpoint(deviceId, Role.Console);
                policy.SetDefaultEndpoint(deviceId, Role.Multimedia);
                policy.SetDefaultEndpoint(deviceId, Role.Communications);
                Marshal.ReleaseComObject(obj);

                RebindPlaybackDevice();
                return hr1 == 0;
            }
            catch
            {
                return false;
            }
        }

        private static string ClassifyOutputCategory(string friendlyName)
        {
            string s = (friendlyName ?? "").ToLowerInvariant();
            if (s.Contains("наушник") || s.Contains("headphone") || s.Contains("headset") ||
                s.Contains("airpods") || s.Contains("buds") || s.Contains("earphone") || s.Contains("hyperx") || s.Contains("arctis"))
                return "Headphones";
            if (s.Contains("hdmi") || s.Contains("displayport") || s.Contains("monitor") ||
                s.Contains("tv") || s.Contains("nvidia") || s.Contains("amd high def") || s.Contains("lg ") || s.Contains("samsung"))
                return "Monitor";
            if (s.Contains("динамик") || s.Contains("speaker") || s.Contains("realtek"))
                return "Speaker";
            return "Device";
        }

        public void Dispose()
        {
            lock (_deviceLock)
            {
                if (_disposed) return;
                _disposed = true;
                try
                {
                    DetachPlaybackDevice_Locked();
                    DetachNotificationClient_Locked();
                    if (_deviceEnumerator != null)
                    {
                        _deviceEnumerator.Dispose();
                        _deviceEnumerator = null;
                    }
                }
                catch { }
            }
        }
    }
}
