using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Media.Control;

namespace Niobe.Services
{
    public class MediaStateChangedEventArgs : EventArgs
    {
        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public bool IsPlaying { get; set; }
        public bool HasMedia => !string.IsNullOrEmpty(Title);
        public string SourceAppId { get; set; } = string.Empty;
        public AudioSourceInfo SourceInfo { get; set; } = AudioSourceInfo.FromAppIdOrProcess("");
        public bool IsYandexMusic => SourceInfo.IsYandexMusic;
        public byte[]? ThumbnailBytes { get; set; }
        public TimeSpan Position { get; set; } = TimeSpan.Zero;
        public TimeSpan Duration { get; set; } = TimeSpan.Zero;
        public bool CanSeek { get; set; } = true;
    }

    public class SystemMediaService : IDisposable
    {
        private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
        private GlobalSystemMediaTransportControlsSession? _trackedSession;
        private readonly DispatcherTimer _sessionPollTimer = new();
        private bool _disposed;
        public event EventHandler<MediaStateChangedEventArgs>? MediaStateChanged;
        public event EventHandler? TimelineChanged;

        public string CurrentTitle { get; private set; } = "";
        public string CurrentArtist { get; private set; } = "";
        public string CurrentAppId { get; private set; } = "";
        public AudioSourceInfo CurrentSourceInfo { get; private set; } = AudioSourceInfo.FromAppIdOrProcess("");
        public byte[]? CurrentThumbnailBytes { get; private set; }
        public bool IsPlaying { get; private set; }

        public TimeSpan Position { get; set; } = TimeSpan.Zero;
        public TimeSpan Duration { get; set; } = TimeSpan.Zero;
        public bool CanSeek { get; private set; } = true;

        public async Task InitializeAsync()
        {
            try
            {
                _sessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                if (_sessionManager != null)
                {
                    _sessionManager.CurrentSessionChanged += SessionManager_CurrentSessionChanged;
                    _sessionManager.SessionsChanged += SessionManager_SessionsChanged;
                    await UpdateCurrentSessionAsync();
                }

                _sessionPollTimer.Interval = TimeSpan.FromSeconds(2);
                _sessionPollTimer.Tick += async (s, e) =>
                {
                    var best = GetBestActiveSession();
                    if (best != null)
                    {
                        string bestId = best.SourceAppUserModelId ?? "";
                        bool bestPlaying = best.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                        if (bestId != CurrentAppId || (!IsPlaying && bestPlaying))
                        {
                            await UpdateCurrentSessionAsync();
                        }
                    }
                };
                _sessionPollTimer.Start();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Media service error: {ex.Message}");
            }
        }

        private async void SessionManager_SessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
        {
            await UpdateCurrentSessionAsync();
        }

        private async void SessionManager_CurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
        {
            await UpdateCurrentSessionAsync();
        }

        public GlobalSystemMediaTransportControlsSession? GetBestActiveSession()
        {
            if (_sessionManager == null) return null;
            try
            {
                var sessions = _sessionManager.GetSessions();
                if (sessions != null && sessions.Count > 0)
                {
                    // 1. Prefer actively playing session
                    foreach (var s in sessions)
                    {
                        var info = s.GetPlaybackInfo();
                        if (info != null && info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        {
                            return s;
                        }
                    }
                }

                // 2. Return current session manager's session
                var cur = _sessionManager.GetCurrentSession();
                if (cur != null) return cur;

                // 3. Fallback to first session if any
                if (sessions != null && sessions.Count > 0)
                {
                    return sessions[0];
                }
            }
            catch { }
            return null;
        }

        private void UntrackCurrentSession()
        {
            if (_trackedSession != null)
            {
                try
                {
                    _trackedSession.PlaybackInfoChanged -= Session_PlaybackInfoChanged;
                    _trackedSession.MediaPropertiesChanged -= Session_MediaPropertiesChanged;
                    _trackedSession.TimelinePropertiesChanged -= Session_TimelinePropertiesChanged;
                }
                catch { }
                _trackedSession = null;
            }
        }

        public async Task UpdateCurrentSessionAsync()
        {
            if (_disposed) return;
            try
            {
                var session = GetBestActiveSession();
                if (session == null)
                {
                    UntrackCurrentSession();
                    CurrentTitle = "";
                    CurrentArtist = "";
                    CurrentAppId = "";
                    CurrentSourceInfo = AudioSourceInfo.FromAppIdOrProcess("");
                    CurrentThumbnailBytes = null;
                    Position = TimeSpan.Zero;
                    Duration = TimeSpan.Zero;
                    IsPlaying = false;
                    NotifyChange();
                    return;
                }

                CurrentAppId = session.SourceAppUserModelId ?? "";
                CurrentSourceInfo = AudioSourceInfo.FromAppIdOrProcess(CurrentAppId);

                if (!ReferenceEquals(_trackedSession, session))
                {
                    UntrackCurrentSession();
                    _trackedSession = session;
                    _trackedSession.PlaybackInfoChanged += Session_PlaybackInfoChanged;
                    _trackedSession.MediaPropertiesChanged += Session_MediaPropertiesChanged;
                    _trackedSession.TimelinePropertiesChanged += Session_TimelinePropertiesChanged;
                }

                var playbackInfo = session.GetPlaybackInfo();
                IsPlaying = playbackInfo?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                UpdateTimeline(session);

                var mediaProperties = await session.TryGetMediaPropertiesAsync();
                if (mediaProperties != null)
                {
                    CurrentTitle = mediaProperties.Title ?? "";
                    CurrentArtist = mediaProperties.Artist ?? "";
                    // Notify immediately so text and status update instantly (0ms delay)
                    NotifyChange();
                    // Load thumbnail asynchronously in background
                    _ = LoadThumbnailAsync(CurrentTitle, mediaProperties.Thumbnail);
                }
                else
                {
                    CurrentThumbnailBytes = null;
                    NotifyChange();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Update session error: {ex.Message}");
            }
        }

        public void UpdateTimeline(GlobalSystemMediaTransportControlsSession? session)
        {
            if (session == null) return;
            try
            {
                var timeline = session.GetTimelineProperties();
                if (timeline != null)
                {
                    Position = timeline.Position;
                    Duration = timeline.EndTime;
                    CanSeek = Duration > TimeSpan.Zero;
                }
            }
            catch { }
        }

        public void RefreshTimeline()
        {
            try
            {
                var session = GetBestActiveSession();
                if (session != null)
                {
                    UpdateTimeline(session);
                }
            }
            catch { }
        }

        private async Task LoadThumbnailAsync(string trackTitle, global::Windows.Storage.Streams.IRandomAccessStreamReference? streamRef)
        {
            if (streamRef == null)
            {
                if (CurrentTitle == trackTitle)
                {
                    CurrentThumbnailBytes = null;
                    NotifyChange();
                }
                return;
            }

            try
            {
                byte[]? bytes = await ReadThumbnailBytesAsync(streamRef);
                // Apply thumbnail only if user hasn't switched tracks in the meantime
                if (CurrentTitle == trackTitle)
                {
                    CurrentThumbnailBytes = bytes;
                    NotifyChange();
                }
            }
            catch { }
        }

        private static async Task<byte[]?> ReadThumbnailBytesAsync(global::Windows.Storage.Streams.IRandomAccessStreamReference? streamRef)
        {
            if (streamRef == null) return null;
            try
            {
                using var readStream = await streamRef.OpenReadAsync();
                using var netStream = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(readStream);
                using var ms = new MemoryStream();
                await netStream.CopyToAsync(ms);
                return ms.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private void Session_PlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
        {
            try
            {
                var playbackInfo = sender.GetPlaybackInfo();
                IsPlaying = playbackInfo?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                UpdateTimeline(sender);
                NotifyChange();
            }
            catch { }
        }

        private void Session_TimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
        {
            try
            {
                UpdateTimeline(sender);
                TimelineChanged?.Invoke(this, EventArgs.Empty);
            }
            catch { }
        }

        private async void Session_MediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        {
            try
            {
                var mediaProperties = await sender.TryGetMediaPropertiesAsync();
                if (mediaProperties != null)
                {
                    CurrentTitle = mediaProperties.Title ?? "";
                    CurrentArtist = mediaProperties.Artist ?? "";
                    UpdateTimeline(sender);
                    // Instant notify: zero lag on title and artist
                    NotifyChange();
                    _ = LoadThumbnailAsync(CurrentTitle, mediaProperties.Thumbnail);
                }
            }
            catch { }
        }

        public async Task TogglePlayPauseAsync()
        {
            try
            {
                var session = GetBestActiveSession();
                if (session != null)
                {
                    await session.TryTogglePlayPauseAsync();
                }
            }
            catch { }
        }

        public async Task SkipNextAsync()
        {
            try
            {
                var session = GetBestActiveSession();
                if (session != null)
                {
                    string oldTitle = CurrentTitle;
                    await session.TrySkipNextAsync();
                    // Proactive polling for instantaneous track metadata switch
                    _ = PollForFastTrackChangeAsync(session, oldTitle);
                }
            }
            catch { }
        }

        public async Task SkipPreviousAsync()
        {
            try
            {
                var session = GetBestActiveSession();
                if (session != null)
                {
                    string oldTitle = CurrentTitle;
                    await session.TrySkipPreviousAsync();
                    // Proactive polling for instantaneous track metadata switch
                    _ = PollForFastTrackChangeAsync(session, oldTitle);
                }
            }
            catch { }
        }

        private async Task PollForFastTrackChangeAsync(GlobalSystemMediaTransportControlsSession session, string oldTitle)
        {
            for (int i = 0; i < 12; i++)
            {
                await Task.Delay(35);
                try
                {
                    var props = await session.TryGetMediaPropertiesAsync();
                    if (props != null && !string.IsNullOrEmpty(props.Title) && props.Title != oldTitle)
                    {
                        CurrentTitle = props.Title;
                        CurrentArtist = props.Artist ?? "";
                        CurrentThumbnailBytes = null;
                        UpdateTimeline(session);
                        NotifyChange();
                        _ = LoadThumbnailAsync(CurrentTitle, props.Thumbnail);
                        return;
                    }
                }
                catch { }
            }
        }

        public async Task<bool> SeekToRatioAsync(double ratio)
        {
            try
            {
                var session = GetBestActiveSession();
                if (session != null && Duration > TimeSpan.Zero)
                {
                    long ticks = (long)(Duration.Ticks * Math.Clamp(ratio, 0.0, 1.0));
                    Position = TimeSpan.FromTicks(ticks);
                    return await session.TryChangePlaybackPositionAsync(ticks);
                }
            }
            catch { }
            return false;
        }

        public async Task<bool> SeekToPositionAsync(TimeSpan targetTime)
        {
            try
            {
                var session = GetBestActiveSession();
                if (session != null)
                {
                    Position = targetTime;
                    return await session.TryChangePlaybackPositionAsync(targetTime.Ticks);
                }
            }
            catch { }
            return false;
        }

        private void NotifyChange()
        {
            CurrentSourceInfo = AudioSourceInfo.FromAppIdOrProcess(CurrentAppId);
            MediaStateChanged?.Invoke(this, new MediaStateChangedEventArgs
            {
                Title = CurrentTitle,
                Artist = CurrentArtist,
                IsPlaying = IsPlaying,
                SourceAppId = CurrentAppId,
                SourceInfo = CurrentSourceInfo,
                ThumbnailBytes = CurrentThumbnailBytes,
                Position = Position,
                Duration = Duration,
                CanSeek = CanSeek
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _sessionPollTimer.Stop();
            UntrackCurrentSession();
            if (_sessionManager != null)
            {
                try
                {
                    _sessionManager.CurrentSessionChanged -= SessionManager_CurrentSessionChanged;
                    _sessionManager.SessionsChanged -= SessionManager_SessionsChanged;
                }
                catch { }
                _sessionManager = null;
            }
        }
    }
}