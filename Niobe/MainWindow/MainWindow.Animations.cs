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

        private void UpdateRenderLoopState()
        {
            if (_waveBars.Length != 14) return;

            bool isPlaying = _mediaService.IsPlaying;
            bool needWave = isPlaying && !_isExpanded && !IsIphoneBarActive && !_isIslandNotifActive &&
                            _selectedCompactActivity == CompactActivityKind.Media &&
                            _settings.ShowCompactWave &&
                            WaveVisualizerBorder?.Visibility == Visibility.Visible &&
                            !string.Equals(_settings.WaveStyle ?? "Rainbow", "Off", StringComparison.OrdinalIgnoreCase);

            bool needShimmer = _isExpanded && MainTabView?.Visibility == Visibility.Visible && _settings.AdaptivePlayerGlow;
            bool needRecPulse = _isRecording && (RecordingDot != null || CompactRecDot != null);
            bool needAccentColor = _settings.AdaptivePlayerGlow ||
                                   (!_isExpanded && _settings.ShowCompactWave && string.Equals(_settings.WaveStyle, "Cover", StringComparison.OrdinalIgnoreCase));
            bool needAccentLerp = needAccentColor && (
                                  Math.Abs(_targetAccentColor.R - _currentAccentR) > 0.3 ||
                                  Math.Abs(_targetAccentColor.G - _currentAccentG) > 0.3 ||
                                  Math.Abs(_targetAccentColor.B - _currentAccentB) > 0.3);

            if (!needWave && WaveVisualizerBorder?.Visibility == Visibility.Visible)
            {
                ResetWaveBarsToIdle();
            }

            if (_isExpanded && MainTabView?.Visibility == Visibility.Visible && !_settings.AdaptivePlayerGlow && !_shimmerStaticApplied)
            {
                UpdatePlayerCardShimmer(0, isPlaying);
            }

            bool shouldRun = Visibility == Visibility.Visible && (needWave || needShimmer || needRecPulse || needAccentLerp);

            if (shouldRun && !_isRenderLoopAttached)
            {
                if (!_animStopwatch.IsRunning) _animStopwatch.Start();
                _lastRenderTime = -1;
                CompositionTarget.Rendering += OnCompositionRendering;
                _isRenderLoopAttached = true;
            }
            else if (!shouldRun && _isRenderLoopAttached)
            {
                CompositionTarget.Rendering -= OnCompositionRendering;
                _isRenderLoopAttached = false;
                _animStopwatch.Stop();
            }
        }

        private void ResetWaveBarsToIdle()
        {
            if (_waveBars.Length != 14) return;
            string waveStyle = _settings.WaveStyle ?? "Rainbow";
            bool isOff = string.Equals(waveStyle, "Off", StringComparison.OrdinalIgnoreCase);
            if (isOff)
            {
                if (_waveStaticApplied) return;
                var offColor = Color.FromRgb(64, 64, 78);
                for (int i = 0; i < 14; i++)
                {
                    _waveBars[i].Height = 3.5;
                    _waveBrushes[i].Color = offColor;
                }
                _waveStaticApplied = true;
                return;
            }

            _waveStaticApplied = false;
            var idleColor = Color.FromArgb(190, _currentAccentColor.R, _currentAccentColor.G, _currentAccentColor.B);
            for (int i = 0; i < 14; i++)
            {
                double restHeight = 3.0 + _waveEnvelopes[i] * 3.5;
                _currentHeights[i] = restHeight;
                _waveBars[i].Height = restHeight;
                if (waveStyle == "Rainbow")
                {
                    double phase = i * 0.065;
                    byte r = (byte)Math.Clamp((0.56 + 0.24 * Math.Cos(2.0 * Math.PI * phase)) * 255.0, 0, 255);
                    byte g = (byte)Math.Clamp((0.56 + 0.24 * Math.Cos(2.0 * Math.PI * (phase + 0.33))) * 255.0, 0, 255);
                    byte b = (byte)Math.Clamp((0.56 + 0.24 * Math.Cos(2.0 * Math.PI * (phase + 0.67))) * 255.0, 0, 255);
                    _waveBrushes[i].Color = Color.FromRgb(r, g, b);
                }
                else
                {
                    _waveBrushes[i].Color = idleColor;
                }
            }
        }

        private void UpdatePlaybackTimelineTimerState()
        {
            bool shouldRun = _isExpanded && _activeTabIndex == 0 && _mediaService.IsPlaying && Visibility == Visibility.Visible;
            if (shouldRun && !_playbackTimelineTimer.IsEnabled)
            {
                _playbackTimelineTimer.Start();
            }
            else if (!shouldRun && _playbackTimelineTimer.IsEnabled)
            {
                _playbackTimelineTimer.Stop();
            }
        }

        private void OnCompositionRendering(object? sender, EventArgs e)
        {
            if (_waveBars.Length != 14 || Visibility != Visibility.Visible)
            {
                UpdateRenderLoopState();
                return;
            }

            bool isPlaying = _mediaService.IsPlaying;
            bool needWave = isPlaying && !_isExpanded && !IsIphoneBarActive && !_isIslandNotifActive && _selectedCompactActivity == CompactActivityKind.Media && _settings.ShowCompactWave && WaveVisualizerBorder.Visibility == Visibility.Visible && !string.Equals(_settings.WaveStyle ?? "Rainbow", "Off", StringComparison.OrdinalIgnoreCase);
            bool needShimmer = _isExpanded && MainTabView.Visibility == Visibility.Visible && _settings.AdaptivePlayerGlow;
            bool needRecPulse = _isRecording && (RecordingDot != null || CompactRecDot != null);
            bool needAccentColor = _settings.AdaptivePlayerGlow ||
                                   (!_isExpanded && _settings.ShowCompactWave && string.Equals(_settings.WaveStyle, "Cover", StringComparison.OrdinalIgnoreCase));
            bool needAccentLerp = needAccentColor && (
                                  Math.Abs(_targetAccentColor.R - _currentAccentR) > 0.3 ||
                                  Math.Abs(_targetAccentColor.G - _currentAccentG) > 0.3 ||
                                  Math.Abs(_targetAccentColor.B - _currentAccentB) > 0.3);

            if (!needWave && !needShimmer && !needRecPulse && !needAccentLerp)
            {
                UpdateRenderLoopState();
                return;
            }

            double t = _animStopwatch.Elapsed.TotalSeconds;
            double minInterval = needShimmer ? 0.040 : 0.033;
            if (_lastRenderTime >= 0 && (t - _lastRenderTime) < minInterval)
                return;
            _lastRenderTime = t;

            if (needRecPulse)
            {
                double recOpacity = 0.55 + 0.45 * Math.Abs(Math.Sin(t * 3.0));
                if (RecordingDot != null) RecordingDot.Opacity = recOpacity;
                if (CompactRecDot != null) CompactRecDot.Opacity = recOpacity;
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
                var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
                if (!_settings.AdaptivePlayerGlow)
                {
                    if (_shimmerStaticApplied) return;

                    PlayerCardBgBrush.StartPoint = new Point(0, 0);
                    PlayerCardBgBrush.EndPoint = new Point(1, 1);
                    PlayerCardBgStop0.Color = theme.CardBg;
                    PlayerCardBgStop1.Color = theme.CardBg;
                    PlayerCardBgStop2.Color = theme.CardBg;

                    PlayerCardBorderStop0.Color = theme.CardBorder;
                    PlayerCardBorderStop1.Color = theme.CardBorder;
                    if (PlayerCardBorderStop2 != null) PlayerCardBorderStop2.Color = theme.CardBorder;

                    Color staticFill = GetReadableAccent(theme, _userAccentColor);
                    if (PlayerProgressFillBrush != null && PlayerProgressFill.Background == PlayerProgressFillBrush)
                    {
                        PlayerProgressFillStop0.Color = staticFill;
                        PlayerProgressFillStop1.Color = staticFill;
                    }
                    if (FindResource("ThemeSliderTrack") is Brush staticTrackBrush)
                    {
                        PlayerProgressTrack.Background = staticTrackBrush;
                    }
                    ExpandedAppSource.Foreground = UiBrushes.Get(theme.TextMuted);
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

                if (theme.IsLight)
                {
                    Color c0 = HsvToColor(h1, sat * 0.22, 0.96);
                    Color c1 = HsvToColor(h2, sat * 0.14, 0.93);
                    PlayerCardBgStop0.Color = Color.FromArgb(245, c0.R, c0.G, c0.B);
                    PlayerCardBgStop1.Color = Color.FromArgb(245, c1.R, c1.G, c1.B);
                    PlayerCardBgStop2.Color = theme.CardBg;

                    double bVal = isPlaying ? (0.68 + 0.10 * Math.Sin(t * 1.6)) : 0.55;
                    PlayerCardBorderStop0.Color = HsvToColor(h1, sat * 0.55, bVal);
                    PlayerCardBorderStop1.Color = HsvToColor(h2, sat * 0.35, bVal * 0.82);
                    if (PlayerCardBorderStop2 != null) PlayerCardBorderStop2.Color = theme.CardBorder;
                }
                else
                {
                    double bgLuma0 = 0.15 + 0.04 * Math.Sin(t * (speed * 1.2));
                    double bgLuma1 = 0.08 + 0.03 * Math.Cos(t * speed);
                    byte bgA = theme.IsLiquidGlass ? (byte)172 : (byte)255;

                    Color g0 = HsvToColor(h1, sat * 0.75, bgLuma0);
                    Color g1 = HsvToColor(h2, sat * 0.65, bgLuma1);
                    PlayerCardBgStop0.Color = Color.FromArgb(bgA, g0.R, g0.G, g0.B);
                    PlayerCardBgStop1.Color = Color.FromArgb(bgA, g1.R, g1.G, g1.B);
                    PlayerCardBgStop2.Color = theme.IsLiquidGlass ? Color.FromArgb(150, 18, 26, 42) : Color.FromRgb(10, 10, 12);

                    double borderGlow = isPlaying ? (0.46 + 0.14 * Math.Sin(t * 1.6)) : 0.32;
                    PlayerCardBorderStop0.Color = HsvToColor(h1, sat * 0.75, borderGlow);
                    PlayerCardBorderStop1.Color = HsvToColor(h2, sat * 0.55, borderGlow * 0.42);
                    if (PlayerCardBorderStop2 != null)
                    {
                        PlayerCardBorderStop2.Color = theme.IsLiquidGlass ? Color.FromArgb(95, 200, 224, 255) : Color.FromRgb(22, 18, 24);
                    }
                }

                Color fillPrimary = HsvToColor(h1, Math.Min(1.0, sat * 1.15), theme.IsLight ? 0.82 : 0.95);
                Color fillSecondary = HsvToColor(h2, Math.Min(1.0, sat * 1.05), theme.IsLight ? 0.74 : 0.88);

                if (PlayerProgressFillBrush != null && PlayerProgressFill.Background == PlayerProgressFillBrush)
                {
                    PlayerProgressFillStop0.Color = fillPrimary;
                    PlayerProgressFillStop1.Color = fillSecondary;
                }
                else if (PlayerProgressFill.Background is SolidColorBrush solidFill && !solidFill.IsFrozen)
                {
                    solidFill.Color = fillPrimary;
                }

                Color tagColor = HsvToColor(h1, sat * (theme.IsLight ? 0.75 : 0.60), theme.IsLight ? 0.56 : 0.78);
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

        private bool IsIphoneBarActive =>
            _isFullscreenMode
                ? string.Equals(_settings.FullscreenMode, "Mini", StringComparison.OrdinalIgnoreCase)
                : _isWindowBarMode;

        private double GetWindowBarWidth() =>
            Math.Clamp(_settings.WindowBarWidth > 0 ? _settings.WindowBarWidth : IPHONE_BAR_WIDTH, 60.0, 360.0);

        private double GetIndicatorSlotWidth() => _settings.CompactIndicatorMode switch
        {
            "Keyboard" => 52,
            "Vpn" => 54,
            "System" => 88,
            _ => 0
        };

        private double CalculateCompactWidth()
        {
            if (_selectedCompactActivity == CompactActivityKind.Timer) return 300;
            if (_selectedCompactActivity == CompactActivityKind.Discord) return 276;
            if (_selectedCompactActivity == CompactActivityKind.Recording) return 260;

            double targetWidth = COMPACT_WIDTH;
            if (_hasTrackCover && _settings.ShowCompactCover) targetWidth += 32;
            targetWidth += GetIndicatorSlotWidth();
            if (_isRecording) targetWidth += 76;
            if (!_settings.ShowCompactWave) targetWidth -= 62;
            if (!_settings.ShowCompactStatus) targetWidth -= 58;
            if (!_settings.ShowCompactClock) targetWidth -= 38;
            if (_isToastActive && _settings.ShowTrackToasts) targetWidth += 120;
            return Math.Max(200, targetWidth);
        }

        public void UpdatePillWidth(bool animate = true)
        {
            if (_isExpanded || IsIphoneBarActive || _isIslandNotifActive) return;

            double targetWidth = CalculateCompactWidth();
            double targetHeight = GetTargetCompactHeight();

            if (animate)
            {
                double startWidth = PillBorder.ActualWidth > 0 ? PillBorder.ActualWidth : targetWidth;
                double startHeight = PillBorder.ActualHeight > 0 ? PillBorder.ActualHeight : targetHeight;
                var widthAnim = new DoubleAnimation(startWidth, targetWidth, TimeSpan.FromMilliseconds(300))
                {
                    EasingFunction = FluidEaseOut
                };
                widthAnim.Completed += (s, e) => UpdateMarqueeAnimation();
                PillBorder.BeginAnimation(WidthProperty, widthAnim);
                PillBorder.BeginAnimation(HeightProperty, new DoubleAnimation(startHeight, targetHeight, TimeSpan.FromMilliseconds(260)) { EasingFunction = FluidEaseOut });
            }
            else
            {
                PillBorder.BeginAnimation(WidthProperty, null);
                PillBorder.BeginAnimation(HeightProperty, null);
                PillBorder.Width = targetWidth;
                PillBorder.Height = targetHeight;
                UpdateMarqueeAnimation();
            }
        }

        public void TriggerTrackToast()
        {
            if (_isFullscreenMode || IsIphoneBarActive || _isIslandNotifActive || _selectedCompactActivity != CompactActivityKind.Media || !_settings.ShowTrackToasts) return;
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
            if (_isIslandNotifActive) return;
            if (!_isExpanded && IsIphoneBarActive)
            {
                PillBorder.BorderBrush = UiBrushes.Get(_userAccentColor);
            }
            if (!_isExpanded && _settings.ExpandTrigger != "Click")
            {
                ExpandNiobe();
            }
        }

        private void Pill_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!_isExpanded && (IsIphoneBarActive || _settings.ExpandTrigger == "Click"))
            {
                ExpandNiobe();
                e.Handled = true;
            }
        }

        private void Pill_MouseLeave(object sender, MouseEventArgs e)
        {
            if (!_isExpanded && IsIphoneBarActive && !_isIslandNotifActive)
            {
                PillBorder.BorderBrush = GetIphoneBarStatusBorderBrush();
            }
            if (!_isPinned && _isExpanded && !_isImagePreviewOpen && !_isFolderDialogOpen && !_isDraggingExternalFile)
            {
                _collapseDebounceTimer.Start();
            }
        }

        public void ToggleExpand()
        {
            if (_isExpanded) CollapseNiobe();
            else ExpandNiobe();
        }

        private void ApplyRootTopOffset()
        {
            if (RootLayoutGrid == null) return;
            RootLayoutGrid.BeginAnimation(MarginProperty, null);
            RootLayoutGrid.Margin = new Thickness(0, _settings.TopOffset, 0, 0);
        }

        public void ExpandNiobe()
        {
            if (_isExpanded) return;
            if (_isIslandNotifActive)
            {
                DismissIslandNotification(refreshCompact: false);
            }
            _isExpanded = true;
            _idleTrimTimer.Stop();
            _trackToastTimer.Stop();
            _isToastActive = false;
            EnsureTopmost();
            if (_activeTabIndex != 0 &&
                _lastCollapsedUtc != DateTime.MinValue &&
                (DateTime.UtcNow - _lastCollapsedUtc).TotalSeconds >= 30.0 &&
                _lastTabSwitchUtc <= _lastCollapsedUtc)
            {
                SwitchTab(0);
            }
            if (_activeTabIndex == 0)
            {
                _mediaService.RefreshTimeline();
                UpdatePlaybackProgressUI(_mediaService.Position, _mediaService.Duration);
            }
            else if (_activeTabIndex == 1 && (_clipboardDirty || ClipboardHistoryListContainer?.Children.Count == 0))
            {
                RenderClipboardHistory();
            }
            if (_activeTabIndex == 6 && _hWnd != IntPtr.Zero)
            {
                Win32.SetActivatable(_hWnd, true);
            }
            if (_activeTabIndex == 7)
            {
                _totpUiTimer?.Start();
                UpdateTotpCodesTick();
            }
            UpdatePlaybackTimelineTimerState();
            UpdateRenderLoopState();

            var duration = TimeSpan.FromMilliseconds(310);

            bool isWinBar = IsIphoneBarActive;
            double fallbackW = isWinBar ? GetWindowBarWidth() : COMPACT_WIDTH;
            double fallbackH = isWinBar ? IPHONE_BAR_HEIGHT : GetTargetCompactHeight();
            double startWidth = PillBorder.ActualWidth > 0 ? PillBorder.ActualWidth : fallbackW;
            double startHeight = PillBorder.ActualHeight > 0 ? PillBorder.ActualHeight : fallbackH;

            ApplyRootTopOffset();
            ApplyPillThemeAppearance(isExpanded: true);
            PillBorder.ToolTip = null;
            PillBorder.Cursor = Cursors.Arrow;

            var widthAnim = new DoubleAnimation(startWidth, _settings.ExpandedWidth, duration) { EasingFunction = SmoothDecelEase };
            var heightAnim = new DoubleAnimation(startHeight, _settings.ExpandedHeight, duration) { EasingFunction = SmoothDecelEase };

            PillBorder.BeginAnimation(WidthProperty, widthAnim);
            PillBorder.BeginAnimation(HeightProperty, heightAnim);
            PillBorder.BorderThickness = new Thickness(1.2);
            PillBorder.CornerRadius = new CornerRadius(_settings.CornerRadius);

            CompactView.BeginAnimation(OpacityProperty, null);
            ExpandedView.BeginAnimation(OpacityProperty, null);

            if (CompactView.Visibility == Visibility.Visible)
            {
                var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(100)) { EasingFunction = FluidEaseOut };
                fadeOut.Completed += (s, e) =>
                {
                    if (!_isExpanded) return;
                    CompactView.Visibility = Visibility.Collapsed;
                    ExpandedView.Opacity = 0;
                    ExpandedView.Visibility = Visibility.Visible;
                    ExpandedView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(190)) { EasingFunction = SmoothDecelEase });
                };
                CompactView.BeginAnimation(OpacityProperty, fadeOut);
            }
            else
            {
                CompactView.Opacity = 0;
                CompactView.Visibility = Visibility.Collapsed;
                ExpandedView.Opacity = 0;
                ExpandedView.Visibility = Visibility.Visible;
                ExpandedView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(190)) { EasingFunction = SmoothDecelEase });
            }
        }

        public void CollapseNiobe()
        {
            if (!_isExpanded) return;
            CloseImagePreview();
            CloseWifiPasswordInput();
            StopBluetoothNearbyScan();
            StopActionsTabTimer();
            if (_activeTabIndex == 6) Keyboard.ClearFocus();
            if (_hWnd != IntPtr.Zero) Win32.SetActivatable(_hWnd, false);
            _isExpanded = false;
            _lastCollapsedUtc = DateTime.UtcNow;
            _trackToastTimer.Stop();
            _isToastActive = false;
            UpdatePlaybackTimelineTimerState();
            EnsureTopmost();

            if (ClipboardHistoryListContainer != null && ClipboardHistoryListContainer.Children.Count > 0)
            {
                ClipboardHistoryListContainer.Children.Clear();
                _clipboardDirty = true;
            }
            _idleTrimTimer.Stop();
            _idleTrimTimer.Start();

            if (SourcesMixerOverlay != null && SourcesMixerOverlay.Visibility == Visibility.Visible)
            {
                SourcesMixerOverlay.BeginAnimation(OpacityProperty, null);
                SourcesMixerOverlay.Visibility = Visibility.Collapsed;
                SourcesMixerOverlay.Opacity = 0.0;
            }

            _isFullscreenMode = CheckIsForegroundFullscreen();
            _isWindowBarMode = _settings.DesktopOnlyPillMode && CheckHasOpenWindowsOnMonitor();

            ExpandedView.BeginAnimation(OpacityProperty, null);
            double startExpOpacity = ExpandedView.Opacity > 0 ? ExpandedView.Opacity : 1.0;
            var fadeOut = new DoubleAnimation(startExpOpacity, 0, TimeSpan.FromMilliseconds(130)) { EasingFunction = FluidEaseOut };
            fadeOut.Completed += (s, e) =>
            {
                if (_isExpanded) return;
                ExpandedView.Visibility = Visibility.Collapsed;
                if (!IsIphoneBarActive && !(_isFullscreenMode && _settings.FullscreenMode == "Hide"))
                {
                    CompactView.Visibility = Visibility.Visible;
                    CompactView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(190)) { EasingFunction = SmoothDecelEase });
                }
                else
                {
                    CompactView.BeginAnimation(OpacityProperty, null);
                    CompactView.Opacity = 0;
                    CompactView.Visibility = Visibility.Collapsed;
                }
            };
            ExpandedView.BeginAnimation(OpacityProperty, fadeOut);

            RefreshCompactVisualMode(animate: true);
            UpdateRenderLoopState();
        }

        private void RefreshCompactVisualMode(bool animate)
        {
            if (_isExpanded || _isHiddenForCapture || _isIslandNotifActive) return;

            if (_isFullscreenMode && _settings.FullscreenMode == "Hide")
            {
                Visibility = Visibility.Collapsed;
                UpdateRenderLoopState();
                return;
            }

            if (_hideTimer == null || !_hideTimer.IsEnabled)
            {
                Visibility = Visibility.Visible;
            }

            if (IsIphoneBarActive)
            {
                ApplyIphoneBarLayout(animate);
            }
            else
            {
                ApplyNormalCompactLayout(animate);
            }
        }

        private void ApplyIphoneBarLayout(bool animate = true)
        {
            var duration = TimeSpan.FromMilliseconds(animate ? 320 : 0);

            if (CompactView != null)
            {
                CompactView.BeginAnimation(OpacityProperty, null);
                CompactView.Opacity = 0;
                CompactView.Visibility = Visibility.Collapsed;
            }

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            var barCorner = new CornerRadius(IPHONE_BAR_HEIGHT / 2.0);
            double targetW = GetWindowBarWidth();

            ApplyRootTopOffset();
            PillBorder.Background = theme.IsLiquidGlass ? CreateLiquidGlassPillBrush(theme) : UiBrushes.Get(theme.PillBg);
            PillBorder.CornerRadius = barCorner;
            PillBorder.BorderThickness = new Thickness(1.0);
            PillBorder.BorderBrush = GetIphoneBarStatusBorderBrush();
            PillBorder.Cursor = Cursors.Hand;
            PillBorder.ToolTip = "Niobe · Наведите или Ctrl+Shift+I";

            if (LiquidGlassSheenOverlay != null)
            {
                LiquidGlassSheenOverlay.CornerRadius = barCorner;
                LiquidGlassSheenOverlay.Visibility = theme.IsLiquidGlass ? Visibility.Visible : Visibility.Collapsed;
            }

            if (animate)
            {
                double startWidth = PillBorder.ActualWidth > 0 ? PillBorder.ActualWidth : targetW;
                double startHeight = PillBorder.ActualHeight > 0 ? PillBorder.ActualHeight : IPHONE_BAR_HEIGHT;

                PillBorder.BeginAnimation(WidthProperty, new DoubleAnimation(startWidth, targetW, duration) { EasingFunction = SmoothDecelEase });
                PillBorder.BeginAnimation(HeightProperty, new DoubleAnimation(startHeight, IPHONE_BAR_HEIGHT, duration) { EasingFunction = SmoothDecelEase });
            }
            else
            {
                PillBorder.BeginAnimation(WidthProperty, null);
                PillBorder.BeginAnimation(HeightProperty, null);
                PillBorder.Width = targetW;
                PillBorder.Height = IPHONE_BAR_HEIGHT;
            }
            UpdateRenderLoopState();
        }

        private void ApplyNormalCompactLayout(bool animate = true)
        {
            var duration = TimeSpan.FromMilliseconds(animate ? 320 : 0);
            ApplyRootTopOffset();

            ApplyPillThemeAppearance(isExpanded: false);
            PillBorder.BorderThickness = new Thickness(1.2);
            PillBorder.Cursor = Cursors.Arrow;
            PillBorder.ToolTip = null;

            if (CompactView != null)
            {
                bool wasCollapsed = CompactView.Visibility != Visibility.Visible;
                CompactView.Visibility = Visibility.Visible;
                if (wasCollapsed && animate)
                {
                    CompactView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(190)) { EasingFunction = SmoothDecelEase });
                }
                else
                {
                    CompactView.BeginAnimation(OpacityProperty, null);
                    CompactView.Opacity = 1;
                }
            }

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

            if (CompactIndicatorChip != null)
            {
                bool showInd = !string.Equals(_settings.CompactIndicatorMode, "Off", StringComparison.OrdinalIgnoreCase);
                CompactIndicatorChip.Height = 24;
                CompactIndicatorChip.Margin = new Thickness(0, 0, 8, 0);
                CompactIndicatorChip.Visibility = showInd ? Visibility.Visible : Visibility.Collapsed;
                if (showInd) UpdateCompactIndicator(force: true);
            }

            RefreshCompactActivityUI(animateWidth: false);

            double targetH = GetTargetCompactHeight();
            if (animate)
            {
                double targetCompact = CalculateCompactWidth();
                double startWidth = PillBorder.ActualWidth > 0 ? PillBorder.ActualWidth : targetCompact;
                double startHeight = PillBorder.ActualHeight > 0 ? PillBorder.ActualHeight : targetH;

                var widthAnim = new DoubleAnimation(startWidth, targetCompact, duration) { EasingFunction = SmoothDecelEase };
                widthAnim.Completed += (s, e) => UpdateMarqueeAnimation();
                PillBorder.BeginAnimation(WidthProperty, widthAnim);
                PillBorder.BeginAnimation(HeightProperty, new DoubleAnimation(startHeight, targetH, duration) { EasingFunction = SmoothDecelEase });
            }
            else
            {
                PillBorder.BeginAnimation(WidthProperty, null);
                PillBorder.BeginAnimation(HeightProperty, null);
                PillBorder.Height = targetH;
                UpdatePillWidth(false);
            }
            UpdateRenderLoopState();
        }

        private void FullscreenWatchdogTimer_Tick(object? sender, EventArgs e)
        {
            if (_isSnippingActive || _isHiddenForCapture) return;

            bool isFs = CheckIsForegroundFullscreen();
            bool wantBar = _settings.DesktopOnlyPillMode && CheckHasOpenWindowsOnMonitor();

            if (isFs != _isFullscreenMode || wantBar != _isWindowBarMode)
            {
                _isFullscreenMode = isFs;
                _isWindowBarMode = wantBar;
                if (!_isExpanded && !_isIslandNotifActive)
                {
                    RefreshCompactVisualMode(animate: true);
                }
            }
            else if (!_isExpanded && !IsIphoneBarActive && !_isIslandNotifActive && Visibility == Visibility.Visible &&
                     !string.Equals(_settings.CompactIndicatorMode, "Off", StringComparison.OrdinalIgnoreCase))
            {
                UpdateCompactIndicator();
            }
        }

        private bool CheckHasOpenWindowsOnMonitor()
        {
            try
            {
                if (_hWnd == IntPtr.Zero) return false;
                IntPtr hNiobeMon = Win32.MonitorFromWindow(_hWnd, Win32.MONITOR_DEFAULTTONEAREST);
                IntPtr shellWnd = Win32.GetShellWindow();
                uint myPid = (uint)Environment.ProcessId;
                bool foundOpenWindow = false;
                var clsBuf = _enumClassBuf;
                clsBuf.Clear();

                Win32.EnumWindows((hwnd, lParam) =>
                {
                    if (hwnd == _hWnd || !Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd))
                        return true;

                    clsBuf.Clear();
                    Win32.GetClassName(hwnd, clsBuf, 256);
                    string cls = clsBuf.ToString();

                    // In top-to-bottom Z-order, hitting the Desktop layer before any app window means clean desktop (or Win+D).
                    if (hwnd == shellWnd ||
                        cls == "Progman" ||
                        (cls == "WorkerW" && Win32.FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero))
                    {
                        return false;
                    }

                    if (cls == "WorkerW" ||
                        cls == "Shell_TrayWnd" ||
                        cls == "Shell_SecondaryTrayWnd" ||
                        cls == "Windows.UI.Core.CoreWindow" ||
                        cls == "ForegroundStaging" ||
                        cls == "ApplicationManager_DesktopShellWindow" ||
                        cls == "TaskListThumbnailWnd" ||
                        cls == "DummyDWMListenerWindow" ||
                        cls == "EdgeUiInputTopWndClass" ||
                        cls == "NativeHWNDHost" ||
                        cls == "Shell_InputSwitchTopLevelWindow" ||
                        cls == "NotifyIconOverflowWindow" ||
                        cls == "TopLevelWindowForOverflowXamlIsland" ||
                        cls == "XamlExplorerHostIslandWindow")
                    {
                        return true;
                    }

                    Win32.GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid == myPid)
                        return true;

                    if (Win32.IsWindowCloaked(hwnd))
                        return true;

                    int exStyle = Win32.GetWindowLong(hwnd, Win32.GWL_EXSTYLE);
                    if ((exStyle & Win32.WS_EX_TOOLWINDOW) != 0 && (exStyle & Win32.WS_EX_APPWINDOW) == 0)
                        return true;

                    if (!Win32.GetWindowRect(hwnd, out Win32.RECT rect))
                        return true;

                    if (rect.Width < 120 || rect.Height < 80)
                        return true;

                    IntPtr hMon = Win32.MonitorFromWindow(hwnd, Win32.MONITOR_DEFAULTTONEAREST);
                    if (hMon == hNiobeMon)
                    {
                        foundOpenWindow = true;
                        return false;
                    }

                    return true;
                }, IntPtr.Zero);

                return foundOpenWindow;
            }
            catch
            {
                return false;
            }
        }

        private int SampleCpuLoadPercent(bool forceSample)
        {
            if (!forceSample && (_telemetryTickCounter % 3 != 0))
                return _lastCpuPercent;

            try
            {
                if (Win32.GetSystemTimes(out var ftIdle, out var ftKernel, out var ftUser))
                {
                    ulong idle = ((ulong)ftIdle.dwHighDateTime << 32) | ftIdle.dwLowDateTime;
                    ulong kernel = ((ulong)ftKernel.dwHighDateTime << 32) | ftKernel.dwLowDateTime;
                    ulong user = ((ulong)ftUser.dwHighDateTime << 32) | ftUser.dwLowDateTime;

                    if (_prevCpuKernel != 0 || _prevCpuUser != 0)
                    {
                        ulong dIdle = idle - _prevCpuIdle;
                        ulong dKernel = kernel - _prevCpuKernel;
                        ulong dUser = user - _prevCpuUser;
                        ulong total = dKernel + dUser;
                        if (total > 0 && dIdle <= total)
                        {
                            _lastCpuPercent = (int)Math.Clamp(Math.Round(((total - dIdle) * 100.0) / total), 0, 100);
                        }
                    }

                    _prevCpuIdle = idle;
                    _prevCpuKernel = kernel;
                    _prevCpuUser = user;
                }
            }
            catch { }
            return _lastCpuPercent;
        }

        private void UpdateCompactIndicator(bool force = false)
        {
            if (CompactIndicatorChip == null || CompactIndicatorText == null) return;

            string mode = _settings.CompactIndicatorMode ?? "Keyboard";
            if (string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase))
            {
                if (CompactIndicatorChip.Visibility != Visibility.Collapsed)
                    CompactIndicatorChip.Visibility = Visibility.Collapsed;
                _lastIndicatorSignature = "Off";
                return;
            }

            if (CompactIndicatorChip.Visibility != Visibility.Visible)
                CompactIndicatorChip.Visibility = Visibility.Visible;

            if (string.Equals(mode, "Vpn", StringComparison.OrdinalIgnoreCase))
            {
                bool connected = HappVpnService.Instance.IsConnected;
                string code = "VPN";
                string serverName = "HAPP VPN";
                var sel = HappVpnService.Instance.SelectedServer;
                if (connected && sel != null)
                {
                    string norm = NormalizeFlagCode(sel.Flag);
                    if (!string.IsNullOrEmpty(norm) && norm != "VP") code = norm;
                    serverName = sel.Name;
                }

                string sig = $"Vpn:{connected}:{code}:{serverName}:{_settings.HappVpnColorMode}:{_userAccentColor}:{_settings.ThemePreset}";
                if (!force && sig == _lastIndicatorSignature) return;
                _lastIndicatorSignature = sig;

                CompactIndicatorIcon.Visibility = Visibility.Collapsed;
                CompactIndicatorDot.Visibility = Visibility.Visible;

                var themeVpn = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
                if (connected)
                {
                    Color vpnCol = GetVpnHighlightColor(themeVpn);
                    CompactIndicatorDot.Fill = UiBrushes.Get(vpnCol);
                    CompactIndicatorChip.Background = UiBrushes.Get(Color.FromArgb(themeVpn.IsLight ? (byte)30 : (byte)42, vpnCol.R, vpnCol.G, vpnCol.B));
                    CompactIndicatorChip.BorderBrush = UiBrushes.Get(Color.FromArgb(themeVpn.IsLight ? (byte)105 : (byte)95, vpnCol.R, vpnCol.G, vpnCol.B));
                    CompactIndicatorText.Foreground = UiBrushes.Get(vpnCol);
                    CompactIndicatorText.Text = code;
                    CompactIndicatorChip.ToolTip = $"HAPP VPN активен ({serverName})";
                }
                else
                {
                    var muted = themeVpn.TextMuted;
                    CompactIndicatorDot.Fill = UiBrushes.Get(muted);
                    CompactIndicatorChip.Background = UiBrushes.Get(themeVpn.IsLight ? themeVpn.TileBg : Color.FromRgb(20, 20, 24));
                    CompactIndicatorChip.BorderBrush = UiBrushes.Get(themeVpn.IsLight ? themeVpn.TileBorder : Color.FromRgb(40, 40, 52));
                    CompactIndicatorText.Foreground = UiBrushes.Get(themeVpn.TextSecondary);
                    CompactIndicatorText.Text = "VPN";
                    CompactIndicatorChip.ToolTip = "HAPP VPN отключён";
                }
                return;
            }

            if (string.Equals(mode, "System", StringComparison.OrdinalIgnoreCase))
            {
                _telemetryTickCounter++;
                int cpu = SampleCpuLoadPercent(force);
                int ram = Win32.GetMemoryLoadPercent();
                int peak = Math.Max(cpu, ram);

                string sig = $"Sys:{cpu}:{ram}";
                if (!force && sig == _lastIndicatorSignature) return;
                _lastIndicatorSignature = sig;

                CompactIndicatorIcon.Visibility = Visibility.Collapsed;
                CompactIndicatorDot.Visibility = Visibility.Visible;

                Color dotCol = peak >= 85
                    ? Color.FromRgb(255, 69, 58)
                    : (peak >= 60 ? Color.FromRgb(255, 159, 10) : Color.FromRgb(48, 209, 88));
                CompactIndicatorDot.Fill = UiBrushes.Get(dotCol);
                var themeSys = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
                CompactIndicatorChip.Background = themeSys.IsLight ? UiBrushes.Get(themeSys.TileBg) : UiBrushes.Get(18, 20, 26);
                CompactIndicatorChip.BorderBrush = themeSys.IsLight ? UiBrushes.Get(themeSys.TileBorder) : UiBrushes.Get(38, 42, 56);
                CompactIndicatorText.Foreground = themeSys.IsLight ? UiBrushes.Get(themeSys.TextPrimary) : UiBrushes.Get(226, 226, 238);
                CompactIndicatorText.Text = $"{cpu}%·{ram}%";
                CompactIndicatorChip.ToolTip = $"Процессор: {cpu}% · Память: {ram}%";
                return;
            }

            // Default: Keyboard layout (RU / EN / etc.)
            string lang = Win32.GetForegroundKeyboardLayoutCode();
            string kbSig = $"Kb:{lang}:{_userAccentColor}:{_settings.ThemePreset}";
            if (!force && kbSig == _lastIndicatorSignature) return;
            _lastIndicatorSignature = kbSig;

            var themeKb = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            CompactIndicatorDot.Visibility = Visibility.Collapsed;
            CompactIndicatorIcon.Visibility = Visibility.Visible;
            CompactIndicatorIcon.Foreground = UiBrushes.Get(_userAccentColor);
            CompactIndicatorChip.Background = themeKb.IsLight ? UiBrushes.Get(themeKb.TileBg) : UiBrushes.Get(20, 21, 32);
            CompactIndicatorChip.BorderBrush = themeKb.IsLight ? UiBrushes.Get(themeKb.TileBorder) : UiBrushes.Get(42, 45, 68);
            CompactIndicatorText.Text = lang;
            CompactIndicatorText.Foreground = lang == "RU"
                ? UiBrushes.Get(_userAccentColor)
                : (themeKb.IsLight ? UiBrushes.Get(themeKb.TextPrimary) : UiBrushes.Get(232, 232, 244));
            CompactIndicatorChip.ToolTip = $"Раскладка клавиатуры: {lang}";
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

                Win32.GetWindowThreadProcessId(fg, out uint fgPid);
                if (fgPid == (uint)Environment.ProcessId)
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

                if (cls == "Progman" ||
                    cls == "WorkerW" ||
                    cls == "Shell_TrayWnd" ||
                    cls == "Shell_SecondaryTrayWnd" ||
                    cls == "Windows.UI.Core.CoreWindow" ||
                    cls == "ForegroundStaging" ||
                    cls == "XamlExplorerHostIslandWindow" ||
                    cls == "MultitaskingViewFrame" ||
                    cls == "ApplicationManager_DesktopShellWindow" ||
                    cls == "NotifyIconOverflowWindow" ||
                    cls == "TaskListThumbnailWnd" ||
                    cls == "Shell_InputSwitchTopLevelWindow" ||
                    cls == "TopLevelWindowForOverflowXamlIsland" ||
                    cls == "EdgeUiInputTopWndClass")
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
                return false;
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

            if (_isExpanded && !_isPinned)
            {
                _isExpanded = false;
                _isToastActive = false;

                if (SourcesMixerOverlay != null && SourcesMixerOverlay.Visibility == Visibility.Visible)
                {
                    SourcesMixerOverlay.BeginAnimation(OpacityProperty, null);
                    SourcesMixerOverlay.Visibility = Visibility.Collapsed;
                    SourcesMixerOverlay.Opacity = 0.0;
                }
                if (ExpandedView != null)
                {
                    ExpandedView.BeginAnimation(OpacityProperty, null);
                    ExpandedView.Visibility = Visibility.Collapsed;
                    ExpandedView.Opacity = 0;
                }
                if (ClipboardHistoryListContainer != null && ClipboardHistoryListContainer.Children.Count > 0)
                {
                    ClipboardHistoryListContainer.Children.Clear();
                    _clipboardDirty = true;
                }
                UpdatePlaybackTimelineTimerState();
                UpdateRenderLoopState();
            }

            if (_hWnd != IntPtr.Zero)
            {
                Win32.SetWindowDisplayAffinity(_hWnd, Win32.WDA_EXCLUDEFROMCAPTURE);
            }

            Visibility = Visibility.Hidden;
            if (_hWnd != IntPtr.Zero)
            {
                Win32.ShowWindow(_hWnd, Win32.SW_HIDE);
            }
            try
            {
                Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
            }
            catch { }
        }

        public void EndHideForScreenCapture(bool collapseIfUnpinned = true)
        {
            _isHiddenForCapture = false;

            if (_hWnd != IntPtr.Zero)
            {
                Win32.SetWindowDisplayAffinity(_hWnd, Win32.WDA_NONE);
            }

            _isFullscreenMode = CheckIsForegroundFullscreen();
            _isWindowBarMode = _settings.DesktopOnlyPillMode && CheckHasOpenWindowsOnMonitor();

            bool stayHiddenByTimer = _hideTimer != null && _hideTimer.IsEnabled;
            bool stayHiddenByFullscreen = _isFullscreenMode && _settings.FullscreenMode == "Hide" && !_isExpanded;

            if (collapseIfUnpinned && _isExpanded && !_isPinned)
            {
                CollapseNiobe();
            }
            else if (!_isExpanded && !stayHiddenByTimer && !stayHiddenByFullscreen)
            {
                Visibility = Visibility.Visible;
                RefreshCompactVisualMode(animate: false);
                EnsureTopmost();
            }
            else if (_isExpanded && !stayHiddenByTimer)
            {
                Visibility = Visibility.Visible;
                EnsureTopmost();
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
