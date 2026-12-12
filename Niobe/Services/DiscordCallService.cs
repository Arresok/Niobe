using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Niobe.Helpers;
using Niobe.Native;

namespace Niobe.Services
{
    public sealed class DiscordCallService : IDisposable
    {
        private static readonly string[] DiscordProcessNames =
        {
            "Discord",
            "DiscordPTB",
            "DiscordCanary",
            "Vesktop",
            "Equibop",
            "Legcord"
        };

        private const string MicConsentNonPackagedPath =
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone\NonPackaged";

        private readonly DispatcherTimer _pollTimer;
        private readonly object _audioLock = new();
        private MMDeviceEnumerator? _enumerator;
        private MMDevice? _captureDevice;
        private DateTime _callStartUtc = DateTime.MinValue;
        private int _probeInFlight;
        private int _lastDiscordPid;
        private bool _enabled = true;
        private bool _disposed;

        public bool IsInCall { get; private set; }
        public bool IsMicMuted { get; private set; }
        public bool IsSpeaking { get; private set; }
        public TimeSpan CallDuration => IsInCall && _callStartUtc != DateTime.MinValue
            ? DateTime.UtcNow - _callStartUtc
            : TimeSpan.Zero;

        public event Action? StateChanged;

        public DiscordCallService()
        {
            _pollTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(1800)
            };
            _pollTimer.Tick += async (s, e) => await PollAsync();
        }

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            if (!enabled)
            {
                _pollTimer.Stop();
                bool wasInCall = IsInCall;
                IsInCall = false;
                IsSpeaking = false;
                _callStartUtc = DateTime.MinValue;
                if (wasInCall) StateChanged?.Invoke();
                return;
            }

            if (!_pollTimer.IsEnabled && !_disposed)
            {
                _pollTimer.Start();
                _ = PollAsync();
            }
        }

        public bool ToggleMicMute()
        {
            try
            {
                lock (_audioLock)
                {
                    EnsureCaptureDevice();
                    if (_captureDevice != null)
                    {
                        bool next = !_captureDevice.AudioEndpointVolume.Mute;
                        _captureDevice.AudioEndpointVolume.Mute = next;
                        IsMicMuted = next;
                        StateChanged?.Invoke();
                        return next;
                    }
                }
            }
            catch
            {
                ResetCaptureDevice();
            }
            return IsMicMuted;
        }

        public void FocusDiscordWindow()
        {
            try
            {
                foreach (string name in DiscordProcessNames)
                {
                    var procs = Process.GetProcessesByName(name);
                    try
                    {
                        foreach (var proc in procs)
                        {
                            if (proc.MainWindowHandle != IntPtr.Zero)
                            {
                                Win32.ShowWindow(proc.MainWindowHandle, Win32.SW_RESTORE);
                                Win32.SetForegroundWindow(proc.MainWindowHandle);
                                return;
                            }
                        }
                    }
                    finally
                    {
                        foreach (var p in procs) p.Dispose();
                    }
                }
            }
            catch { }
        }

        private async Task PollAsync()
        {
            if (_disposed || !_enabled) return;
            if (Interlocked.CompareExchange(ref _probeInFlight, 1, 0) != 0) return;

            try
            {
                var result = await Task.Run(ProbeDiscordCallState);
                if (_disposed || !_enabled) return;

                bool prevInCall = IsInCall;
                bool prevMuted = IsMicMuted;
                bool prevSpeaking = IsSpeaking;

                if (result.inCall)
                {
                    if (!IsInCall || _callStartUtc == DateTime.MinValue)
                    {
                        _callStartUtc = DateTime.UtcNow;
                    }
                    IsInCall = true;
                }
                else
                {
                    IsInCall = false;
                    _callStartUtc = DateTime.MinValue;
                }

                IsMicMuted = result.micMuted;
                IsSpeaking = result.inCall && !result.micMuted && result.speaking;

                // Faster tick only while in active call to keep speaking dot + timer crisp
                TimeSpan desiredInterval = IsInCall
                    ? TimeSpan.FromMilliseconds(700)
                    : (result.discordRunning ? TimeSpan.FromMilliseconds(1800) : TimeSpan.FromMilliseconds(2500));
                if (_pollTimer.Interval != desiredInterval)
                {
                    _pollTimer.Interval = desiredInterval;
                }

                if (IsInCall || prevInCall != IsInCall || prevMuted != IsMicMuted || prevSpeaking != IsSpeaking)
                {
                    StateChanged?.Invoke();
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _probeInFlight, 0);
            }
        }

        private (bool inCall, bool micMuted, bool speaking, bool discordRunning) ProbeDiscordCallState()
        {
            bool hasDiscordProc = IsAnyDiscordRunningFast();
            if (!hasDiscordProc)
            {
                return (false, false, false, false);
            }

            bool micMuted = false;
            bool activeCaptureSession = false;
            bool speaking = false;

            lock (_audioLock)
            {
                try
                {
                    EnsureCaptureDevice();
                    if (_captureDevice != null)
                    {
                        micMuted = _captureDevice.AudioEndpointVolume.Mute;
                    }
                }
                catch
                {
                    ResetCaptureDevice();
                }

                try
                {
                    _enumerator ??= new MMDeviceEnumerator();
                    var endpoints = _enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
                    try
                    {
                        for (int d = 0; d < endpoints.Count; d++)
                        {
                            using var dev = endpoints[d];
                            try
                            {
                                dev.AudioSessionManager.RefreshSessions();
                                var sessions = dev.AudioSessionManager.Sessions;
                                for (int i = 0; i < sessions.Count; i++)
                                {
                                    var s = sessions[i];
                                    try
                                    {
                                        if (s.State != AudioSessionState.AudioSessionStateActive) continue;
                                        uint pid = s.GetProcessID;
                                        if (pid == 0) continue;

                                        string? procName = ProcessHelper.TryGetProcessNameById(pid);
                                        if (IsDiscordProcessName(procName))
                                        {
                                            activeCaptureSession = true;
                                            try
                                            {
                                                float peak = s.AudioMeterInformation.MasterPeakValue;
                                                if (peak > 0.025f) speaking = true;
                                            }
                                            catch { }

                                            if (!speaking)
                                            {
                                                try
                                                {
                                                    float devPeak = dev.AudioMeterInformation.MasterPeakValue;
                                                    if (devPeak > 0.03f) speaking = true;
                                                }
                                                catch { }
                                            }
                                            break;
                                        }
                                    }
                                    finally
                                    {
                                        (s as IDisposable)?.Dispose();
                                    }
                                }
                            }
                            catch { }
                            if (activeCaptureSession) break;
                        }
                    }
                    finally
                    {
                        (endpoints as IDisposable)?.Dispose();
                    }
                }
                catch { }
            }

            if (!activeCaptureSession)
            {
                activeCaptureSession = CheckMicrophoneConsentRegistryForDiscord();
            }

            return (activeCaptureSession, micMuted, speaking, true);
        }

        private bool IsAnyDiscordRunningFast()
        {
            int cachedPid = _lastDiscordPid;
            if (cachedPid > 0)
            {
                try
                {
                    using var cachedProc = Process.GetProcessById(cachedPid);
                    if (!cachedProc.HasExited && IsDiscordProcessName(cachedProc.ProcessName))
                        return true;
                }
                catch { }
                _lastDiscordPid = 0;
            }

            for (int i = 0; i < DiscordProcessNames.Length; i++)
            {
                var procs = Process.GetProcessesByName(DiscordProcessNames[i]);
                try
                {
                    if (procs.Length > 0)
                    {
                        _lastDiscordPid = procs[0].Id;
                        return true;
                    }
                }
                finally
                {
                    foreach (var p in procs) p.Dispose();
                }
            }
            return false;
        }

        private static bool IsDiscordProcessName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            for (int i = 0; i < DiscordProcessNames.Length; i++)
            {
                if (string.Equals(name, DiscordProcessNames[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool CheckMicrophoneConsentRegistryForDiscord()
        {
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(MicConsentNonPackagedPath, false);
                if (root == null) return false;
                foreach (string subName in root.GetSubKeyNames())
                {
                    if (!subName.Contains("discord", StringComparison.OrdinalIgnoreCase) &&
                        !subName.Contains("vesktop", StringComparison.OrdinalIgnoreCase) &&
                        !subName.Contains("equibop", StringComparison.OrdinalIgnoreCase) &&
                        !subName.Contains("legcord", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    using var sub = root.OpenSubKey(subName, false);
                    object? stopVal = sub?.GetValue("LastUsedTimeStop");
                    if (stopVal is long stopLong && stopLong == 0L)
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private void EnsureCaptureDevice()
        {
            if (_captureDevice != null) return;
            _enumerator ??= new MMDeviceEnumerator();
            try
            {
                _captureDevice = _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            }
            catch
            {
                _captureDevice = _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
            }
        }

        private void ResetCaptureDevice()
        {
            try { _captureDevice?.Dispose(); } catch { }
            _captureDevice = null;
        }

        public void Dispose()
        {
            _disposed = true;
            _pollTimer.Stop();
            lock (_audioLock)
            {
                ResetCaptureDevice();
                try { _enumerator?.Dispose(); } catch { }
                _enumerator = null;
            }
        }
    }
}
