using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Niobe.Helpers;
using Niobe.Native;
using Niobe.Services;

namespace Niobe
{
    public partial class MainWindow
    {
        #region Composition Rendering (Wave & Player Shimmer)

        private void OnCompositionRendering(object? sender, EventArgs e)
        {
            if (_waveBars.Length != 14 || Visibility != Visibility.Visible) return;

            bool isPlaying = _mediaService.IsPlaying;
            bool needWave = !_isExpanded && !_isFullscreenMode && _settings.ShowCompactWave && WaveVisualizerBorder.Visibility == Visibility.Visible;
            bool needShimmer = _isExpanded && MainTabView.Visibility == Visibility.Visible;
            bool needRecPulse = _isRecording && RecordingDot != null;
            bool needAccentLerp = Math.Abs(_targetAccentColor.R - _currentAccentR) > 0.3 ||
                                  Math.Abs(_targetAccentColor.G - _currentAccentG) > 0.3 ||
                                  Math.Abs(_targetAccentColor.B - _currentAccentB) > 0.3;

            if (!needWave && !needShimmer && !needRecPulse && !needAccentLerp)
                return;

            double t = _animStopwatch.Elapsed.TotalSeconds;
            double minInterval = (isPlaying || needShimmer) ? 0.016 : 0.033;
            if (_lastRenderTime >= 0 && (t - _lastRenderTime) < minInterval)
                return;
            _lastRenderTime = t;

            if (needRecPulse)
            {
                RecordingDot!.Opacity = 0.55 + 0.45 * Math.Abs(Math.Sin(t * 3.0));
            }

            if (needAccentLerp)
            {
                _currentAccentR += (_targetAccentColor.R - _currentAccentR) * 0.08;
                _currentAccentG += (_targetAccentColor.G - _currentAccentG) * 0.08;
                _currentAccentB += (_targetAccentColor.B - _currentAccentB) * 0.08;
                _currentAccentColor = Color.FromRgb((byte)_currentAccentR, (byte)_currentAccentG, (byte)_currentAccentB);
            }

            if (needWave)
            {
                string waveStyle = _settings.WaveStyle ?? "Rainbow";
                if (waveStyle == "Off")
                {
                    if (!_waveStaticApplied)
                    {
                        var offColor = Color.FromRgb(64, 64, 78);
                        for (int i = 0; i < 14; i++)
                        {
                            _waveBars[i].Height = 3.5;
                            _waveBrushes[i].Color = offColor;
                        }
                        _waveStaticApplied = true;
                    }
                }
                else
                {
                    _waveStaticApplied = false;
                    bool isCustomTint = waveStyle == "Cover" || waveStyle == "Accent";
                    double baseH = 0, baseS = 0, baseV = 0;
                    if (isCustomTint)
                    {
                        Color srcColor = waveStyle == "Cover" ? _currentAccentColor : _userAccentColor;
                        ColorToHsv(srcColor, out baseH, out baseS, out baseV);
                    }

                    double tintSat = Math.Clamp(baseS * 0.9, 0.15, 1.0);
                    double baseValClamp = Math.Max(0.65, baseV) - 0.15;
                    double shimmerSpeed = isPlaying ? 0.40 : 0.15;

                    for (int i = 0; i < 14; i++)
                    {
                        double env = _waveEnvelopes[i];

                        if (isPlaying)
                        {
                            double wave1 = Math.Sin(t * 4.2 + i * 0.55);
                            double wave2 = Math.Cos(t * (4.2 * 0.65) - i * 0.45);
                            double waveCombined = (wave1 + wave2) * 0.5;
                            _targetHeights[i] = 3.0 + env * (8.0 + 8.5 * Math.Abs(waveCombined));
                        }
                        else
                        {
                            double idleWave = (Math.Sin(t * 1.6 + i * 0.40) + 1.0) * 0.5;
                            _targetHeights[i] = 2.5 + env * (3.0 + 3.0 * idleWave);
                        }

                        _currentHeights[i] += (_targetHeights[i] - _currentHeights[i]) * 0.35;
                        _waveBars[i].Height = Math.Max(2.5, Math.Min(20.0, _currentHeights[i]));

                        if (isCustomTint)
                        {
                            double waveHue = (baseH + Math.Sin(t * 1.4 + i * 0.35) * 18.0 + 360.0) % 360.0;
                            double waveBri = Math.Clamp(baseValClamp + 0.15 * Math.Sin(t * 2.2 + i * 0.4), 0.45, 1.0);
                            _waveBrushes[i].Color = HsvToColor(waveHue, tintSat, waveBri);
                        }
                        else
                        {
                            double phase = (t * shimmerSpeed + i * 0.055) % 1.0;
                            if (phase < 0) phase += 1.0;

                            byte r = (byte)Math.Clamp((0.68 + 0.32 * Math.Cos(2.0 * Math.PI * phase)) * 255.0, 0, 255);
                            byte g = (byte)Math.Clamp((0.68 + 0.32 * Math.Cos(2.0 * Math.PI * (phase + 0.33))) * 255.0, 0, 255);
                            byte b = (byte)Math.Clamp((0.68 + 0.32 * Math.Cos(2.0 * Math.PI * (phase + 0.67))) * 255.0, 0, 255);

                            _waveBrushes[i].Color = Color.FromRgb(r, g, b);
                        }
                    }
                }
            }

            if (needShimmer)
            {
                UpdatePlayerCardShimmer(t, isPlaying);
            }
        }

        private void UpdatePlayerCardShimmer(double t, bool isPlaying)
        {
            try
            {
                if (!_settings.AdaptivePlayerGlow)
                {
                    if (_shimmerStaticApplied) return;

                    var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
                    PlayerCardBgStop0.Color = theme.InnerBg;
                    PlayerCardBgStop1.Color = theme.CardBg;
                    PlayerCardBgStop2.Color = theme.PillBg;

                    PlayerCardBorderStop0.Color = Color.FromArgb(140, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B);
                    PlayerCardBorderStop1.Color = theme.CardBorder;
                    if (PlayerCardBorderStop2 != null) PlayerCardBorderStop2.Color = theme.CardBorder;

                    if (PlayerProgressFillBrush != null && PlayerProgressFill.Background == PlayerProgressFillBrush)
                    {
                        PlayerProgressFillStop0.Color = _userAccentColor;
                        PlayerProgressFillStop1.Color = _userAccentColor;
                    }
                    _shimmerStaticApplied = true;
                    return;
                }

                _shimmerStaticApplied = false;
                ColorToHsv(_currentAccentColor, out double baseHue, out double baseSat, out _);

                double sat = Math.Max(0.55, baseSat);
                double speed = isPlaying ? 0.75 : 0.25;

                double hueShift1 = Math.Sin(t * speed) * 36.0;
                double hueShift2 = Math.Cos(t * (speed * 0.85) + 1.2) * 32.0;

                double h1 = (baseHue + hueShift1 + 360.0) % 360.0;
                double h2 = (baseHue - 28.0 + hueShift2 + 360.0) % 360.0;

                double rotSpeed = isPlaying ? 0.40 : 0.15;
                double angle = (t * rotSpeed) % (2.0 * Math.PI);
                double cos = Math.Cos(angle);
                double sin = Math.Sin(angle);

                PlayerCardBgBrush.StartPoint = new Point(0.5 - cos * 0.5, 0.5 - sin * 0.5);
                PlayerCardBgBrush.EndPoint = new Point(0.5 + cos * 0.5, 0.5 + sin * 0.5);

                double borderAngle = angle + Math.PI * 0.35;
                PlayerCardBorderBrush.StartPoint = new Point(0.5 - Math.Cos(borderAngle) * 0.5, 0.5 - Math.Sin(borderAngle) * 0.5);
                PlayerCardBorderBrush.EndPoint = new Point(0.5 + Math.Cos(borderAngle) * 0.5, 0.5 + Math.Sin(borderAngle) * 0.5);

                double bgLuma0 = 0.15 + 0.04 * Math.Sin(t * (speed * 1.2));
                double bgLuma1 = 0.08 + 0.03 * Math.Cos(t * speed);

                PlayerCardBgStop0.Color = HsvToColor(h1, sat * 0.75, bgLuma0);
                PlayerCardBgStop1.Color = HsvToColor(h2, sat * 0.65, bgLuma1);
                PlayerCardBgStop2.Color = Color.FromRgb(10, 10, 12);

                double borderGlow = isPlaying ? (0.46 + 0.14 * Math.Sin(t * 1.6)) : 0.32;
                PlayerCardBorderStop0.Color = HsvToColor(h1, sat * 0.75, borderGlow);
                PlayerCardBorderStop1.Color = HsvToColor(h2, sat * 0.55, borderGlow * 0.42);
                if (PlayerCardBorderStop2 != null)
                {
                    PlayerCardBorderStop2.Color = Color.FromRgb(22, 18, 24);
                }

                Color fillPrimary = HsvToColor(h1, Math.Min(1.0, sat * 1.15), 0.95);
                Color fillSecondary = HsvToColor(h2, Math.Min(1.0, sat * 1.05), 0.88);

                if (PlayerProgressFillBrush != null && PlayerProgressFill.Background == PlayerProgressFillBrush)
                {
                    PlayerProgressFillStop0.Color = fillPrimary;
                    PlayerProgressFillStop1.Color = fillSecondary;
                }
                else if (PlayerProgressFill.Background is SolidColorBrush solidFill && !solidFill.IsFrozen)
                {
                    solidFill.Color = fillPrimary;
                }

                Color tagColor = HsvToColor(h1, sat * 0.60, 0.78);
                if (ExpandedAppSource.Foreground is SolidColorBrush tagBrush && !tagBrush.IsFrozen)
                {
                    tagBrush.Color = tagColor;
                }
                else
                {
                    ExpandedAppSource.Foreground = new SolidColorBrush(tagColor);
                }
            }
            catch { }
        }

        private static void ColorToHsv(Color color, out double hue, out double saturation, out double value)
        {
            double r = color.R / 255.0;
            double g = color.G / 255.0;
            double b = color.B / 255.0;

            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double delta = max - min;

            value = max;
            saturation = max == 0.0 ? 0.0 : delta / max;

            if (delta == 0.0) hue = 0.0;
            else if (max == r) hue = 60.0 * (((g - b) / delta) % 6.0);
            else if (max == g) hue = 60.0 * (((b - r) / delta) + 2.0);
            else hue = 60.0 * (((r - g) / delta) + 4.0);

            if (hue < 0.0) hue += 360.0;
        }

        private static Color HsvToColor(double hue, double saturation, double value)
        {
            hue = (hue % 360.0 + 360.0) % 360.0;
            saturation = Math.Clamp(saturation, 0.0, 1.0);
            value = Math.Clamp(value, 0.0, 1.0);

            double c = value * saturation;
            double x = c * (1.0 - Math.Abs((hue / 60.0) % 2.0 - 1.0));
            double m = value - c;

            double r1, g1, b1;
            if (hue < 60.0) { r1 = c; g1 = x; b1 = 0; }
            else if (hue < 120.0) { r1 = x; g1 = c; b1 = 0; }
            else if (hue < 180.0) { r1 = 0; g1 = c; b1 = x; }
            else if (hue < 240.0) { r1 = 0; g1 = x; b1 = c; }
            else if (hue < 300.0) { r1 = x; g1 = 0; b1 = c; }
            else { r1 = c; g1 = 0; b1 = x; }

            byte r = (byte)Math.Clamp((int)Math.Round((r1 + m) * 255.0), 0, 255);
            byte g = (byte)Math.Clamp((int)Math.Round((g1 + m) * 255.0), 0, 255);
            byte b = (byte)Math.Clamp((int)Math.Round((b1 + m) * 255.0), 0, 255);

            return Color.FromRgb(r, g, b);
        }

        #endregion

        #region Marquee Animations

        private void UpdateMarqueeAnimation()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(UpdateMarqueeAnimation));
                return;
            }

            MarqueeTransform.BeginAnimation(TranslateTransform.XProperty, null);
            MarqueeTransform.X = 0;

            CompactTrackText.UpdateLayout();
            double textWidth = CompactTrackText.ActualWidth;
            double containerWidth = TrackMarqueeContainer.ActualWidth;

            if (containerWidth <= 0) return;

            if (textWidth <= containerWidth)
            {
                double leftOffset = Math.Max(0.0, (containerWidth - textWidth) / 2.0);
                Canvas.SetLeft(CompactTrackText, leftOffset);
                Canvas.SetTop(CompactTrackText, 3.0);
            }
            else
            {
                Canvas.SetLeft(CompactTrackText, 0.0);
                Canvas.SetTop(CompactTrackText, 3.0);

                double overflow = textWidth - containerWidth + 8;
                double scrollDuration = Math.Max(2.5, overflow / 24.0);
                const double pauseDuration = 2.0;
                double totalSeconds = pauseDuration + scrollDuration + pauseDuration + scrollDuration;

                var anim = new DoubleAnimationUsingKeyFrames
                {
                    Duration = TimeSpan.FromSeconds(totalSeconds),
                    RepeatBehavior = RepeatBehavior.Forever
                };

                anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(pauseDuration))));
                anim.KeyFrames.Add(new EasingDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(pauseDuration + scrollDuration)), MarqueeSineEase));
                anim.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(pauseDuration * 2 + scrollDuration))));
                anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(totalSeconds)), MarqueeSineEase));

                MarqueeTransform.BeginAnimation(TranslateTransform.XProperty, anim);
            }
        }

        private void UpdateExpandedTitleMarquee()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(UpdateExpandedTitleMarquee));
                return;
            }

            if (ExpandedTitle == null || ExpandedTitleContainer == null || ExpandedTitleCanvas == null) return;

            ExpandedTitle.BeginAnimation(Canvas.LeftProperty, null);
            Canvas.SetLeft(ExpandedTitle, 0.0);

            ExpandedTitle.UpdateLayout();
            double textWidth = ExpandedTitle.ActualWidth;
            double containerWidth = ExpandedTitleContainer.ActualWidth > 0 ? ExpandedTitleContainer.ActualWidth : 230.0;
            ExpandedTitleCanvas.Width = Math.Max(containerWidth, textWidth + 10);

            if (textWidth <= containerWidth + 4)
            {
                Canvas.SetLeft(ExpandedTitle, 0.0);
            }
            else
            {
                double overflow = textWidth - containerWidth + 24;
                double scrollDuration = Math.Max(2.5, overflow / 26.0);
                const double pauseDuration = 2.0;
                double totalSeconds = pauseDuration + scrollDuration + pauseDuration + scrollDuration;

                var anim = new DoubleAnimationUsingKeyFrames
                {
                    Duration = TimeSpan.FromSeconds(totalSeconds),
                    RepeatBehavior = RepeatBehavior.Forever
                };

                anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(pauseDuration))));
                anim.KeyFrames.Add(new EasingDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(pauseDuration + scrollDuration)), MarqueeSineEase));
                anim.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(pauseDuration * 2 + scrollDuration))));
                anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(totalSeconds)), MarqueeSineEase));

                ExpandedTitle.BeginAnimation(Canvas.LeftProperty, anim);
            }
        }

        #endregion

        #region Hover, Morphing & Watchdogs

        private double CalculateCompactWidth()
        {
            double targetWidth = COMPACT_WIDTH;
            if (_hasTrackCover && _settings.ShowCompactCover) targetWidth += 32;
            if (_hasVoiceChip) targetWidth += 62;
            if (_isRecording) targetWidth += 76;
            if (!_settings.ShowCompactWave) targetWidth -= 62;
            if (!_settings.ShowCompactStatus) targetWidth -= 58;
            if (!_settings.ShowCompactClock) targetWidth -= 38;
            if (_isToastActive && _settings.ShowTrackToasts) targetWidth += 120;
            return Math.Max(200, targetWidth);
        }

        public void UpdatePillWidth(bool animate = true)
        {
            if (_isExpanded) return;
            if (_isFullscreenMode && _settings.FullscreenMode == "Mini")
            {
                PillBorder.Width = _isRecording ? FULLSCREEN_WIDTH + 72 : FULLSCREEN_WIDTH;
                return;
            }

            double targetWidth = CalculateCompactWidth();

            if (animate)
            {
                double startWidth = PillBorder.ActualWidth > 0 ? PillBorder.ActualWidth : targetWidth;
                var widthAnim = new DoubleAnimation(startWidth, targetWidth, TimeSpan.FromMilliseconds(300))
                {
                    EasingFunction = FluidEaseOut
                };
                widthAnim.Completed += (s, e) => UpdateMarqueeAnimation();
                PillBorder.BeginAnimation(WidthProperty, widthAnim);
            }
            else
            {
                PillBorder.Width = targetWidth;
                UpdateMarqueeAnimation();
            }
        }

        public void TriggerTrackToast()
        {
            if (_isFullscreenMode || !_settings.ShowTrackToasts) return;
            _isToastActive = true;
            _trackToastTimer.Stop();
            UpdatePillWidth(true);
            _trackToastTimer.Start();
        }

        public void EndTrackToast()
        {
            _isToastActive = false;
            _trackToastTimer.Stop();
            UpdatePillWidth(true);
        }

        private void Pill_MouseEnter(object sender, MouseEventArgs e)
        {
            _collapseDebounceTimer.Stop();
            _trackToastTimer.Stop();
            EnsureTopmost();
            if (!_isExpanded && _settings.ExpandTrigger != "Click")
            {
                ExpandNiobe();
            }
        }

        private void Pill_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!_isExpanded && _settings.ExpandTrigger == "Click")
            {
                ExpandNiobe();
                e.Handled = true;
            }
        }

        private void Pill_MouseLeave(object sender, MouseEventArgs e)
        {
            if (!_isPinned && _isExpanded && !_isImagePreviewOpen && !_isFolderDialogOpen)
            {
                _collapseDebounceTimer.Start();
            }
        }

        public void ToggleExpand()
        {
            if (_isExpanded) CollapseNiobe();
            else ExpandNiobe();
        }

        public void ExpandNiobe()
        {
            if (_isExpanded) return;
            _isExpanded = true;
            _trackToastTimer.Stop();
            _isToastActive = false;
            EnsureTopmost();

            var duration = TimeSpan.FromMilliseconds(300);

            bool isFsMini = _isFullscreenMode && _settings.FullscreenMode == "Mini";
            double startWidth = PillBorder.ActualWidth > 0 ? PillBorder.ActualWidth : (isFsMini ? FULLSCREEN_WIDTH : COMPACT_WIDTH);
            double startHeight = PillBorder.ActualHeight > 0 ? PillBorder.ActualHeight : (isFsMini ? FULLSCREEN_HEIGHT : COMPACT_HEIGHT);
            var widthAnim = new DoubleAnimation(startWidth, _settings.ExpandedWidth, duration) { EasingFunction = FluidEaseOut };
            var heightAnim = new DoubleAnimation(startHeight, _settings.ExpandedHeight, duration) { EasingFunction = FluidEaseOut };

            PillBorder.BeginAnimation(WidthProperty, widthAnim);
            PillBorder.BeginAnimation(HeightProperty, heightAnim);
            PillBorder.BorderThickness = new Thickness(1.2);
            double rExp = _settings.CornerRadius;
            PillBorder.CornerRadius = isFsMini
                ? new CornerRadius(0, 0, Math.Max(14, rExp - 2), Math.Max(14, rExp - 2))
                : new CornerRadius(rExp);

            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(100));
            fadeOut.Completed += (s, e) =>
            {
                CompactView.Visibility = Visibility.Collapsed;
                ExpandedView.Visibility = Visibility.Visible;
                ExpandedView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            };
            CompactView.BeginAnimation(OpacityProperty, fadeOut);
        }

        public void CollapseNiobe()
        {
            if (!_isExpanded) return;
            CloseImagePreview();
            _isExpanded = false;
            _trackToastTimer.Stop();
            _isToastActive = false;
            EnsureTopmost();

            if (SourcesMixerOverlay != null && SourcesMixerOverlay.Visibility == Visibility.Visible)
            {
                SourcesMixerOverlay.BeginAnimation(OpacityProperty, null);
                SourcesMixerOverlay.Visibility = Visibility.Collapsed;
                SourcesMixerOverlay.Opacity = 0.0;
            }
            if (SettingsOverlay != null && SettingsOverlay.Visibility == Visibility.Visible)
            {
                SettingsOverlay.BeginAnimation(OpacityProperty, null);
                SettingsOverlay.Visibility = Visibility.Collapsed;
                SettingsOverlay.Opacity = 0.0;
                Win32.SetActivatable(_hWnd, false);
            }

            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(90));
            fadeOut.Completed += (s, e) =>
            {
                ExpandedView.Visibility = Visibility.Collapsed;
                CompactView.Visibility = Visibility.Visible;
                CompactView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
            };
            ExpandedView.BeginAnimation(OpacityProperty, fadeOut);

            if (_isFullscreenMode && _settings.FullscreenMode == "Hide")
            {
                Visibility = Visibility.Collapsed;
            }
            else if (_isFullscreenMode && _settings.FullscreenMode == "Mini")
            {
                ApplyFullscreenCompactLayout(true);
            }
            else
            {
                ApplyNormalCompactLayout(true);
            }
        }

        private void ApplyFullscreenCompactLayout(bool animate = true)
        {
            var duration = TimeSpan.FromMilliseconds(animate ? 280 : 0);

            RootLayoutGrid.Margin = new Thickness(0, 0, 0, 0);

            if (WaveVisualizerBorder != null) WaveVisualizerBorder.Visibility = Visibility.Collapsed;
            if (TrackCoverBorder != null) TrackCoverBorder.Visibility = Visibility.Collapsed;
            if (TrackMarqueeContainer != null) TrackMarqueeContainer.Visibility = Visibility.Collapsed;
            if (CompactStatusPanel != null) CompactStatusPanel.Visibility = Visibility.Collapsed;

            if (CompactLeftStack != null)
            {
                Grid.SetColumnSpan(CompactLeftStack, 3);
                CompactLeftStack.HorizontalAlignment = HorizontalAlignment.Center;
            }

            if (CompactView != null) CompactView.Margin = new Thickness(8, 0, 8, 0);
            if (ClockText != null)
            {
                ClockText.Visibility = Visibility.Visible;
                ClockText.FontSize = 12;
            }

            if (VoiceIndicatorChip != null)
            {
                VoiceIndicatorChip.Visibility = Visibility.Visible;
                VoiceIndicatorChip.Height = 20;
                VoiceIndicatorChip.Margin = new Thickness(0, 0, 6, 0);

                if (!_hasVoiceChip)
                {
                    _lastStandbyMicMuted = null;
                    UpdateStandbyMicState();
                }
            }

            PillBorder.CornerRadius = new CornerRadius(0, 0, 12, 12);
            PillBorder.BorderThickness = new Thickness(1.2, 0, 1.2, 1.2);
            PillBorder.BorderBrush = UiBrushes.Get(37, 37, 42);

            if (animate)
            {
                double targetFsWidth = _isRecording ? FULLSCREEN_WIDTH + 72 : FULLSCREEN_WIDTH;
                double startWidth = PillBorder.ActualWidth > 0 ? PillBorder.ActualWidth : targetFsWidth;
                double startHeight = PillBorder.ActualHeight > 0 ? PillBorder.ActualHeight : FULLSCREEN_HEIGHT;

                PillBorder.BeginAnimation(WidthProperty, new DoubleAnimation(startWidth, targetFsWidth, duration) { EasingFunction = FluidEaseOut });
                PillBorder.BeginAnimation(HeightProperty, new DoubleAnimation(startHeight, FULLSCREEN_HEIGHT, duration) { EasingFunction = FluidEaseOut });
            }
            else
            {
                PillBorder.Width = _isRecording ? FULLSCREEN_WIDTH + 72 : FULLSCREEN_WIDTH;
                PillBorder.Height = FULLSCREEN_HEIGHT;
            }
        }

        private void ApplyNormalCompactLayout(bool animate = true)
        {
            var duration = TimeSpan.FromMilliseconds(animate ? 280 : 0);

            RootLayoutGrid.Margin = new Thickness(0, _settings.TopOffset, 0, 0);

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            PillBorder.CornerRadius = new CornerRadius(Math.Clamp(_settings.CornerRadius, 14.0, 23.0));
            PillBorder.BorderThickness = new Thickness(1.2);
            PillBorder.BorderBrush = UiBrushes.Get(theme.PillBorder);

            if (CompactLeftStack != null)
            {
                Grid.SetColumnSpan(CompactLeftStack, 1);
                CompactLeftStack.HorizontalAlignment = HorizontalAlignment.Left;
            }

            if (CompactView != null) CompactView.Margin = new Thickness(16, 0, 16, 0);

            if (WaveVisualizerBorder != null) WaveVisualizerBorder.Visibility = _settings.ShowCompactWave ? Visibility.Visible : Visibility.Collapsed;
            if (TrackMarqueeContainer != null) TrackMarqueeContainer.Visibility = Visibility.Visible;
            if (CompactStatusPanel != null) CompactStatusPanel.Visibility = _settings.ShowCompactStatus ? Visibility.Visible : Visibility.Collapsed;
            if (TrackCoverBorder != null) TrackCoverBorder.Visibility = (_hasTrackCover && _settings.ShowCompactCover) ? Visibility.Visible : Visibility.Collapsed;

            if (ClockText != null)
            {
                ClockText.Visibility = _settings.ShowCompactClock ? Visibility.Visible : Visibility.Collapsed;
                ClockText.FontSize = 13;
            }

            if (VoiceIndicatorChip != null)
            {
                VoiceIndicatorChip.Height = 24;
                VoiceIndicatorChip.Margin = new Thickness(0, 0, 8, 0);
                VoiceIndicatorChip.Visibility = _hasVoiceChip ? Visibility.Visible : Visibility.Collapsed;
            }

            if (animate)
            {
                double targetCompact = CalculateCompactWidth();
                double startWidth = PillBorder.ActualWidth > 0 ? PillBorder.ActualWidth : targetCompact;
                double startHeight = PillBorder.ActualHeight > 0 ? PillBorder.ActualHeight : COMPACT_HEIGHT;

                PillBorder.BeginAnimation(WidthProperty, new DoubleAnimation(startWidth, targetCompact, duration) { EasingFunction = FluidEaseOut });
                PillBorder.BeginAnimation(HeightProperty, new DoubleAnimation(startHeight, COMPACT_HEIGHT, duration) { EasingFunction = FluidEaseOut });
            }
            else
            {
                PillBorder.Height = COMPACT_HEIGHT;
                UpdatePillWidth(false);
            }
        }

        private void FullscreenWatchdogTimer_Tick(object? sender, EventArgs e)
        {
            if (_isSnippingActive || _isHiddenForCapture) return;

            bool isFs = CheckIsForegroundFullscreen();
            if (isFs != _isFullscreenMode)
            {
                _isFullscreenMode = isFs;
                if (!_isExpanded)
                {
                    if (_isFullscreenMode)
                    {
                        if (_settings.FullscreenMode == "Hide")
                        {
                            Visibility = Visibility.Collapsed;
                        }
                        else if (_settings.FullscreenMode == "Normal")
                        {
                            if (_hideTimer == null || !_hideTimer.IsEnabled) Visibility = Visibility.Visible;
                            ApplyNormalCompactLayout(true);
                        }
                        else
                        {
                            if (_hideTimer == null || !_hideTimer.IsEnabled) Visibility = Visibility.Visible;
                            ApplyFullscreenCompactLayout(true);
                        }
                    }
                    else
                    {
                        if (_hideTimer == null || !_hideTimer.IsEnabled) Visibility = Visibility.Visible;
                        ApplyNormalCompactLayout(true);
                    }
                }
            }
            else if (_isFullscreenMode && _settings.FullscreenMode == "Mini" && !_isExpanded && !_hasVoiceChip)
            {
                UpdateStandbyMicState();
            }
        }

        private void UpdateStandbyMicState()
        {
            if (VoiceIndicatorChip == null) return;
            bool isMuted = VoiceAppService.IsSystemMicMuted();
            if (_lastStandbyMicMuted == isMuted) return;
            _lastStandbyMicMuted = isMuted;

            if (isMuted)
            {
                var mutedRed = Color.FromRgb(255, 59, 48);
                var mutedRedBrush = UiBrushes.Get(mutedRed);
                VoiceStatusDot.Fill = mutedRedBrush;
                VoiceDotGlow.Color = mutedRed;
                VoiceDotGlow.Opacity = 0.85;

                var mutedGray = UiBrushes.Get(142, 142, 147);
                VoiceMicBody.Background = mutedGray;
                VoiceMicArc.Stroke = mutedGray;
                VoiceMicStem.Fill = mutedGray;
                VoiceMicBase.Fill = mutedGray;
                VoiceMicSlash.Visibility = Visibility.Visible;

                VoiceIndicatorChip.Background = UiBrushes.Get(24, 13, 14);
                VoiceIndicatorChip.BorderBrush = UiBrushes.Get(64, 27, 27);
                VoiceIndicatorChip.ToolTip = "Микрофон отключён (Muted)";

                VoiceAppLabel.Text = "MIC";
                VoiceAppLabel.Foreground = mutedRedBrush;
            }
            else
            {
                var activeGreen = Color.FromRgb(48, 209, 88);
                VoiceStatusDot.Fill = UiBrushes.Get(activeGreen);
                VoiceDotGlow.Color = activeGreen;
                VoiceDotGlow.Opacity = 0.85;

                VoiceMicBody.Background = Brushes.White;
                VoiceMicArc.Stroke = Brushes.White;
                VoiceMicStem.Fill = Brushes.White;
                VoiceMicBase.Fill = Brushes.White;
                VoiceMicSlash.Visibility = Visibility.Collapsed;

                VoiceIndicatorChip.Background = UiBrushes.Get(15, 20, 16);
                VoiceIndicatorChip.BorderBrush = UiBrushes.Get(28, 51, 34);
                VoiceIndicatorChip.ToolTip = "Микрофон активен";

                VoiceAppLabel.Text = "MIC";
                VoiceAppLabel.Foreground = UiBrushes.Get(140, 140, 150);
            }
        }

        private bool CheckIsForegroundFullscreen()
        {
            try
            {
                IntPtr fg = Win32.GetForegroundWindow();
                if (fg == IntPtr.Zero || fg == _hWnd)
                {
                    return _isFullscreenMode;
                }

                if (!Win32.IsWindowVisible(fg) || Win32.IsIconic(fg))
                {
                    return false;
                }

                var sb = new StringBuilder(256);
                Win32.GetClassName(fg, sb, 256);
                string cls = sb.ToString();

                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd")
                {
                    return false;
                }

                if (!Win32.GetWindowRect(fg, out Win32.RECT fgRect))
                {
                    return false;
                }

                IntPtr hMon = Win32.MonitorFromWindow(fg, Win32.MONITOR_DEFAULTTONEAREST);
                if (hMon == IntPtr.Zero) return false;

                Win32.MONITORINFO mi = new Win32.MONITORINFO
                {
                    cbSize = Marshal.SizeOf(typeof(Win32.MONITORINFO))
                };
                if (!Win32.GetMonitorInfo(hMon, ref mi)) return false;

                bool covers = fgRect.Left <= mi.rcMonitor.Left + 2 &&
                              fgRect.Top <= mi.rcMonitor.Top + 2 &&
                              fgRect.Right >= mi.rcMonitor.Right - 2 &&
                              fgRect.Bottom >= mi.rcMonitor.Bottom - 2;

                IntPtr hNiobeMon = Win32.MonitorFromWindow(_hWnd, Win32.MONITOR_DEFAULTTONEAREST);
                if (hMon == hNiobeMon)
                {
                    return covers;
                }
                return covers || _isFullscreenMode;
            }
            catch
            {
                return false;
            }
        }

        private void SnippingWatchdogTimer_Tick(object? sender, EventArgs e)
        {
            if (_isHiddenForCapture) return;
            bool isSnipping = CheckIsSnippingActive();

            if (isSnipping && !_isSnippingActive)
            {
                PlaceWidgetUnderSnippingTool();
            }
            else if (!isSnipping && _isSnippingActive)
            {
                RestoreWidgetTopmost();
            }
        }

        private bool CheckIsSnippingActive()
        {
            try
            {
                IntPtr fgHwnd = Win32.GetForegroundWindow();
                if (fgHwnd != IntPtr.Zero && fgHwnd != _hWnd)
                {
                    if (fgHwnd != _lastSnipFgHwnd)
                    {
                        _lastSnipFgHwnd = fgHwnd;
                        Win32.GetWindowThreadProcessId(fgHwnd, out uint pid);
                        if (pid != _lastSnipFgPid)
                        {
                            _lastSnipFgPid = pid;
                            string? procName = ProcessHelper.TryGetProcessNameById(pid);
                            _lastSnipFgIsClipper = string.Equals(procName, "ScreenClippingHost", StringComparison.OrdinalIgnoreCase);
                        }
                    }

                    if (_lastSnipFgIsClipper)
                        return true;
                }

                if (_isSnippingActive)
                {
                    var now = DateTime.UtcNow;
                    if ((now - _lastSnipActiveProcCheckUtc).TotalMilliseconds >= 300)
                    {
                        _lastSnipActiveProcCheckUtc = now;
                        return ProcessHelper.HasProcess("ScreenClippingHost");
                    }
                    return true;
                }
            }
            catch { }
            return false;
        }

        private void PlaceWidgetUnderSnippingTool()
        {
            _isSnippingActive = true;
            _lastSnipActiveProcCheckUtc = DateTime.UtcNow;

            Opacity = 1.0;
            IsHitTestVisible = true;
            Topmost = false;

            if (_hWnd != IntPtr.Zero)
            {
                int exStyle = Win32.GetWindowLong(_hWnd, Win32.GWL_EXSTYLE);
                exStyle &= ~Win32.WS_EX_TOPMOST;
                Win32.SetWindowLong(_hWnd, Win32.GWL_EXSTYLE, exStyle);

                IntPtr fg = Win32.GetForegroundWindow();
                IntPtr insertAfter = (fg != IntPtr.Zero && fg != _hWnd) ? fg : Win32.HWND_NOTOPMOST;

                Win32.SetWindowPos(_hWnd, insertAfter, 0, 0, 0, 0,
                    Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
            }
        }

        public void BeginHideForScreenCapture()
        {
            _isHiddenForCapture = true;
            _collapseDebounceTimer.Stop();
            _trackToastTimer.Stop();
            CloseImagePreview();

            if (_hWnd != IntPtr.Zero)
            {
                Win32.SetWindowDisplayAffinity(_hWnd, Win32.WDA_EXCLUDEFROMCAPTURE);
            }

            Visibility = Visibility.Hidden;
        }

        public void EndHideForScreenCapture(bool collapseIfUnpinned = true)
        {
            _isHiddenForCapture = false;

            if (_hWnd != IntPtr.Zero)
            {
                Win32.SetWindowDisplayAffinity(_hWnd, Win32.WDA_NONE);
            }

            bool stayHiddenByTimer = _hideTimer != null && _hideTimer.IsEnabled;
            bool stayHiddenByFullscreen = _isFullscreenMode && _settings.FullscreenMode == "Hide" && !_isExpanded;

            if (!stayHiddenByTimer && !stayHiddenByFullscreen)
            {
                Visibility = Visibility.Visible;
                EnsureTopmost();
            }

            if (collapseIfUnpinned && _isExpanded && !_isPinned && !PillBorder.IsMouseOver)
            {
                CollapseNiobe();
            }
        }

        private void RestoreWidgetTopmost()
        {
            _isSnippingActive = false;

            Opacity = 1.0;
            IsHitTestVisible = true;
            Topmost = true;

            if (_hWnd != IntPtr.Zero)
            {
                int exStyle = Win32.GetWindowLong(_hWnd, Win32.GWL_EXSTYLE);
                exStyle |= Win32.WS_EX_TOPMOST;
                Win32.SetWindowLong(_hWnd, Win32.GWL_EXSTYLE, exStyle);

                Win32.SetWindowPos(_hWnd, Win32.HWND_TOPMOST, 0, 0, 0, 0,
                    Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
            }
        }

        #endregion
    }
}
