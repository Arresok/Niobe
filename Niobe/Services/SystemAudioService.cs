using System;
using System.Collections.Generic;
using System.Diagnostics;
using NAudio.CoreAudioApi;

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

    public class SystemAudioService : IDisposable
    {
        private MMDeviceEnumerator? _deviceEnumerator;
        private MMDevice? _defaultPlaybackDevice;

        public event EventHandler<(float volume, bool isMuted)>? MasterVolumeChanged;

        public SystemAudioService()
        {
            try
            {
                _deviceEnumerator = new MMDeviceEnumerator();
                InitPlaybackDevice();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to init NAudio audio device: {ex.Message}");
            }
        }

        private void InitPlaybackDevice()
        {
            try
            {
                _deviceEnumerator ??= new MMDeviceEnumerator();
                _defaultPlaybackDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (_defaultPlaybackDevice != null)
                {
                    _defaultPlaybackDevice.AudioEndpointVolume.OnVolumeNotification += AudioEndpointVolume_OnVolumeNotification;
                }
            }
            catch { }
        }

        private void AudioEndpointVolume_OnVolumeNotification(AudioVolumeNotificationData data)
        {
            try
            {
                MasterVolumeChanged?.Invoke(this, (data.MasterVolume * 100f, data.Muted));
            }
            catch { }
        }

        private MMDevice? GetPlaybackDevice()
        {
            if (_defaultPlaybackDevice != null) return _defaultPlaybackDevice;
            InitPlaybackDevice();
            return _defaultPlaybackDevice;
        }

        public float GetVolume()
        {
            try
            {
                var dev = GetPlaybackDevice();
                if (dev != null)
                {
                    return dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100f;
                }
            }
            catch { }
            return 62f;
        }

        public void SetVolume(float volumePercent)
        {
            try
            {
                var dev = GetPlaybackDevice();
                if (dev != null)
                {
                    dev.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(volumePercent / 100f, 0f, 1f);
                }
            }
            catch { }
        }

        public bool IsMuted()
        {
            try
            {
                var dev = GetPlaybackDevice();
                return dev?.AudioEndpointVolume.Mute ?? false;
            }
            catch { return false; }
        }

        public void SetMuted(bool mute)
        {
            try
            {
                var dev = GetPlaybackDevice();
                if (dev != null)
                {
                    dev.AudioEndpointVolume.Mute = mute;
                }
            }
            catch { }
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
            try
            {
                var dev = GetPlaybackDevice();
                if (dev == null) return null;

                dev.AudioSessionManager.RefreshSessions();
                var sessions = dev.AudioSessionManager.Sessions;
                string? bestProc = null;
                float maxPeak = 0.001f;

                for (int i = 0; i < sessions.Count; i++)
                {
                    var s = sessions[i];
                    if (s.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive) continue;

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
                        try
                        {
                            using var proc = Process.GetProcessById((int)pid);
                            bestProc = proc.ProcessName;
                            maxPeak = peak;
                        }
                        catch { }
                    }
                }

                if (!string.IsNullOrEmpty(bestProc))
                {
                    return (bestProc, maxPeak);
                }
            }
            catch { }
            return null;
        }

        public List<AudioSessionItem> GetAllAudioSessions()
        {
            var list = new List<AudioSessionItem>();
            try
            {
                var dev = GetPlaybackDevice();
                if (dev == null) return list;

                dev.AudioSessionManager.RefreshSessions();
                var sessions = dev.AudioSessionManager.Sessions;

                for (int i = 0; i < sessions.Count; i++)
                {
                    var s = sessions[i];
                    uint pid = s.GetProcessID;
                    if (pid == 0) continue;

                    string procName = "";
                    string winTitle = "";
                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        procName = proc.ProcessName;
                        winTitle = proc.MainWindowTitle;
                    }
                    catch { }

                    if (string.IsNullOrEmpty(procName)) continue;
                    if (procName.Equals("Niobe", StringComparison.OrdinalIgnoreCase)) continue;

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
            }
            catch { }
            return list;
        }

        public bool SetSessionVolumeByPid(uint pid, float volumePercent)
        {
            try
            {
                var dev = GetPlaybackDevice();
                if (dev == null) return false;
                var sessions = dev.AudioSessionManager.Sessions;
                float scalar = Math.Clamp(volumePercent / 100f, 0f, 1f);
                for (int i = 0; i < sessions.Count; i++)
                {
                    if (sessions[i].GetProcessID == pid)
                    {
                        sessions[i].SimpleAudioVolume.Volume = scalar;
                        sessions[i].SimpleAudioVolume.Mute = false;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public bool ToggleSessionMuteByPid(uint pid)
        {
            try
            {
                var dev = GetPlaybackDevice();
                if (dev == null) return false;
                var sessions = dev.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    if (sessions[i].GetProcessID == pid)
                    {
                        sessions[i].SimpleAudioVolume.Mute = !sessions[i].SimpleAudioVolume.Mute;
                        return sessions[i].SimpleAudioVolume.Mute;
                    }
                }
            }
            catch { }
            return false;
        }

        public float GetAppVolume(string appKeyword)
        {
            return GetAppVolume(null, appKeyword);
        }

        public float GetAppVolume(string[]? processKeywords, string fallbackKeyword)
        {
            try
            {
                var dev = GetPlaybackDevice();
                if (dev == null) return 100f;

                dev.AudioSessionManager.RefreshSessions();
                var sessions = dev.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    var session = sessions[i];
                    uint pid = session.GetProcessID;
                    if (pid == 0) continue;

                    string procName = "";
                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        procName = proc.ProcessName;
                    }
                    catch { }

                    if (IsMatch(procName, processKeywords, fallbackKeyword))
                    {
                        return session.SimpleAudioVolume.Volume * 100f;
                    }
                }
            }
            catch { }

            return 100f;
        }

        public bool SetAppVolume(string appKeyword, float volumePercent)
        {
            return SetAppVolume(null, appKeyword, volumePercent);
        }

        public bool SetAppVolume(string[]? processKeywords, string fallbackKeyword, float volumePercent)
        {
            bool found = false;
            try
            {
                var dev = GetPlaybackDevice();
                if (dev == null) return false;

                dev.AudioSessionManager.RefreshSessions();
                var sessions = dev.AudioSessionManager.Sessions;
                float scalar = Math.Clamp(volumePercent / 100f, 0f, 1f);

                for (int i = 0; i < sessions.Count; i++)
                {
                    var session = sessions[i];
                    uint pid = session.GetProcessID;
                    if (pid == 0) continue;

                    string procName = "";
                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        procName = proc.ProcessName;
                    }
                    catch { }

                    if (IsMatch(procName, processKeywords, fallbackKeyword))
                    {
                        session.SimpleAudioVolume.Volume = scalar;
                        session.SimpleAudioVolume.Mute = false;
                        found = true;
                    }
                }
            }
            catch { }

            return found;
        }

        public bool ToggleAppMute(string[]? processKeywords, string fallbackKeyword)
        {
            try
            {
                var dev = GetPlaybackDevice();
                if (dev == null) return false;

                dev.AudioSessionManager.RefreshSessions();
                var sessions = dev.AudioSessionManager.Sessions;

                for (int i = 0; i < sessions.Count; i++)
                {
                    var session = sessions[i];
                    uint pid = session.GetProcessID;
                    if (pid == 0) continue;

                    string procName = "";
                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        procName = proc.ProcessName;
                    }
                    catch { }

                    if (IsMatch(procName, processKeywords, fallbackKeyword))
                    {
                        session.SimpleAudioVolume.Mute = !session.SimpleAudioVolume.Mute;
                        return session.SimpleAudioVolume.Mute;
                    }
                }
            }
            catch { }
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

        public void Dispose()
        {
            try
            {
                if (_defaultPlaybackDevice != null)
                {
                    _defaultPlaybackDevice.AudioEndpointVolume.OnVolumeNotification -= AudioEndpointVolume_OnVolumeNotification;
                    _defaultPlaybackDevice.Dispose();
                }
                _deviceEnumerator?.Dispose();
            }
            catch { }
        }
    }
}
