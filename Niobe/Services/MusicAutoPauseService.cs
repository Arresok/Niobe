using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Windows.Media.Control;

namespace Niobe.Services
{
    public sealed record MediaSessionSummary(
        string AppId,
        string DisplayName,
        string RoleLabel,
        string StatusLabel,
        string Title);

    public sealed record MusicAutoPauseSnapshot(
        bool IsEnabled,
        bool IsPausedByService,
        string RailStatus,
        string DetailStatus,
        string ActivePlayerName,
        string ActiveTrackTitle,
        string LastTriggerText,
        List<MediaSessionSummary> DetectedSessions);

    /// <summary>
    /// Universal hybrid SMTC + WASAPI auto-pause service.
    /// Pauses any desktop music player (Spotify, Yandex Music, Apple Music, YT Music, VK Music, AIMP, etc.)
    /// when any browser (Opera/GX, Chrome, Edge, Firefox, Yandex Browser, Brave, Vivaldi, Arc, Zen, etc.)
    /// plays video or audio, protecting quiet scenes via SMTC status and handling manual user overrides.
    /// </summary>
    public sealed class MusicAutoPauseService : IDisposable
    {
        private const float PeakThreshold = 0.005f;
        private const int CheckIntervalMs = 200;
        private const int ManualOverrideGraceMs = 700;
        private const int ManualOverrideClearMs = 1000;

        private static readonly string[] BrowserTokens =
        {
            "opera",
            "chrome",
            "msedge",
            "edge",
            "firefox",
            "brave",
            "vivaldi",
            "arc",
            "zen",
            "waterfox",
            "librewolf",
            "floorp",
            "thorium",
            "chromium",
            "maxthon",
            "centbrowser",
            "iridium",
            "sidekick",
            "yandex.browser",
            "yandexbrowser"
        };

        private static readonly string[] MusicTokens =
        {
            "yandexmusic",
            "yandex.music",
            "yamusic",
            "ru.yandex.desktop.music",
            "яндекс музыка",
            "яндекс.музыка",
            "spotify",
            "applemusic",
            "appleinc.applemusic",
            "cider",
            "itunes",
            "ytmdesktop",
            "youtube music",
            "youtubemusic",
            "pear-desktop",
            "th-ch",
            "vkmusic",
            "vk music",
            "deezer",
            "tidal",
            "soundcloud",
            "amazonmusic",
            "qobuz",
            "aimp",
            "foobar2000",
            "musicbee",
            "winamp",
            "dopamine",
            "audacious",
            "zunemusic",
            "microsoft.zunemusic",
            "plexamp"
        };

        public enum AppRole
        {
            Other,
            Browser,
            MusicPlayer
        }

        private readonly object _stateLock = new();
        private CancellationTokenSource? _loopCts;
        private Task? _loopTask;
        private bool _disposed;

        private volatile bool _isEnabled;
        private volatile int _videoCooldownMs = 1000;
        private volatile int _silenceCooldownMs = 2500;

        private GlobalSystemMediaTransportControlsSessionManager? _smtcManager;
        private MMDeviceEnumerator? _deviceEnumerator;
        private MMDevice? _defaultDevice;
        private DateTime _lastDeviceRefreshUtc = DateTime.MinValue;
        private DateTime _lastSessionsRefreshUtc = DateTime.MinValue;
        private DateTime _lastSmtcRefreshUtc = DateTime.MinValue;
        private DateTime _lastPidPruneUtc = DateTime.MinValue;
        private readonly Dictionary<int, (string Name, bool IsBrowser)> _pidCache = new();
        private readonly Dictionary<string, (string Title, DateTime FetchedUtc)> _titleCache = new(StringComparer.OrdinalIgnoreCase);

        private bool _wasPausedByUs;
        private bool _manualOverrideActive;
        private DateTime _pausedAtUtc = DateTime.MinValue;
        private string _pausedAppId = string.Empty;
        private string _pausedPlayerName = string.Empty;
        private string _pausedTrackTitle = string.Empty;
        private string _lastTriggerText = string.Empty;
        private int _silenceAccumulatedMs;
        private int _overrideClearAccumulatedMs;
        private string _lastEmittedSignature = string.Empty;
        private MusicAutoPauseSnapshot _currentSnapshot = new(
            false, false, "Выключено", "Выключено", "", "", "", new());

        public event Action<MusicAutoPauseSnapshot>? StateChanged;

        public MusicAutoPauseSnapshot CurrentSnapshot
        {
            get
            {
                lock (_stateLock) return _currentSnapshot;
            }
        }

        public static AppRole ClassifyApp(string? appIdOrProcessName)
        {
            if (string.IsNullOrWhiteSpace(appIdOrProcessName))
                return AppRole.Other;

            string raw = appIdOrProcessName.Trim().ToLowerInvariant();

            // Strip executable suffix for exact checks like "browser.exe"
            string baseName = raw.EndsWith(".exe", StringComparison.Ordinal)
                ? raw.Substring(0, raw.Length - 4)
                : raw;

            // Explicit Yandex Browser check (must happen BEFORE generic "yandex" music check)
            if (baseName == "browser" ||
                raw.Contains("yandex.browser", StringComparison.Ordinal) ||
                raw.Contains("yandexbrowser", StringComparison.Ordinal) ||
                raw.Contains("яндекс браузер", StringComparison.Ordinal) ||
                raw.Contains("yandex\\yandexbrowser", StringComparison.Ordinal))
            {
                return AppRole.Browser;
            }

            // Explicit music player tokens
            foreach (var token in MusicTokens)
            {
                if (raw.Contains(token, StringComparison.Ordinal))
                    return AppRole.MusicPlayer;
            }

            // Generic "yandex" (not browser) maps to Yandex Music desktop app
            if (raw.Contains("yandex", StringComparison.Ordinal) && !raw.Contains("browser", StringComparison.Ordinal))
                return AppRole.MusicPlayer;

            // Browser tokens (careful with "edge" inside unrelated words like "knowledge")
            foreach (var token in BrowserTokens)
            {
                if (token == "edge")
                {
                    if (baseName == "edge" || raw.Contains("msedge", StringComparison.Ordinal) || raw.Contains("microsoft.edge", StringComparison.Ordinal))
                        return AppRole.Browser;
                    continue;
                }
                if (token == "arc")
                {
                    if (baseName == "arc" || raw.Contains("thebrowser.arc", StringComparison.Ordinal) || raw.Contains("\\arc.exe", StringComparison.Ordinal))
                        return AppRole.Browser;
                    continue;
                }
                if (token == "zen")
                {
                    if (baseName == "zen" || raw.Contains("zen-browser", StringComparison.Ordinal) || raw.Contains("zenbrowser", StringComparison.Ordinal) || raw.Contains("zen.exe", StringComparison.Ordinal))
                        return AppRole.Browser;
                    continue;
                }
                if (raw.Contains(token, StringComparison.Ordinal))
                    return AppRole.Browser;
            }

            return AppRole.Other;
        }

        public static string GetFriendlyName(string? appIdOrProcessName)
        {
            if (string.IsNullOrWhiteSpace(appIdOrProcessName))
                return "Неизвестно";

            string raw = appIdOrProcessName.Trim().ToLowerInvariant();
            if (raw.Contains("yandex", StringComparison.Ordinal) && (raw.Contains("browser", StringComparison.Ordinal) || raw.EndsWith("browser.exe", StringComparison.Ordinal)))
                return "Яндекс Браузер";
            if (raw == "browser" || raw == "browser.exe") return "Яндекс Браузер";
            if (raw.Contains("yandex", StringComparison.Ordinal) || raw.Contains("yamusic", StringComparison.Ordinal))
                return "Яндекс Музыка";
            if (raw.Contains("spotify", StringComparison.Ordinal)) return "Spotify";
            if (raw.Contains("applemusic", StringComparison.Ordinal) || raw.Contains("appleinc.applemusic", StringComparison.Ordinal)) return "Apple Music";
            if (raw.Contains("cider", StringComparison.Ordinal)) return "Cider";
            if (raw.Contains("itunes", StringComparison.Ordinal)) return "iTunes";
            if (raw.Contains("ytmdesktop", StringComparison.Ordinal) || raw.Contains("youtube music", StringComparison.Ordinal) || raw.Contains("youtubemusic", StringComparison.Ordinal) || raw.Contains("pear-desktop", StringComparison.Ordinal)) return "YouTube Music";
            if (raw.Contains("vkmusic", StringComparison.Ordinal) || raw.Contains("vk music", StringComparison.Ordinal)) return "VK Музыка";
            if (raw.Contains("deezer", StringComparison.Ordinal)) return "Deezer";
            if (raw.Contains("tidal", StringComparison.Ordinal)) return "Tidal";
            if (raw.Contains("soundcloud", StringComparison.Ordinal)) return "SoundCloud";
            if (raw.Contains("amazonmusic", StringComparison.Ordinal)) return "Amazon Music";
            if (raw.Contains("qobuz", StringComparison.Ordinal)) return "Qobuz";
            if (raw.Contains("aimp", StringComparison.Ordinal)) return "AIMP";
            if (raw.Contains("foobar2000", StringComparison.Ordinal)) return "foobar2000";
            if (raw.Contains("musicbee", StringComparison.Ordinal)) return "MusicBee";
            if (raw.Contains("winamp", StringComparison.Ordinal)) return "Winamp";
            if (raw.Contains("dopamine", StringComparison.Ordinal)) return "Dopamine";
            if (raw.Contains("audacious", StringComparison.Ordinal)) return "Audacious";
            if (raw.Contains("zunemusic", StringComparison.Ordinal)) return "Media Player";
            if (raw.Contains("plexamp", StringComparison.Ordinal)) return "Plexamp";

            if (raw.Contains("opera", StringComparison.Ordinal)) return raw.Contains("gx", StringComparison.Ordinal) ? "Opera GX" : "Opera";
            if (raw.Contains("msedge", StringComparison.Ordinal) || raw.Contains("microsoft.edge", StringComparison.Ordinal)) return "Microsoft Edge";
            if (raw.Contains("chrome", StringComparison.Ordinal)) return "Google Chrome";
            if (raw.Contains("firefox", StringComparison.Ordinal)) return "Firefox";
            if (raw.Contains("brave", StringComparison.Ordinal)) return "Brave";
            if (raw.Contains("vivaldi", StringComparison.Ordinal)) return "Vivaldi";
            if (raw.Contains("waterfox", StringComparison.Ordinal)) return "Waterfox";
            if (raw.Contains("librewolf", StringComparison.Ordinal)) return "LibreWolf";
            if (raw.Contains("floorp", StringComparison.Ordinal)) return "Floorp";
            if (raw.Contains("thorium", StringComparison.Ordinal)) return "Thorium";
            if (raw.Contains("chromium", StringComparison.Ordinal)) return "Chromium";
            if (raw.Contains("zen", StringComparison.Ordinal)) return "Zen Browser";
            if (raw.Contains("arc", StringComparison.Ordinal)) return "Arc";

            string cleaned = appIdOrProcessName.Trim();
            int bang = cleaned.IndexOf('!');
            if (bang > 0) cleaned = cleaned.Substring(0, bang);
            if (cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned.Substring(0, cleaned.Length - 4);
            return cleaned.Length > 24 ? cleaned.Substring(0, 24) : cleaned;
        }

        public void Configure(bool enabled, int videoCooldownMs = 1000, int silenceCooldownMs = 2500)
        {
            if (_disposed) return;

            _videoCooldownMs = Math.Clamp(videoCooldownMs, 300, 10000);
            _silenceCooldownMs = Math.Clamp(silenceCooldownMs, 500, 15000);

            if (enabled == _isEnabled)
            {
                if (enabled)
                    _ = RefreshSnapshotNowAsync();
                return;
            }

            _isEnabled = enabled;
            if (enabled)
            {
                StartLoop();
            }
            else
            {
                StopLoopAndResume();
                EmitSnapshot(new MusicAutoPauseSnapshot(
                    false, false, "Выключено", "Выключено", "", "", _lastTriggerText, new()), force: true);
            }
        }

        public async Task RefreshSnapshotNowAsync()
        {
            if (_disposed) return;
            try
            {
                var mgr = await EnsureSmtcManagerAsync(force: true).ConfigureAwait(false);
                var summaries = await ReadSessionSummariesAsync(mgr).ConfigureAwait(false);
                var snap = BuildSnapshot(summaries);
                EmitSnapshot(snap, force: true);
            }
            catch { }
        }

        private void StartLoop()
        {
            StopLoopInternal(cancelOnly: true);
            var cts = new CancellationTokenSource();
            _loopCts = cts;
            _loopTask = Task.Run(() => MonitorLoopAsync(cts.Token));
        }

        private void StopLoopAndResume()
        {
            StopLoopInternal(cancelOnly: true);

            if (_wasPausedByUs)
            {
                try
                {
                    var mgr = _smtcManager;
                    if (mgr != null && !string.IsNullOrWhiteSpace(_pausedAppId))
                    {
                        var target = mgr.GetSessions()?.FirstOrDefault(s =>
                            string.Equals(s.SourceAppUserModelId, _pausedAppId, StringComparison.OrdinalIgnoreCase));
                        if (target != null)
                        {
                            target.TryPlayAsync().AsTask().Wait(600);
                        }
                    }
                }
                catch { }
            }

            ResetTrackingState();
            ReleaseAudioResources();
        }

        private void StopLoopInternal(bool cancelOnly)
        {
            var cts = Interlocked.Exchange(ref _loopCts, null);
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
            if (!cancelOnly)
            {
                _loopTask = null;
            }
        }

        private void ResetTrackingState()
        {
            _wasPausedByUs = false;
            _manualOverrideActive = false;
            _pausedAppId = string.Empty;
            _pausedPlayerName = string.Empty;
            _pausedTrackTitle = string.Empty;
            _silenceAccumulatedMs = 0;
            _overrideClearAccumulatedMs = 0;
        }

        private async Task MonitorLoopAsync(CancellationToken ct)
        {
            try
            {
                await EnsureSmtcManagerAsync(force: true).ConfigureAwait(false);
                while (!ct.IsCancellationRequested && _isEnabled)
                {
                    try
                    {
                        await TickAsync(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { break; }
                    catch { }

                    await Task.Delay(CheckIntervalMs, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        }

        private async Task<GlobalSystemMediaTransportControlsSessionManager?> EnsureSmtcManagerAsync(bool force = false)
        {
            if (!force && _smtcManager != null && (DateTime.UtcNow - _lastSmtcRefreshUtc).TotalSeconds < 5)
                return _smtcManager;

            try
            {
                _smtcManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);
                _lastSmtcRefreshUtc = DateTime.UtcNow;
            }
            catch { }
            return _smtcManager;
        }

        private async Task TickAsync(CancellationToken ct)
        {
            var mgr = await EnsureSmtcManagerAsync(force: false).ConfigureAwait(false);
            IReadOnlyList<GlobalSystemMediaTransportControlsSession>? sessions = null;
            try
            {
                sessions = mgr?.GetSessions();
            }
            catch
            {
                _smtcManager = null;
                sessions = null;
            }

            bool hasBrowserSmtcSession = false;
            bool browserSmtcPlaying = false;
            string activeBrowserName = string.Empty;
            string activeBrowserTitle = string.Empty;
            GlobalSystemMediaTransportControlsSession? playingMusicSession = null;
            GlobalSystemMediaTransportControlsSession? trackedPausedSession = null;
            var summaries = new List<MediaSessionSummary>();

            if (sessions != null)
            {
                foreach (var s in sessions)
                {
                    ct.ThrowIfCancellationRequested();
                    string appId;
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus status;
                    try
                    {
                        appId = s.SourceAppUserModelId ?? string.Empty;
                        status = s.GetPlaybackInfo().PlaybackStatus;
                    }
                    catch
                    {
                        continue;
                    }

                    var role = ClassifyApp(appId);
                    string friendly = GetFriendlyName(appId);
                    bool isPlaying = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    string title = string.Empty;

                    if (isPlaying || role != AppRole.Other)
                    {
                        title = await TryGetTitleAsync(s).ConfigureAwait(false);
                    }

                    if (role == AppRole.Browser)
                    {
                        hasBrowserSmtcSession = true;
                        if (isPlaying)
                        {
                            browserSmtcPlaying = true;
                            activeBrowserName = friendly;
                            activeBrowserTitle = title;
                        }
                    }
                    else if (role == AppRole.MusicPlayer)
                    {
                        if (isPlaying && playingMusicSession == null)
                            playingMusicSession = s;
                        if (_wasPausedByUs && string.Equals(appId, _pausedAppId, StringComparison.OrdinalIgnoreCase))
                            trackedPausedSession = s;
                    }

                    if (role != AppRole.Other)
                    {
                        summaries.Add(new MediaSessionSummary(
                            appId,
                            friendly,
                            role == AppRole.Browser ? "Браузер" : "Плеер",
                            isPlaying ? "Играет" : status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused ? "Пауза" : "Стоп",
                            title));
                    }
                }
            }

            // WASAPI peak metering for browser audio without SMTC (e.g. sound effects, web players)
            var (browserPeak, peakBrowserName) = GetMaxBrowserAudioPeak();
            bool browserActive = browserSmtcPlaying || browserPeak > PeakThreshold;
            if (!browserSmtcPlaying && browserPeak > PeakThreshold && !string.IsNullOrEmpty(peakBrowserName))
            {
                activeBrowserName = peakBrowserName;
            }

            if (browserActive)
            {
                _silenceAccumulatedMs = 0;
                _overrideClearAccumulatedMs = 0;

                if (_wasPausedByUs && trackedPausedSession != null)
                {
                    // Detect manual resume by user so we don't fight them
                    bool userResumed = false;
                    try
                    {
                        if ((DateTime.UtcNow - _pausedAtUtc).TotalMilliseconds >= ManualOverrideGraceMs)
                        {
                            var curStatus = trackedPausedSession.GetPlaybackInfo().PlaybackStatus;
                            userResumed = curStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                        }
                    }
                    catch { }

                    if (userResumed)
                    {
                        _wasPausedByUs = false;
                        _manualOverrideActive = true;
                        _lastTriggerText = $"Ручное возобновление ({_pausedPlayerName})";
                    }
                }
                else if (!_wasPausedByUs && !_manualOverrideActive && playingMusicSession != null)
                {
                    string musicAppId = playingMusicSession.SourceAppUserModelId ?? string.Empty;
                    string musicName = GetFriendlyName(musicAppId);
                    string musicTitle = await TryGetTitleAsync(playingMusicSession, bypassCache: true).ConfigureAwait(false);

                    // Self-exclusion guard
                    if (!string.Equals(musicAppId, activeBrowserName, StringComparison.OrdinalIgnoreCase))
                    {
                        bool pausedOk = false;
                        try
                        {
                            pausedOk = await playingMusicSession.TryPauseAsync().AsTask().ConfigureAwait(false);
                        }
                        catch { }

                        if (pausedOk)
                        {
                            _wasPausedByUs = true;
                            _pausedAtUtc = DateTime.UtcNow;
                            _pausedAppId = musicAppId;
                            _pausedPlayerName = musicName;
                            _pausedTrackTitle = musicTitle;
                            string timeStr = DateTime.Now.ToString("HH:mm:ss");
                            _lastTriggerText = !string.IsNullOrWhiteSpace(activeBrowserTitle)
                                ? $"[{timeStr}] {activeBrowserName}: «{TrimTitle(activeBrowserTitle)}» → пауза {musicName}"
                                : $"[{timeStr}] Звук в {activeBrowserName} → пауза {musicName}";
                        }
                    }
                }
            }
            else
            {
                if (_manualOverrideActive)
                {
                    _overrideClearAccumulatedMs += CheckIntervalMs;
                    if (_overrideClearAccumulatedMs >= ManualOverrideClearMs)
                    {
                        _manualOverrideActive = false;
                        _overrideClearAccumulatedMs = 0;
                    }
                }

                if (_wasPausedByUs)
                {
                    _silenceAccumulatedMs += CheckIntervalMs;
                    int targetCooldown = hasBrowserSmtcSession ? _videoCooldownMs : _silenceCooldownMs;
                    if (_silenceAccumulatedMs >= targetCooldown)
                    {
                        if (trackedPausedSession == null && sessions != null)
                        {
                            trackedPausedSession = sessions.FirstOrDefault(s =>
                                string.Equals(s.SourceAppUserModelId, _pausedAppId, StringComparison.OrdinalIgnoreCase));
                        }

                        bool resumedOk = false;
                        if (trackedPausedSession != null)
                        {
                            try
                            {
                                resumedOk = await trackedPausedSession.TryPlayAsync().AsTask().ConfigureAwait(false);
                            }
                            catch { }
                        }

                        if (resumedOk)
                        {
                            string timeStr = DateTime.Now.ToString("HH:mm:ss");
                            _lastTriggerText = hasBrowserSmtcSession
                                ? $"[{timeStr}] Видео на паузе → продолжено {_pausedPlayerName}"
                                : $"[{timeStr}] Тишина в браузере → продолжено {_pausedPlayerName}";
                        }
                        ResetTrackingState();
                    }
                }
            }

            EmitSnapshot(BuildSnapshot(summaries), force: false);
        }

        private async Task<List<MediaSessionSummary>> ReadSessionSummariesAsync(GlobalSystemMediaTransportControlsSessionManager? mgr)
        {
            var list = new List<MediaSessionSummary>();
            if (mgr == null) return list;
            IReadOnlyList<GlobalSystemMediaTransportControlsSession>? sessions;
            try
            {
                sessions = mgr.GetSessions();
            }
            catch
            {
                return list;
            }
            if (sessions == null) return list;

            foreach (var s in sessions)
            {
                try
                {
                    string appId = s.SourceAppUserModelId ?? string.Empty;
                    var role = ClassifyApp(appId);
                    if (role == AppRole.Other) continue;
                    var status = s.GetPlaybackInfo().PlaybackStatus;
                    string title = await TryGetTitleAsync(s, bypassCache: true).ConfigureAwait(false);
                    list.Add(new MediaSessionSummary(
                        appId,
                        GetFriendlyName(appId),
                        role == AppRole.Browser ? "Браузер" : "Плеер",
                        status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing ? "Играет"
                            : status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused ? "Пауза" : "Стоп",
                        title));
                }
                catch { }
            }
            return list;
        }

        private MusicAutoPauseSnapshot BuildSnapshot(List<MediaSessionSummary> summaries)
        {
            int players = summaries.Count(s => s.RoleLabel == "Плеер");
            int browsers = summaries.Count(s => s.RoleLabel == "Браузер");

            string railStatus = !_isEnabled
                ? "Выключено"
                : _wasPausedByUs
                    ? $"Пауза: {_pausedPlayerName}"
                    : players > 0
                        ? $"Активно · {players} плеер"
                        : "Активно · ожидание";

            string detailStatus = !_isEnabled
                ? "Выключено"
                : _wasPausedByUs
                    ? $"Музыка на паузе из-за видео ({_pausedPlayerName})"
                    : $"Отслеживается · плееров: {players}, браузеров: {browsers}";

            return new MusicAutoPauseSnapshot(
                _isEnabled,
                _wasPausedByUs,
                railStatus,
                detailStatus,
                _pausedPlayerName,
                _pausedTrackTitle,
                _lastTriggerText,
                summaries);
        }

        private void EmitSnapshot(MusicAutoPauseSnapshot snap, bool force)
        {
            string sig = $"{snap.IsEnabled}|{snap.IsPausedByService}|{snap.RailStatus}|{snap.DetailStatus}|{snap.LastTriggerText}|" +
                         string.Join(";", snap.DetectedSessions.Select(x => $"{x.AppId}:{x.StatusLabel}:{x.Title}"));

            if (!force && sig == _lastEmittedSignature) return;
            _lastEmittedSignature = sig;

            lock (_stateLock)
            {
                _currentSnapshot = snap;
            }
            try { StateChanged?.Invoke(snap); } catch { }
        }

        private (float Peak, string BrowserName) GetMaxBrowserAudioPeak()
        {
            float maxPeak = 0f;
            string peakName = string.Empty;

            try
            {
                if (_deviceEnumerator == null)
                    _deviceEnumerator = new MMDeviceEnumerator();

                if (_defaultDevice == null || (DateTime.UtcNow - _lastDeviceRefreshUtc).TotalSeconds >= 10)
                {
                    _lastDeviceRefreshUtc = DateTime.UtcNow;
                    try { _defaultDevice?.Dispose(); } catch { }
                    _defaultDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                }

                if ((DateTime.UtcNow - _lastPidPruneUtc).TotalSeconds >= 30)
                {
                    _lastPidPruneUtc = DateTime.UtcNow;
                    _pidCache.Clear();
                }

                var mgrAudio = _defaultDevice?.AudioSessionManager;
                if (mgrAudio == null) return (0f, string.Empty);

                if ((DateTime.UtcNow - _lastSessionsRefreshUtc).TotalMilliseconds >= 1500)
                {
                    _lastSessionsRefreshUtc = DateTime.UtcNow;
                    try { mgrAudio.RefreshSessions(); } catch { }
                }

                var sessions = mgrAudio.Sessions;
                if (sessions == null) return (0f, string.Empty);

                for (int i = 0; i < sessions.Count; i++)
                {
                    var sess = sessions[i];
                    if (sess == null) continue;
                    try
                    {
                        if (sess.State != AudioSessionState.AudioSessionStateActive) continue;
                        if (sess.SimpleAudioVolume != null && sess.SimpleAudioVolume.Mute) continue;

                        int pid = (int)sess.GetProcessID;
                        if (pid <= 0) continue;

                        if (!_pidCache.TryGetValue(pid, out var info))
                        {
                            string procName = string.Empty;
                            try
                            {
                                using var p = Process.GetProcessById(pid);
                                procName = p.ProcessName ?? string.Empty;
                            }
                            catch { }
                            bool isBrowser = ClassifyApp(procName) == AppRole.Browser;
                            info = (procName, isBrowser);
                            _pidCache[pid] = info;
                        }

                        if (!info.IsBrowser) continue;

                        float peak = sess.AudioMeterInformation?.MasterPeakValue ?? 0f;
                        if (peak > maxPeak)
                        {
                            maxPeak = peak;
                            peakName = GetFriendlyName(info.Name);
                        }
                    }
                    catch { }
                }
            }
            catch
            {
                // Device invalidated or changed (e.g. headphones unplugged); re-acquire next tick
                try { _defaultDevice?.Dispose(); } catch { }
                _defaultDevice = null;
                _lastDeviceRefreshUtc = DateTime.MinValue;
            }

            return (maxPeak, peakName);
        }

        private async Task<string> TryGetTitleAsync(GlobalSystemMediaTransportControlsSession session, bool bypassCache = false)
        {
            string key = string.Empty;
            try { key = session.SourceAppUserModelId ?? string.Empty; } catch { }

            if (!bypassCache && !string.IsNullOrEmpty(key) &&
                _titleCache.TryGetValue(key, out var cached) &&
                (DateTime.UtcNow - cached.FetchedUtc).TotalSeconds < 2.0)
            {
                return cached.Title;
            }

            try
            {
                var props = await session.TryGetMediaPropertiesAsync().AsTask().ConfigureAwait(false);
                string title = (props == null || string.IsNullOrWhiteSpace(props.Title))
                    ? string.Empty
                    : (!string.IsNullOrWhiteSpace(props.Artist) ? $"{props.Artist} — {props.Title}" : props.Title);

                if (!string.IsNullOrEmpty(key))
                    _titleCache[key] = (title, DateTime.UtcNow);
                return title;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string TrimTitle(string s) => s.Length > 34 ? s.Substring(0, 34) + "…" : s;

        private void ReleaseAudioResources()
        {
            try { _defaultDevice?.Dispose(); } catch { }
            _defaultDevice = null;
            try { _deviceEnumerator?.Dispose(); } catch { }
            _deviceEnumerator = null;
            _pidCache.Clear();
            _titleCache.Clear();
            _lastSessionsRefreshUtc = DateTime.MinValue;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _isEnabled = false;
            StopLoopAndResume();
        }
    }
}
