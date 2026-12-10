using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Niobe.Helpers;
using Niobe.Services;

namespace Niobe
{
    public partial class MainWindow
    {
        #region Volume Controls & Sources Mixer

        private static void ApplyVolumeGlyph(TextBlock? tb, float volume, bool isMuted, TextBlock? stateLabel = null)
        {
            if (tb == null) return;
            tb.FontFamily = UiBrushes.FluentIconFont;
            if (isMuted || volume <= 0)
            {
                tb.Text = "\uE74F";
                var redBrush = UiBrushes.Get(255, 107, 107);
                tb.Foreground = redBrush;
                if (stateLabel != null)
                {
                    stateLabel.Text = "Выкл";
                    stateLabel.Foreground = redBrush;
                }
            }
            else
            {
                tb.Text = volume < 35 ? "\uE993" : (volume < 70 ? "\uE994" : "\uE995");
                var secBrush = (Brush?)Application.Current?.TryFindResource("ThemeTextSecondary") ?? UiBrushes.Get(212, 212, 224);
                tb.Foreground = secBrush;
                if (stateLabel != null)
                {
                    stateLabel.Text = "Звук";
                    stateLabel.Foreground = secBrush;
                }
            }
        }

        private void AudioService_MasterVolumeChanged(object? sender, (float volume, bool isMuted) e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => AudioService_MasterVolumeChanged(sender, e)));
                return;
            }

            _isInternalVolumeUpdate = true;
            try
            {
                if (MasterVolumeSlider != null)
                    MasterVolumeSlider.Value = e.volume;
                if (MasterVolumeText != null)
                    MasterVolumeText.Text = $"{Math.Round(e.volume)}%";
                ApplyVolumeGlyph(MasterVolumeSpeakerIcon, e.volume, e.isMuted);
            }
            finally
            {
                _isInternalVolumeUpdate = false;
            }
        }

        private void MasterVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isInternalVolumeUpdate || !IsLoaded) return;
            float val = (float)e.NewValue;
            _audioService.SetVolume(val);
            if (MasterVolumeText != null)
            {
                MasterVolumeText.Text = $"{Math.Round(val)}%";
            }
            ApplyVolumeGlyph(MasterVolumeSpeakerIcon, val, val <= 0);
        }

        private void MasterVolumeMute_Click(object sender, MouseButtonEventArgs e)
        {
            bool isM = _audioService.ToggleMute();
            float cur = _audioService.GetVolume();
            ApplyVolumeGlyph(MasterVolumeSpeakerIcon, cur, isM);
            e.Handled = true;
        }

        private void MusicVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isInternalVolumeUpdate || !IsLoaded) return;
            float val = (float)e.NewValue;
            if (MusicVolumeText != null)
            {
                MusicVolumeText.Text = $"{Math.Round(val)}%";
            }
            ApplyVolumeGlyph(MusicVolumeMuteBtnText, val, val <= 0, MusicVolumeMuteLabel);

            if (_currentSource.ProcessKeywords != null && _currentSource.ProcessKeywords.Length > 0)
            {
                _audioService.SetAppVolume(_currentSource.ProcessKeywords, _currentSource.VolumeLabel, val);
            }
            else
            {
                _audioService.SetVolume(val);
            }
        }

        private void MusicVolumeMute_Click(object sender, MouseButtonEventArgs e)
        {
            if (MusicVolumeSlider.Value > 0)
            {
                _lastMusicVolume = MusicVolumeSlider.Value;
                MusicVolumeSlider.Value = 0;
                ApplyVolumeGlyph(MusicVolumeMuteBtnText, 0, true, MusicVolumeMuteLabel);

                if (_currentSource.ProcessKeywords != null && _currentSource.ProcessKeywords.Length > 0)
                    _audioService.SetAppVolume(_currentSource.ProcessKeywords, _currentSource.VolumeLabel, 0);
                else
                    _audioService.SetVolume(0);
            }
            else
            {
                double restore = _lastMusicVolume > 0 ? _lastMusicVolume : 100;
                MusicVolumeSlider.Value = restore;
                ApplyVolumeGlyph(MusicVolumeMuteBtnText, (float)restore, false, MusicVolumeMuteLabel);

                if (_currentSource.ProcessKeywords != null && _currentSource.ProcessKeywords.Length > 0)
                    _audioService.SetAppVolume(_currentSource.ProcessKeywords, _currentSource.VolumeLabel, (float)restore);
                else
                    _audioService.SetVolume((float)restore);
            }
            e.Handled = true;
        }

        private void PinnedVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isInternalVolumeUpdate || !IsLoaded || string.IsNullOrEmpty(_pinnedProcessName)) return;
            float val = (float)e.NewValue;
            if (PinnedVolumeText != null)
            {
                PinnedVolumeText.Text = $"{Math.Round(val)}%";
            }
            ApplyVolumeGlyph(PinnedVolumeMuteBtnText, val, val <= 0, PinnedVolumeMuteLabel);
            _audioService.SetAppVolume(new[] { _pinnedProcessName }, _pinnedDisplayName ?? _pinnedProcessName, val);
        }

        private void PinnedVolumeMute_Click(object sender, MouseButtonEventArgs e)
        {
            if (string.IsNullOrEmpty(_pinnedProcessName)) return;
            string dName = _pinnedDisplayName ?? _pinnedProcessName;
            bool isM = _audioService.ToggleAppMute(new[] { _pinnedProcessName }, dName);
            float cur = _audioService.GetAppVolume(new[] { _pinnedProcessName }, dName);
            PinnedVolumeSlider.Value = cur;
            ApplyVolumeGlyph(PinnedVolumeMuteBtnText, cur, isM, PinnedVolumeMuteLabel);
            e.Handled = true;
        }

        private void PinnedVolumeUnpin_Click(object sender, MouseButtonEventArgs e)
        {
            _pinnedProcessName = null;
            _pinnedDisplayName = null;
            _pinnedSourceInfo = null;
            UpdatePinnedRowUI();
            ShowTemporaryStatus("Приложение откреплено", 2.0);
            e.Handled = true;
        }

        private void UpdatePinnedRowUI()
        {
            if (PinnedVolumeRow == null || PinnedVolumePlaceholder == null) return;

            if (string.IsNullOrEmpty(_pinnedProcessName))
            {
                PinnedVolumeRow.Visibility = Visibility.Collapsed;
                PinnedVolumePlaceholder.Visibility = Visibility.Visible;
                return;
            }

            PinnedVolumePlaceholder.Visibility = Visibility.Collapsed;
            PinnedVolumeRow.Visibility = Visibility.Visible;

            string dName = _pinnedDisplayName ?? _pinnedProcessName;
            PinnedVolumeLabel.Text = dName;

            var src = _pinnedSourceInfo ?? AudioSourceInfo.FromAppIdOrProcess("", _pinnedProcessName);
            PinnedVolumeBadge.Background = UiBrushes.Get(src.BrandColor);
            PinnedVolumeBadgeText.Text = src.BadgeText;
            bool isBright = (src.BrandColor.R * 0.299 + src.BrandColor.G * 0.587 + src.BrandColor.B * 0.114) > 160;
            PinnedVolumeBadgeText.Foreground = isBright ? Brushes.Black : Brushes.White;
            PinnedVolumeText.Foreground = UiBrushes.Get(src.BrandColor);

            float cur = _audioService.GetAppVolume(new[] { _pinnedProcessName }, dName);
            PinnedVolumeSlider.Value = cur;
            PinnedVolumeText.Text = $"{Math.Round(cur)}%";
            ApplyVolumeGlyph(PinnedVolumeMuteBtnText, cur, cur <= 0, PinnedVolumeMuteLabel);
        }

        private void SourcesButton_Click(object sender, MouseButtonEventArgs e)
        {
            OpenSourcesDialog();
            e.Handled = true;
        }

        private void CloseSourcesDialog_Click(object sender, RoutedEventArgs e)
        {
            CloseSourcesDialog();
        }

        private void CloseSourcesDialog_Click(object sender, MouseButtonEventArgs e)
        {
            CloseSourcesDialog();
            e.Handled = true;
        }

        private void OpenSourcesDialog()
        {
            if (SourcesMixerOverlay == null) return;
            if (SettingsOverlay != null && SettingsOverlay.Visibility == Visibility.Visible)
            {
                SettingsOverlay.BeginAnimation(OpacityProperty, null);
                SettingsOverlay.Visibility = Visibility.Collapsed;
                SettingsOverlay.Opacity = 0.0;
            }
            PopulateSourcesDialog();
            SourcesMixerOverlay.Visibility = Visibility.Visible;
            var fadeIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = FluidEaseOut
            };
            SourcesMixerOverlay.BeginAnimation(OpacityProperty, fadeIn);
        }

        private void CloseSourcesDialog()
        {
            if (SourcesMixerOverlay == null || SourcesMixerOverlay.Visibility != Visibility.Visible) return;
            var fadeOut = new DoubleAnimation(SourcesMixerOverlay.Opacity, 0.0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = FluidEaseIn
            };
            fadeOut.Completed += (s, e) =>
            {
                SourcesMixerOverlay.Visibility = Visibility.Collapsed;
                UpdatePinnedRowUI();
            };
            SourcesMixerOverlay.BeginAnimation(OpacityProperty, fadeOut);
        }

        private void PopulateSourcesDialog()
        {
            if (SourcesSessionListContainer == null) return;
            SourcesSessionListContainer.Children.Clear();

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            var rowBg = UiBrushes.Get(theme.TileBg);
            var rowBorderBrush = UiBrushes.Get(theme.TileBorder);
            var innerBgBrush = UiBrushes.Get(theme.InnerBg);
            var cardBorderBrush = UiBrushes.Get(theme.CardBorder);
            var textPrimaryBrush = UiBrushes.Get(theme.TextPrimary);
            var textSecondaryBrush = UiBrushes.Get(theme.TextSecondary);
            var textMutedBrush = UiBrushes.Get(theme.TextMuted);
            var accentBrush = UiBrushes.Get(theme.IsLight ? DarkenForLightBg(_userAccentColor) : _userAccentColor);

            var sliderStyle = (Style)FindResource("ModernVolumeSliderStyle");

            var masterRow = new Border
            {
                Height = 46,
                Background = rowBg,
                BorderBrush = rowBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var masterGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
            masterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
            masterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            masterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            masterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            masterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });

            var masterLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var masterIconBorder = new Border
            {
                Background = innerBgBrush,
                BorderBrush = cardBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 0, 8, 0),
                Child = new TextBlock
                {
                    Text = "\uE995",
                    FontFamily = UiBrushes.FluentIconFont,
                    Foreground = accentBrush,
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            var masterTitleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            masterTitleStack.Children.Add(new TextBlock
            {
                Text = "Общая громкость",
                FontWeight = FontWeights.Bold,
                FontSize = 11.5,
                Foreground = textPrimaryBrush
            });
            masterTitleStack.Children.Add(new TextBlock
            {
                Text = "Системный вывод",
                FontSize = 9.0,
                Foreground = textMutedBrush
            });
            masterLeft.Children.Add(masterIconBorder);
            masterLeft.Children.Add(masterTitleStack);
            Grid.SetColumn(masterLeft, 0);
            masterGrid.Children.Add(masterLeft);

            float curMaster = _audioService.GetVolume();
            bool curMasterMuted = _audioService.IsMuted();
            var masterSlider = new Slider
            {
                Style = sliderStyle,
                Minimum = 0,
                Maximum = 100,
                Value = curMaster,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 8, 0)
            };
            Grid.SetColumn(masterSlider, 1);
            masterGrid.Children.Add(masterSlider);

            var masterPct = new TextBlock
            {
                Text = $"{Math.Round(curMaster)}%",
                FontWeight = FontWeights.SemiBold,
                FontSize = 11,
                Foreground = textPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(masterPct, 2);
            masterGrid.Children.Add(masterPct);

            var masterMute = new Border
            {
                Background = innerBgBrush,
                BorderBrush = cardBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Width = 28,
                Height = 26,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "Отключить / Включить звук системы"
            };
            var masterMuteText = new TextBlock
            {
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            ApplyVolumeGlyph(masterMuteText, curMaster, curMasterMuted);
            masterMute.Child = masterMuteText;
            masterMute.MouseLeftButtonDown += (s, e) =>
            {
                bool isM = _audioService.ToggleMute();
                float v = _audioService.GetVolume();
                ApplyVolumeGlyph(masterMuteText, v, isM);
                e.Handled = true;
            };
            Grid.SetColumn(masterMute, 3);
            masterGrid.Children.Add(masterMute);

            var masterTagPill = new Border
            {
                Background = innerBgBrush,
                BorderBrush = cardBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Width = 98,
                Height = 26,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "Система",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = textMutedBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(masterTagPill, 4);
            masterGrid.Children.Add(masterTagPill);

            masterSlider.ValueChanged += (s, e) =>
            {
                if (_isInternalVolumeUpdate) return;
                float nv = (float)e.NewValue;
                _audioService.SetVolume(nv);
                masterPct.Text = $"{Math.Round(nv)}%";
                ApplyVolumeGlyph(masterMuteText, nv, nv <= 0);
            };

            masterRow.Child = masterGrid;
            SourcesSessionListContainer.Children.Add(masterRow);

            SourcesSessionListContainer.Children.Add(new TextBlock
            {
                Text = "АКТИВНЫЕ ПРИЛОЖЕНИЯ",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = textMutedBrush,
                Margin = new Thickness(4, 6, 0, 6)
            });

            var sessions = _audioService.GetAllAudioSessions();
            if (sessions.Count == 0)
            {
                var emptyCard = new Border
                {
                    Background = rowBg,
                    BorderBrush = rowBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(16, 20, 16, 20),
                    Margin = new Thickness(0, 4, 0, 0),
                    Child = new TextBlock
                    {
                        Text = "Нет активных приложений, воспроизводящих звук",
                        Foreground = textMutedBrush,
                        FontSize = 11.5,
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                };
                SourcesSessionListContainer.Children.Add(emptyCard);
                return;
            }

            foreach (var sess in sessions)
            {
                var sessRowBorder = new Border
                {
                    Height = 46,
                    Background = rowBg,
                    BorderBrush = rowBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 0, 10, 0),
                    Margin = new Thickness(0, 0, 0, 6)
                };

                var rowGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });

                var appLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                bool isBright = (sess.SourceInfo.BrandColor.R * 0.299 + sess.SourceInfo.BrandColor.G * 0.587 + sess.SourceInfo.BrandColor.B * 0.114) > 160;
                var badgeBorder = new Border
                {
                    Background = UiBrushes.Get(sess.SourceInfo.BrandColor),
                    CornerRadius = new CornerRadius(6),
                    Width = 26,
                    Height = 26,
                    Margin = new Thickness(0, 0, 8, 0),
                    Child = new TextBlock
                    {
                        Text = sess.SourceInfo.BadgeText,
                        FontSize = 10,
                        FontWeight = FontWeights.ExtraBold,
                        Foreground = isBright ? Brushes.Black : Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };

                var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                nameStack.Children.Add(new TextBlock
                {
                    Text = sess.DisplayName,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 11.5,
                    Foreground = textPrimaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 132
                });
                nameStack.Children.Add(new TextBlock
                {
                    Text = sess.ProcessName + ".exe",
                    FontSize = 9.0,
                    Foreground = textMutedBrush
                });
                appLeft.Children.Add(badgeBorder);
                appLeft.Children.Add(nameStack);
                Grid.SetColumn(appLeft, 0);
                rowGrid.Children.Add(appLeft);

                var sessSlider = new Slider
                {
                    Style = sliderStyle,
                    Minimum = 0,
                    Maximum = 100,
                    Value = sess.Volume,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 8, 0)
                };
                Grid.SetColumn(sessSlider, 1);
                rowGrid.Children.Add(sessSlider);

                var sessPct = new TextBlock
                {
                    Text = $"{Math.Round(sess.Volume)}%",
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 11,
                    Foreground = UiBrushes.Get(theme.IsLight ? DarkenForLightBg(sess.SourceInfo.BrandColor) : sess.SourceInfo.BrandColor),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                Grid.SetColumn(sessPct, 2);
                rowGrid.Children.Add(sessPct);

                var sessMute = new Border
                {
                    Background = innerBgBrush,
                    BorderBrush = cardBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Width = 28,
                    Height = 26,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand,
                    ToolTip = "Заглушить / Включить звук"
                };
                var sessMuteText = new TextBlock
                {
                    FontSize = 11.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ApplyVolumeGlyph(sessMuteText, sess.Volume, sess.IsMuted);
                sessMute.Child = sessMuteText;
                uint targetPid = sess.ProcessId;
                sessMute.MouseLeftButtonDown += (s, e) =>
                {
                    bool isM = _audioService.ToggleSessionMuteByPid(targetPid);
                    ApplyVolumeGlyph(sessMuteText, (float)sessSlider.Value, isM);
                    e.Handled = true;
                };
                Grid.SetColumn(sessMute, 3);
                rowGrid.Children.Add(sessMute);

                bool isPinned = string.Equals(_pinnedProcessName, sess.ProcessName, StringComparison.OrdinalIgnoreCase);
                var pinBorder = new Border
                {
                    Background = isPinned ? UiBrushes.Get(Color.FromArgb(46, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B)) : innerBgBrush,
                    BorderBrush = isPinned ? UiBrushes.Get(_userAccentColor) : cardBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Width = 98,
                    Height = 26,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand,
                    ToolTip = isPinned ? "Приложение уже закреплено на панели громкости" : "Закрепить этот регулятор на панели громкости Niobe"
                };
                var pinStack = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                pinStack.Children.Add(new TextBlock
                {
                    Text = isPinned ? "\uE77A" : "\uE718",
                    FontFamily = UiBrushes.FluentIconFont,
                    Foreground = accentBrush,
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                pinStack.Children.Add(new TextBlock
                {
                    Text = isPinned ? "Закреплено" : "Закрепить",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isPinned ? accentBrush : textSecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });
                pinBorder.Child = pinStack;

                var capturedSess = sess;
                pinBorder.MouseLeftButtonDown += (s, e) =>
                {
                    if (isPinned)
                    {
                        _pinnedProcessName = null;
                        _pinnedDisplayName = null;
                        _pinnedSourceInfo = null;
                    }
                    else
                    {
                        _pinnedProcessName = capturedSess.ProcessName;
                        _pinnedDisplayName = capturedSess.DisplayName;
                        _pinnedSourceInfo = capturedSess.SourceInfo;
                    }
                    UpdatePinnedRowUI();
                    PopulateSourcesDialog();
                    e.Handled = true;
                };
                Grid.SetColumn(pinBorder, 4);
                rowGrid.Children.Add(pinBorder);

                sessSlider.ValueChanged += (s, e) =>
                {
                    float nv = (float)e.NewValue;
                    _audioService.SetSessionVolumeByPid(targetPid, nv);
                    sessPct.Text = $"{Math.Round(nv)}%";
                    ApplyVolumeGlyph(sessMuteText, nv, nv <= 0);

                    if (string.Equals(_pinnedProcessName, capturedSess.ProcessName, StringComparison.OrdinalIgnoreCase))
                    {
                        PinnedVolumeSlider.Value = nv;
                    }
                };

                sessRowBorder.Child = rowGrid;
                SourcesSessionListContainer.Children.Add(sessRowBorder);
            }
        }

        #endregion
    }
}
