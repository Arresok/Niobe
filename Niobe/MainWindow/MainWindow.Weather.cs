using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Niobe.Helpers;
using Niobe.Services;

namespace Niobe
{
    public partial class MainWindow
    {
        private readonly WeatherService _weatherService = new();
        private readonly DispatcherTimer _weatherRefreshTimer = new();
        private WeatherSnapshot? _lastWeatherSnapshot;
        private WeatherCityOption? _cachedIpLocation;
        private bool _isWeatherLoading;
        private string? _lastWeatherError;

        private void InitializeWeather()
        {
            _weatherRefreshTimer.Tick -= WeatherRefreshTimer_Tick;
            _weatherRefreshTimer.Tick += WeatherRefreshTimer_Tick;
            ConfigureWeatherRefreshTimer();
            _weatherRefreshTimer.Start();
        }

        private void ConfigureWeatherRefreshTimer()
        {
            int minutes = Math.Clamp(_settings.WeatherRefreshMinutes, 15, 180);
            _weatherRefreshTimer.Interval = TimeSpan.FromMinutes(minutes);
        }

        private void WeatherRefreshTimer_Tick(object? sender, EventArgs e)
        {
            if (_activeTabIndex == 5 || _lastWeatherSnapshot != null)
            {
                _ = RefreshWeatherAsync(force: true);
            }
        }

        private async Task RefreshWeatherAsync(bool force = false)
        {
            if (_isWeatherLoading) return;

            if (!force && _lastWeatherSnapshot != null)
            {
                double ageMinutes = (DateTime.Now - _lastWeatherSnapshot.UpdatedLocal).TotalMinutes;
                if (ageMinutes < Math.Max(5, _settings.WeatherRefreshMinutes))
                {
                    RenderWeatherUI();
                    return;
                }
            }

            _isWeatherLoading = true;
            _lastWeatherError = null;
            UpdateWeatherStatusOverlay("Загрузка прогноза погоды...", showRetry: false);

            try
            {
                double lat = 0;
                double lon = 0;
                string label = "";

                if (!_settings.WeatherAutoLocation &&
                    !string.IsNullOrWhiteSpace(_settings.WeatherCityName) &&
                    (Math.Abs(_settings.WeatherLatitude) > 0.0001 || Math.Abs(_settings.WeatherLongitude) > 0.0001))
                {
                    lat = _settings.WeatherLatitude;
                    lon = _settings.WeatherLongitude;
                    label = _settings.WeatherCityName;
                }
                else
                {
                    if (_cachedIpLocation == null || force)
                    {
                        _cachedIpLocation = await _weatherService.DetectLocationByIpAsync();
                    }

                    if (_cachedIpLocation != null)
                    {
                        lat = _cachedIpLocation.Latitude;
                        lon = _cachedIpLocation.Longitude;
                        label = _cachedIpLocation.Name;
                    }
                    else if (!string.IsNullOrWhiteSpace(_settings.WeatherCityName) &&
                             (Math.Abs(_settings.WeatherLatitude) > 0.0001 || Math.Abs(_settings.WeatherLongitude) > 0.0001))
                    {
                        lat = _settings.WeatherLatitude;
                        lon = _settings.WeatherLongitude;
                        label = _settings.WeatherCityName;
                    }
                }

                if (Math.Abs(lat) < 0.0001 && Math.Abs(lon) < 0.0001)
                {
                    _lastWeatherError = "Не удалось определить город. Выберите его в Настройки → Погода.";
                    RenderWeatherUI();
                    return;
                }

                var snap = await _weatherService.FetchWeatherAsync(lat, lon, label);
                _lastWeatherSnapshot = snap;
                _lastWeatherError = null;
            }
            catch (Exception ex)
            {
                _lastWeatherError = $"Ошибка загрузки погоды: {ex.Message}";
            }
            finally
            {
                _isWeatherLoading = false;
                RenderWeatherUI();
            }
        }

        private void UpdateWeatherStatusOverlay(string message, bool showRetry)
        {
            if (WeatherStatusPanel == null || WeatherStatusText == null || WeatherRetryBtn == null)
                return;

            if (_lastWeatherSnapshot == null || showRetry)
            {
                WeatherStatusPanel.Visibility = Visibility.Visible;
                WeatherStatusText.Text = message;
                WeatherRetryBtn.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
                if (WeatherContentGrid != null)
                {
                    WeatherContentGrid.Visibility = _lastWeatherSnapshot != null && !showRetry ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }

        private void RenderWeatherUI()
        {
            if (WeatherTabView == null || WeatherLocationText == null || WeatherContentGrid == null || WeatherStatusPanel == null)
                return;

            var snap = _lastWeatherSnapshot;
            if (snap == null)
            {
                WeatherContentGrid.Visibility = Visibility.Collapsed;
                WeatherStatusPanel.Visibility = Visibility.Visible;
                if (_isWeatherLoading)
                {
                    WeatherStatusText.Text = "Загрузка прогноза погоды...";
                    WeatherRetryBtn.Visibility = Visibility.Collapsed;
                }
                else
                {
                    WeatherStatusText.Text = _lastWeatherError ?? "Нажмите «Обновить», чтобы загрузить погоду.";
                    WeatherRetryBtn.Visibility = Visibility.Visible;
                }
                return;
            }

            if (!string.IsNullOrEmpty(_lastWeatherError) && !_isWeatherLoading)
            {
                WeatherUpdatedText.Text = "Ошибка обновления · показаны сохранённые данные";
            }
            else
            {
                WeatherUpdatedText.Text = $"Обновлено в {snap.UpdatedLocal:HH:mm}";
            }

            WeatherStatusPanel.Visibility = Visibility.Collapsed;
            WeatherContentGrid.Visibility = Visibility.Visible;

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            string tempUnit = string.IsNullOrWhiteSpace(_settings.WeatherTempUnit) ? "C" : _settings.WeatherTempUnit;
            string windUnit = string.IsNullOrWhiteSpace(_settings.WeatherWindUnit) ? "ms" : _settings.WeatherWindUnit;

            var (desc, icon, iconColor) = WeatherService.DescribeWmoCode(snap.WeatherCode, snap.IsDay);
            Color displayIconColor = theme.IsLight ? DarkenForLightBg(iconColor) : iconColor;

            WeatherLocationText.Text = snap.LocationName;
            WeatherCurrentIcon.Text = icon;
            WeatherCurrentIcon.Foreground = UiBrushes.Get(displayIconColor);
            WeatherCurrentTempText.Text = WeatherService.FormatTemp(snap.TempC, tempUnit);
            WeatherConditionText.Text = desc;
            WeatherFeelsLikeText.Text = $"Ощущается как {WeatherService.FormatTemp(snap.FeelsLikeC, tempUnit)}";

            WeatherWindText.Text = WeatherService.FormatWind(snap.WindSpeedMs, windUnit);
            WeatherHumidityText.Text = $"{snap.Humidity}%";
            WeatherPressureText.Text = $"{Math.Round(snap.PressureMmHg):0} мм";
            WeatherSunText.Text = $"{snap.Sunrise} / {snap.Sunset}";

            // Hourly cards (scrollable, up to 24 upcoming hours)
            if (WeatherHourlyPanel != null)
            {
                WeatherHourlyPanel.Children.Clear();
                var tileBg = UiBrushes.Get(theme.TileBg);
                var tileBorder = UiBrushes.Get(theme.TileBorder);
                var textPrimary = UiBrushes.Get(theme.TextPrimary);
                var textMuted = UiBrushes.Get(theme.TextMuted);
                var accentText = UiBrushes.Get(GetReadableAccent(theme, _userAccentColor));
                var precipBrush = UiBrushes.Get(theme.IsLight ? Color.FromRgb(20, 118, 210) : Color.FromRgb(90, 200, 250));
                var weatherIconFont = new FontFamily("Segoe UI Symbol, Segoe UI");

                int hourlyCount = Math.Min(snap.Hourly.Count, 24);
                for (int i = 0; i < hourlyCount; i++)
                {
                    var h = snap.Hourly[i];
                    var (hDesc, hIcon, hColor) = WeatherService.DescribeWmoCode(h.WeatherCode, h.IsDay);
                    Color hIconCol = theme.IsLight ? DarkenForLightBg(hColor) : hColor;

                    var card = new Border
                    {
                        Width = 78,
                        Background = tileBg,
                        BorderBrush = i == 0 ? UiBrushes.Get(Color.FromArgb(130, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B)) : tileBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(5, 5, 5, 5),
                        Margin = new Thickness(0, 0, i == hourlyCount - 1 ? 0 : 6, 0),
                        ToolTip = hDesc
                    };

                    var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    sp.Children.Add(new TextBlock
                    {
                        Text = i == 0 ? "Сейчас" : h.Time.ToString("HH:mm"),
                        FontSize = 10.5,
                        FontWeight = i == 0 ? FontWeights.Bold : FontWeights.SemiBold,
                        Foreground = i == 0 ? accentText : textMuted,
                        HorizontalAlignment = HorizontalAlignment.Center
                    });

                    var iconRow = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 2, 0, 2)
                    };
                    iconRow.Children.Add(new TextBlock
                    {
                        Text = hIcon,
                        FontFamily = weatherIconFont,
                        FontSize = 14,
                        Foreground = UiBrushes.Get(hIconCol),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    if (h.PrecipProb >= 15)
                    {
                        iconRow.Children.Add(new TextBlock
                        {
                            Text = $"{h.PrecipProb}%",
                            FontSize = 9.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = precipBrush,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(3, 0, 0, 0)
                        });
                    }
                    sp.Children.Add(iconRow);

                    sp.Children.Add(new TextBlock
                    {
                        Text = WeatherService.FormatTemp(h.TempC, tempUnit),
                        FontSize = 12.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = textPrimary,
                        HorizontalAlignment = HorizontalAlignment.Center
                    });
                    card.Child = sp;
                    WeatherHourlyPanel.Children.Add(card);
                }

                WeatherHourlyScrollViewer?.ScrollToHorizontalOffset(0);
                Dispatcher.BeginInvoke(UpdateWeatherHourlyScrollButtons, DispatcherPriority.Loaded);
            }

            // Daily 5-day forecast rows
            if (WeatherDailyPanel != null)
            {
                WeatherDailyPanel.Children.Clear();
                var ru = CultureInfo.GetCultureInfo("ru-RU");
                var rowBg = UiBrushes.Get(theme.TileBg);
                var rowBorder = UiBrushes.Get(theme.TileBorder);
                var textPrimary = UiBrushes.Get(theme.TextPrimary);
                var textMuted = UiBrushes.Get(theme.TextMuted);
                var precipBrush = UiBrushes.Get(theme.IsLight ? Color.FromRgb(20, 118, 210) : Color.FromRgb(90, 200, 250));
                var weatherIconFont = new FontFamily("Segoe UI Symbol, Segoe UI");
                double tempColWidth = string.Equals(tempUnit, "F", StringComparison.OrdinalIgnoreCase) ? 42 : 34;

                for (int i = 0; i < snap.Daily.Count; i++)
                {
                    var d = snap.Daily[i];
                    var (dDesc, dIcon, dColor) = WeatherService.DescribeWmoCode(d.WeatherCode, true);
                    Color dIconCol = theme.IsLight ? DarkenForLightBg(dColor) : dColor;

                    string dayLabel = i == 0
                        ? "Сегодня"
                        : i == 1
                            ? "Завтра"
                            : char.ToUpper(d.Date.ToString("ddd, d MMM", ru)[0]) + d.Date.ToString("ddd, d MMM", ru)[1..];

                    var row = new Border
                    {
                        Background = rowBg,
                        BorderBrush = rowBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(10, 0, 10, 0),
                        Margin = new Thickness(0, 0, 0, i == snap.Daily.Count - 1 ? 0 : 4),
                        VerticalAlignment = VerticalAlignment.Stretch,
                        ToolTip = dDesc
                    };

                    var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var dayTb = new TextBlock
                    {
                        Text = dayLabel,
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = textPrimary,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(dayTb, 0);
                    grid.Children.Add(dayTb);

                    var precTb = new TextBlock
                    {
                        Text = d.PrecipProbMax >= 15 ? $"{d.PrecipProbMax}%" : "",
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = precipBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Margin = new Thickness(0, 0, 6, 0)
                    };
                    Grid.SetColumn(precTb, 1);
                    grid.Children.Add(precTb);

                    var iconTb = new TextBlock
                    {
                        Text = dIcon,
                        FontFamily = weatherIconFont,
                        FontSize = 13.5,
                        Foreground = UiBrushes.Get(dIconCol),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(iconTb, 2);
                    grid.Children.Add(iconTb);

                    var tempStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                    tempStack.Children.Add(new TextBlock
                    {
                        Text = WeatherService.FormatTemp(d.TempMinC, tempUnit),
                        FontSize = 11.5,
                        Foreground = textMuted,
                        Width = tempColWidth,
                        TextAlignment = TextAlignment.Right
                    });
                    tempStack.Children.Add(new TextBlock
                    {
                        Text = "/",
                        FontSize = 10.5,
                        Foreground = textMuted,
                        Margin = new Thickness(2, 0, 2, 0)
                    });
                    tempStack.Children.Add(new TextBlock
                    {
                        Text = WeatherService.FormatTemp(d.TempMaxC, tempUnit),
                        FontSize = 12,
                        FontWeight = FontWeights.Bold,
                        Foreground = textPrimary,
                        Width = tempColWidth,
                        TextAlignment = TextAlignment.Left
                    });
                    Grid.SetColumn(tempStack, 3);
                    grid.Children.Add(tempStack);

                    row.Child = grid;
                    WeatherDailyPanel.Children.Add(row);
                }
            }
        }

        private void WeatherHourlyScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (WeatherHourlyScrollViewer == null) return;
            double target = WeatherHourlyScrollViewer.HorizontalOffset - e.Delta * 0.65;
            target = Math.Max(0, Math.Min(WeatherHourlyScrollViewer.ScrollableWidth, target));
            WeatherHourlyScrollViewer.ScrollToHorizontalOffset(target);
            e.Handled = true;
        }

        private void WeatherHourlyScrollLeft_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (WeatherHourlyScrollViewer == null) return;
            double target = Math.Max(0, WeatherHourlyScrollViewer.HorizontalOffset - 240);
            WeatherHourlyScrollViewer.ScrollToHorizontalOffset(target);
        }

        private void WeatherHourlyScrollRight_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (WeatherHourlyScrollViewer == null) return;
            double target = Math.Min(WeatherHourlyScrollViewer.ScrollableWidth, WeatherHourlyScrollViewer.HorizontalOffset + 240);
            WeatherHourlyScrollViewer.ScrollToHorizontalOffset(target);
        }

        private void WeatherHourlyScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            UpdateWeatherHourlyScrollButtons();
        }

        private void UpdateWeatherHourlyScrollButtons()
        {
            if (WeatherHourlyScrollViewer == null) return;
            double offset = WeatherHourlyScrollViewer.HorizontalOffset;
            double scrollable = WeatherHourlyScrollViewer.ScrollableWidth;
            if (WeatherHourlyLeftBtn != null)
            {
                WeatherHourlyLeftBtn.Opacity = offset > 1 ? 1.0 : 0.35;
            }
            if (WeatherHourlyRightBtn != null)
            {
                WeatherHourlyRightBtn.Opacity = (scrollable > 1 && offset < scrollable - 1) ? 1.0 : 0.35;
            }
        }

        private void WeatherRefresh_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _ = RefreshWeatherAsync(force: true);
        }

        private void WeatherOpenSettings_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            OpenSettingsDialog(SETTINGS_CAT_WEATHER);
        }
    }
}
