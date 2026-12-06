using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Niobe.Helpers;
using Niobe.Services;

namespace Niobe
{
    public partial class MainWindow
    {
        #region Media & SMTC Integration

        private async Task InitializeMediaServiceAsync()
        {
            _mediaService.MediaStateChanged += MediaService_MediaStateChanged;
            _mediaService.TimelineChanged += (s, e) => Dispatcher.Invoke(() =>
            {
                if (!_isDraggingProgressBar)
                {
                    UpdatePlaybackProgressUI(_mediaService.Position, _mediaService.Duration);
                }
            });
            await _mediaService.InitializeAsync();
        }

        private void MediaService_MediaStateChanged(object? sender, MediaStateChangedEventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                if (e.HasMedia)
                {
                    _currentSource = e.SourceInfo;

                    string fullTitle = string.IsNullOrEmpty(e.Artist)
                        ? e.Title
                        : $"{e.Artist} - {e.Title}";

                    CompactTrackText.Text = fullTitle;
                    ExpandedAppSource.Text = _currentSource.DisplayName;
                    ExpandedTitle.Text = string.IsNullOrEmpty(e.Title) ? "Неизвестный трек" : e.Title;
                    ExpandedArtist.Text = string.IsNullOrEmpty(e.Artist) ? _currentSource.VolumeLabel : e.Artist;
                    UpdatePlayPauseIcon(e.IsPlaying);
                    CompactTag.Text = e.IsPlaying ? "♫ Play" : "♫ Pause";
                    UpdateExpandedTitleMarquee();

                    if (e.ThumbnailBytes != null && e.ThumbnailBytes.Length > 0)
                    {
                        try
                        {
                            using var ms = new MemoryStream(e.ThumbnailBytes);
                            var bmp = new BitmapImage();
                            bmp.BeginInit();
                            bmp.CacheOption = BitmapCacheOption.OnLoad;
                            bmp.DecodePixelWidth = 160;
                            bmp.StreamSource = ms;
                            bmp.EndInit();
                            bmp.Freeze();

                            CompactTrackCoverBrush.ImageSource = bmp;
                            CompactTrackCoverRect.Visibility = Visibility.Visible;
                            YandexFallbackBadge.Visibility = Visibility.Collapsed;
                            TrackCoverBorder.Visibility = (!_isFullscreenMode && _settings.ShowCompactCover) ? Visibility.Visible : Visibility.Collapsed;
                            _hasTrackCover = true;

                            ExpandedTrackCoverBrush.ImageSource = bmp;
                            ExpandedTrackCoverRect.Visibility = Visibility.Visible;
                            ExpandedTrackCoverDefault.Visibility = Visibility.Collapsed;
                        }
                        catch
                        {
                            SetAppCoverFallback(_currentSource);
                        }
                    }
                    else
                    {
                        SetAppCoverFallback(_currentSource);
                    }

                    string currentId = $"{e.Artist}_{e.Title}";
                    bool trackChanged = !string.IsNullOrEmpty(e.Title) && currentId != _lastTrackId;
                    _lastTrackId = currentId;

                    MusicVolumeLabel.Text = _currentSource.VolumeLabel;
                    MusicVolumeBadge.Background = UiBrushes.Get(_currentSource.BrandColor);
                    MusicVolumeBadgeText.Text = _currentSource.BadgeText;
                    bool isBright = (_currentSource.BrandColor.R * 0.299 + _currentSource.BrandColor.G * 0.587 + _currentSource.BrandColor.B * 0.114) > 160;
                    MusicVolumeBadgeText.Foreground = isBright ? Brushes.Black : Brushes.White;
                    MusicVolumeText.Foreground = UiBrushes.Get(_currentSource.BrandColor);

                    float appVol = _audioService.GetAppVolume(_currentSource.ProcessKeywords, _currentSource.VolumeLabel);
                    MusicVolumeSlider.Value = appVol;
                    MusicVolumeText.Text = $"{Math.Round(appVol)}%";
                    ApplyVolumeGlyph(MusicVolumeMuteBtnText, appVol, appVol <= 0, MusicVolumeMuteLabel);

                    Color accentColor = PaletteExtractor.ExtractVibrantColor(e.ThumbnailBytes, _currentSource.BrandColor);
                    ApplyPlayerPalette(accentColor, animate: true);

                    UpdatePlaybackProgressUI(e.Position, e.Duration);
                    UpdatePillWidth(true);

                    if (trackChanged && e.IsPlaying && !_isExpanded)
                    {
                        TriggerTrackToast();
                    }
                }
                else
                {
                    var activeAudio = _audioService.GetActiveAudioProcess();
                    if (activeAudio != null)
                    {
                        _currentSource = AudioSourceInfo.FromAppIdOrProcess("", activeAudio.Value.procName);
                        CompactTrackText.Text = $"{_currentSource.VolumeLabel} воспроизводит звук";
                        ExpandedAppSource.Text = _currentSource.DisplayName;
                        ExpandedTitle.Text = _currentSource.VolumeLabel;
                        ExpandedArtist.Text = "Активный источник звука";
                        SetAppCoverFallback(_currentSource);
                        ApplyPlayerPalette(_currentSource.BrandColor, animate: true);
                        UpdateExpandedTitleMarquee();

                        MusicVolumeLabel.Text = _currentSource.VolumeLabel;
                        MusicVolumeBadge.Background = UiBrushes.Get(_currentSource.BrandColor);
                        MusicVolumeBadgeText.Text = _currentSource.BadgeText;
                        bool isBright = (_currentSource.BrandColor.R * 0.299 + _currentSource.BrandColor.G * 0.587 + _currentSource.BrandColor.B * 0.114) > 160;
                        MusicVolumeBadgeText.Foreground = isBright ? Brushes.Black : Brushes.White;
                        MusicVolumeText.Foreground = UiBrushes.Get(_currentSource.BrandColor);

                        float appVol = _audioService.GetAppVolume(_currentSource.ProcessKeywords, _currentSource.VolumeLabel);
                        MusicVolumeSlider.Value = appVol;
                        MusicVolumeText.Text = $"{Math.Round(appVol)}%";
                        ApplyVolumeGlyph(MusicVolumeMuteBtnText, appVol, appVol <= 0, MusicVolumeMuteLabel);
                    }
                    else
                    {
                        _currentSource = AudioSourceInfo.FromAppIdOrProcess("");
                        CompactTrackText.Text = "Niobe Active";
                        ExpandedAppSource.Text = "NIOBE AUDIO";
                        ExpandedTitle.Text = "Аудиосистема";
                        ExpandedArtist.Text = "Общая громкость";
                        UpdateExpandedTitleMarquee();
                        CurrentTimeText.Text = "0:00";
                        RemainingTimeText.Text = "--:--";
                        PlayerProgressFill.Width = 0;
                        Canvas.SetLeft(PlayerProgressKnob, -5);
                        UpdatePlayPauseIcon(false);
                        CompactTag.Text = "♫ Hi-Fi";
                        _lastTrackId = "";
                        _hasTrackCover = false;
                        TrackCoverBorder.Visibility = Visibility.Collapsed;
                        CompactTrackCoverRect.Visibility = Visibility.Collapsed;
                        ExpandedTrackCoverRect.Visibility = Visibility.Collapsed;
                        ExpandedTrackCoverDefault.Visibility = Visibility.Visible;
                        ApplyPlayerPalette(Color.FromRgb(124, 92, 252), animate: true);

                        MusicVolumeLabel.Text = "Громкость";
                        MusicVolumeBadge.Background = UiBrushes.Get(40, 40, 48);
                        MusicVolumeBadgeText.Text = "♪";
                        MusicVolumeBadgeText.Foreground = Brushes.White;
                        MusicVolumeText.Foreground = Brushes.White;

                        float masterVol = _audioService.GetVolume();
                        MusicVolumeSlider.Value = masterVol;
                        MusicVolumeText.Text = $"{Math.Round(masterVol)}%";
                        ApplyVolumeGlyph(MusicVolumeMuteBtnText, masterVol, masterVol <= 0, MusicVolumeMuteLabel);
                    }

                    if (_isToastActive) EndTrackToast();
                    UpdatePillWidth(true);
                }
            });
        }

        private void ApplyPlayerPalette(Color accentColor, bool animate)
        {
            try
            {
                _targetAccentColor = accentColor;
                if (!animate)
                {
                    _currentAccentR = accentColor.R;
                    _currentAccentG = accentColor.G;
                    _currentAccentB = accentColor.B;
                    _currentAccentColor = accentColor;
                }

                Color trackColor = Color.FromRgb(
                    (byte)Math.Clamp((int)(accentColor.R * 0.18 + 22), 0, 255),
                    (byte)Math.Clamp((int)(accentColor.G * 0.18 + 18), 0, 255),
                    (byte)Math.Clamp((int)(accentColor.B * 0.18 + 22), 0, 255));

                PlayerProgressTrack.Background = UiBrushes.Get(trackColor);
            }
            catch { }
        }

        private void PlaybackTimelineTimer_Tick(object? sender, EventArgs e)
        {
            if (!_mediaService.IsPlaying || _isDraggingProgressBar) return;

            _mediaService.Position += TimeSpan.FromMilliseconds(250);
            if (_mediaService.Duration > TimeSpan.Zero && _mediaService.Position > _mediaService.Duration)
            {
                _mediaService.Position = _mediaService.Duration;
            }

            if (_isExpanded && MainTabView.Visibility == Visibility.Visible)
            {
                UpdatePlaybackProgressUI(_mediaService.Position, _mediaService.Duration);
            }
        }

        private void UpdatePlaybackProgressUI(TimeSpan position, TimeSpan duration)
        {
            if (_isDraggingProgressBar) return;

            if (duration <= TimeSpan.Zero)
            {
                CurrentTimeText.Text = FormatTime(position);
                RemainingTimeText.Text = "--:--";
                PlayerProgressFill.Width = 0;
                Canvas.SetLeft(PlayerProgressKnob, -5);
                return;
            }

            double totalWidth = PlayerProgressContainer.ActualWidth;
            if (totalWidth <= 0) totalWidth = 220;

            double ratio = Math.Clamp(position.TotalSeconds / duration.TotalSeconds, 0.0, 1.0);
            double fillWidth = ratio * totalWidth;

            PlayerProgressFill.Width = fillWidth;
            Canvas.SetLeft(PlayerProgressKnob, fillWidth - 5);

            CurrentTimeText.Text = FormatTime(position);
            RemainingTimeText.Text = "-" + FormatTime(duration - position);
        }

        private static string FormatTime(TimeSpan time)
        {
            if (time < TimeSpan.Zero) time = TimeSpan.Zero;
            if (time.TotalHours >= 1)
                return $"{(int)time.TotalHours}:{time.Minutes:D2}:{time.Seconds:D2}";
            return $"{(int)time.TotalMinutes}:{time.Seconds:D2}";
        }

        private void SetAppCoverFallback(AudioSourceInfo src)
        {
            if (src.IsYandexMusic)
            {
                string yandexIcon = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "YandexMusic", "resources", "assets", "icons", "icon_24x24.png");
                if (File.Exists(yandexIcon))
                {
                    try
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.UriSource = new Uri(yandexIcon, UriKind.Absolute);
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.EndInit();
                        bmp.Freeze();
                        CompactTrackCoverBrush.ImageSource = bmp;
                        CompactTrackCoverRect.Visibility = Visibility.Visible;
                        YandexFallbackBadge.Visibility = Visibility.Collapsed;
                        TrackCoverBorder.Visibility = (!_isFullscreenMode && _settings.ShowCompactCover) ? Visibility.Visible : Visibility.Collapsed;
                        _hasTrackCover = true;

                        ExpandedTrackCoverBrush.ImageSource = bmp;
                        ExpandedTrackCoverRect.Visibility = Visibility.Visible;
                        ExpandedTrackCoverDefault.Visibility = Visibility.Collapsed;
                        return;
                    }
                    catch { }
                }
            }

            var brandBrush = UiBrushes.Get(src.BrandColor);
            bool isBright = (src.BrandColor.R * 0.299 + src.BrandColor.G * 0.587 + src.BrandColor.B * 0.114) > 160;
            Brush badgeFg = isBright ? Brushes.Black : Brushes.White;

            CompactTrackCoverRect.Visibility = Visibility.Collapsed;
            YandexFallbackBadge.Background = brandBrush;
            if (AppFallbackBadgeText != null)
            {
                AppFallbackBadgeText.Text = src.BadgeText;
                AppFallbackBadgeText.Foreground = badgeFg;
            }
            YandexFallbackBadge.Visibility = Visibility.Visible;
            TrackCoverBorder.Visibility = (!_isFullscreenMode && _settings.ShowCompactCover) ? Visibility.Visible : Visibility.Collapsed;
            _hasTrackCover = true;

            ExpandedTrackCoverRect.Visibility = Visibility.Collapsed;
            ExpandedTrackCoverDefault.Visibility = Visibility.Visible;

            if (ExpandedCoverBadgePill != null)
                ExpandedCoverBadgePill.Background = brandBrush;
            if (ExpandedCoverBadgeText != null)
            {
                ExpandedCoverBadgeText.Text = src.BadgeText;
                ExpandedCoverBadgeText.Foreground = badgeFg;
            }
            if (ExpandedCoverFallbackGlow != null)
                ExpandedCoverFallbackGlow.Fill = brandBrush;
            if (ExpandedCoverGlowEffect != null)
                ExpandedCoverGlowEffect.Color = src.BrandColor;
            if (ExpandedCoverFallbackStop0 != null)
            {
                ExpandedCoverFallbackStop0.Color = Color.FromArgb(255, (byte)(src.BrandColor.R / 4), (byte)(src.BrandColor.G / 4), (byte)(src.BrandColor.B / 4));
            }
        }

        private void VoiceService_VoiceStateChanged(object? sender, VoiceStateEventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                if (e.IsInVoice)
                {
                    _hasVoiceChip = true;
                    _lastStandbyMicMuted = null;
                    VoiceIndicatorChip.Visibility = Visibility.Visible;
                    ExpandedVoiceChip.Visibility = Visibility.Visible;

                    string appTag = e.AppName == "TeamSpeak" ? "TS" : "DC";
                    VoiceAppLabel.Text = appTag;

                    if (e.IsMuted)
                    {
                        var mutedRed = Color.FromRgb(255, 59, 48);
                        var mutedRedBrush = UiBrushes.Get(mutedRed);
                        VoiceStatusDot.Fill = mutedRedBrush;
                        VoiceDotGlow.Color = mutedRed;

                        var mutedGray = UiBrushes.Get(142, 142, 147);
                        VoiceMicBody.Background = mutedGray;
                        VoiceMicArc.Stroke = mutedGray;
                        VoiceMicStem.Fill = mutedGray;
                        VoiceMicBase.Fill = mutedGray;
                        VoiceMicSlash.Visibility = Visibility.Visible;

                        VoiceIndicatorChip.Background = UiBrushes.Get(24, 13, 14);
                        VoiceIndicatorChip.BorderBrush = UiBrushes.Get(64, 27, 27);
                        VoiceIndicatorChip.ToolTip = $"{e.AppName}: Микрофон отключён (Muted)";

                        ExpandedVoiceDot.Fill = mutedRedBrush;
                        ExpandedVoiceText.Text = $"{appTag}: Выкл";
                        ExpandedVoiceText.Foreground = mutedRedBrush;
                        ExpandedVoiceChip.Background = UiBrushes.Get(26, 14, 15);
                        ExpandedVoiceChip.BorderBrush = UiBrushes.Get(64, 27, 27);
                    }
                    else
                    {
                        var activeGreen = Color.FromRgb(48, 209, 88);
                        var activeGreenBrush = UiBrushes.Get(activeGreen);
                        VoiceStatusDot.Fill = activeGreenBrush;
                        VoiceDotGlow.Color = activeGreen;

                        VoiceMicBody.Background = Brushes.White;
                        VoiceMicArc.Stroke = Brushes.White;
                        VoiceMicStem.Fill = Brushes.White;
                        VoiceMicBase.Fill = Brushes.White;
                        VoiceMicSlash.Visibility = Visibility.Collapsed;

                        VoiceIndicatorChip.Background = UiBrushes.Get(15, 20, 16);
                        VoiceIndicatorChip.BorderBrush = UiBrushes.Get(28, 51, 34);
                        VoiceIndicatorChip.ToolTip = $"{e.AppName}: Микрофон активен (Говорит)";

                        ExpandedVoiceDot.Fill = activeGreenBrush;
                        ExpandedVoiceText.Text = $"{appTag}: Вкл";
                        ExpandedVoiceText.Foreground = activeGreenBrush;
                        ExpandedVoiceChip.Background = UiBrushes.Get(16, 24, 18);
                        ExpandedVoiceChip.BorderBrush = UiBrushes.Get(28, 51, 34);
                    }
                }
                else
                {
                    _hasVoiceChip = false;
                    if (_isFullscreenMode)
                    {
                        _lastStandbyMicMuted = null;
                        UpdateStandbyMicState();
                        VoiceIndicatorChip.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        VoiceIndicatorChip.Visibility = Visibility.Collapsed;
                    }
                    ExpandedVoiceChip.Visibility = Visibility.Collapsed;
                }

                if (!_isFullscreenMode)
                {
                    UpdatePillWidth(true);
                }
            });
        }

        private void UpdatePlayPauseIcon(bool isPlaying)
        {
            if (PlayIconPath != null && PauseIconCanvas != null)
            {
                PlayIconPath.Visibility = isPlaying ? Visibility.Collapsed : Visibility.Visible;
                PauseIconCanvas.Visibility = isPlaying ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private async void PlayPause_Click(object sender, RoutedEventArgs e)
        {
            await _mediaService.TogglePlayPauseAsync();
        }

        private async void PrevTrack_Click(object sender, RoutedEventArgs e)
        {
            await _mediaService.SkipPreviousAsync();
        }

        private async void NextTrack_Click(object sender, RoutedEventArgs e)
        {
            await _mediaService.SkipNextAsync();
        }

        private void PlayerCard_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            double step = e.Delta > 0 ? 5.0 : -5.0;
            MusicVolumeSlider.Value = Math.Clamp(MusicVolumeSlider.Value + step, 0, 100);
            e.Handled = true;
        }

        #endregion

        #region Timeline Progress Scrubbing

        private void PlayerProgress_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed && _mediaService.Duration > TimeSpan.Zero)
            {
                _isDraggingProgressBar = true;
                PlayerProgressContainer.CaptureMouse();
                UpdateKnobHoverStyle(true);
                PerformScrub(e.GetPosition(PlayerProgressContainer).X);
            }
        }

        private void PlayerProgress_MouseMove(object sender, MouseEventArgs e)
        {
            if (_isDraggingProgressBar && _mediaService.Duration > TimeSpan.Zero)
            {
                PerformScrub(e.GetPosition(PlayerProgressContainer).X);
            }
        }

        private async void PlayerProgress_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDraggingProgressBar)
            {
                _isDraggingProgressBar = false;
                PlayerProgressContainer.ReleaseMouseCapture();
                if (!PlayerProgressContainer.IsMouseOver)
                {
                    UpdateKnobHoverStyle(false);
                }

                double width = PlayerProgressContainer.ActualWidth;
                if (width > 0 && _mediaService.Duration > TimeSpan.Zero)
                {
                    double x = e.GetPosition(PlayerProgressContainer).X;
                    double ratio = Math.Clamp(x / width, 0.0, 1.0);
                    await _mediaService.SeekToRatioAsync(ratio);
                }
            }
        }

        private void PerformScrub(double mouseX)
        {
            double width = PlayerProgressContainer.ActualWidth;
            if (width <= 0) return;

            double ratio = Math.Clamp(mouseX / width, 0.0, 1.0);
            double fillWidth = ratio * width;

            PlayerProgressFill.Width = fillWidth;
            Canvas.SetLeft(PlayerProgressKnob, fillWidth - 5);

            TimeSpan scrubPos = TimeSpan.FromTicks((long)(_mediaService.Duration.Ticks * ratio));
            CurrentTimeText.Text = FormatTime(scrubPos);
            RemainingTimeText.Text = "-" + FormatTime(_mediaService.Duration - scrubPos);

            _ = _mediaService.SeekToRatioAsync(ratio);
        }

        private void PlayerProgress_MouseEnter(object sender, MouseEventArgs e)
        {
            UpdateKnobHoverStyle(true);
        }

        private void PlayerProgress_MouseLeave(object sender, MouseEventArgs e)
        {
            if (!_isDraggingProgressBar)
            {
                UpdateKnobHoverStyle(false);
            }
        }

        private void UpdateKnobHoverStyle(bool isHovered)
        {
            double targetHeight = isHovered ? 5.5 : 3.5;
            double cornerRadius = targetHeight / 2.0;

            PlayerProgressTrack.Height = targetHeight;
            PlayerProgressTrack.CornerRadius = new CornerRadius(cornerRadius);

            PlayerProgressFill.Height = targetHeight;
            PlayerProgressFill.CornerRadius = new CornerRadius(cornerRadius);

            PlayerProgressKnob.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(isHovered ? 1.0 : 0.0, TimeSpan.FromMilliseconds(150)));
        }

        #endregion
    }
}
