using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Niobe.Helpers;
using Niobe.Services;
using Niobe.Windows;

namespace Niobe
{
    public partial class MainWindow
    {
        private readonly TotpAuthenticatorService _totpService = new();
        private readonly QuickActionsService _quickActionsService = new();
        private DispatcherTimer? _totpUiTimer;
        private DispatcherTimer? _actionsFeedbackTimer;
        private readonly Dictionary<string, (TextBlock CodeText, TotpAccount Account)> _totpCardBindings = new();
        private TotpAddWindow? _totpAddWindow;
        private QuickActionEditorWindow? _quickActionEditorWindow;
        private bool _actionsTabInitialized;
        private long _lastTotpCounter = -1;
        private bool _totpBarAnimRunning;

        private void InitializeActionsTab()
        {
            if (_actionsTabInitialized) return;
            _actionsTabInitialized = true;

            _totpService.Load();
            _quickActionsService.Load();

            _totpUiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _totpUiTimer.Tick += (s, e) => UpdateTotpCodesTick();

            if (TabActionsBtn != null)
                TabActionsBtn.Visibility = _settings.ShowActionsTab ? Visibility.Visible : Visibility.Collapsed;

            RenderActionsTabUI();
        }

        private void OnActionsTabOpened()
        {
            if (!_actionsTabInitialized) InitializeActionsTab();
            RenderActionsTabUI();
            _totpUiTimer?.Start();
        }

        private void StopActionsTabTimer()
        {
            _totpUiTimer?.Stop();
            _totpBarAnimRunning = false;
            _lastTotpCounter = -1;
            ActionsTotpProgressScale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        }

        private void DisposeActionsTab()
        {
            _totpUiTimer?.Stop();
            _actionsFeedbackTimer?.Stop();
            try { _totpAddWindow?.Close(); _totpAddWindow = null; } catch { }
            try { _quickActionEditorWindow?.Close(); _quickActionEditorWindow = null; } catch { }
        }

        private void RenderActionsTabUI()
        {
            if (!_actionsTabInitialized) return;
            RenderTotpCards();
            RenderQuickActionButtons();
            UpdateTotpCodesTick();
        }

        private void RenderTotpCards()
        {
            if (ActionsTotpListPanel == null) return;
            ActionsTotpListPanel.Children.Clear();
            _totpCardBindings.Clear();

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            Color accent = GetReadableAccent(theme, _userAccentColor);
            var accounts = _totpService.Accounts;

            if (accounts.Count == 0)
            {
                ActionsTotpListPanel.Children.Add(new Border
                {
                    Background = UiBrushes.Get(theme.InnerBg),
                    BorderBrush = UiBrushes.Get(theme.CardBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(12, 12, 12, 12),
                    Child = new StackPanel
                    {
                        Children =
                        {
                            new TextBlock
                            {
                                Text = "2FA-коды ещё не добавлены",
                                FontSize = 11.5,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = UiBrushes.Get(theme.TextPrimary),
                                Margin = new Thickness(0, 0, 0, 4)
                            },
                            new TextBlock
                            {
                                Text = "Нажмите «QR с экрана» или «+», чтобы импортировать аккаунты из Google Authenticator (поддерживается массовый экспорт).",
                                FontSize = 10,
                                Foreground = UiBrushes.Get(theme.TextMuted),
                                TextWrapping = TextWrapping.Wrap,
                                LineHeight = 14.5
                            }
                        }
                    }
                });
                return;
            }

            foreach (var acc in accounts)
            {
                var captured = acc;
                var (_, formatted, _, _) = TotpAuthenticatorService.ComputeCode(captured);

                var card = new Border
                {
                    Background = UiBrushes.Get(theme.InnerBg),
                    BorderBrush = UiBrushes.Get(theme.CardBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(11, 8, 11, 8),
                    Margin = new Thickness(0, 0, 0, 6),
                    Cursor = Cursors.Hand,
                    ToolTip = "Клик — копировать код · ПКМ — удалить"
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                left.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(captured.Issuer) ? "2FA" : captured.Issuer,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiBrushes.Get(theme.TextPrimary),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                if (!string.IsNullOrWhiteSpace(captured.AccountName))
                {
                    left.Children.Add(new TextBlock
                    {
                        Text = captured.AccountName,
                        FontSize = 9.5,
                        Foreground = UiBrushes.Get(theme.TextMuted),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }
                grid.Children.Add(left);

                var codeText = new TextBlock
                {
                    Text = formatted,
                    FontSize = 17,
                    FontWeight = FontWeights.Bold,
                    FontFamily = new FontFamily("Consolas, Segoe UI"),
                    Foreground = UiBrushes.Get(accent),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(codeText, 1);
                grid.Children.Add(codeText);

                card.Child = grid;
                _totpCardBindings[captured.Id] = (codeText, captured);

                card.MouseLeftButtonDown += (s, e) =>
                {
                    if (e.ButtonState != MouseButtonState.Pressed) return;
                    e.Handled = true;
                    var (rawCode, _, _, _) = TotpAuthenticatorService.ComputeCode(captured);
                    try { Clipboard.SetText(rawCode); } catch { }
                    ShowActionsFeedback($"Код {captured.Issuer} скопирован ✓");
                    string orig = codeText.Text;
                    codeText.Text = "✓";
                    var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                    t.Tick += (ts, te) =>
                    {
                        t.Stop();
                        var (_, fresh, _, _) = TotpAuthenticatorService.ComputeCode(captured);
                        if (_totpCardBindings.ContainsKey(captured.Id))
                            codeText.Text = fresh;
                    };
                    t.Start();
                };

                card.MouseRightButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    var menu = CreateThemedContextMenu(theme);
                    menu.Items.Add(CreateThemedMenuItem("Копировать код", false, theme, accent, () =>
                    {
                        var (rawCode, _, _, _) = TotpAuthenticatorService.ComputeCode(captured);
                        try { Clipboard.SetText(rawCode); } catch { }
                        ShowActionsFeedback($"Код {captured.Issuer} скопирован ✓");
                    }));
                    menu.Items.Add(CreateThemedMenuItem("Удалить аккаунт", false, theme, Color.FromRgb(255, 69, 58), () =>
                    {
                        _totpService.RemoveAccount(captured.Id);
                        RenderTotpCards();
                        ShowActionsFeedback($"Удалён: {captured.Issuer}");
                    }));
                    menu.PlacementTarget = card;
                    menu.IsOpen = true;
                };

                ActionsTotpListPanel.Children.Add(card);
            }
        }

        private void StartSmoothTotpProgressAnimation(DateTime utcNow)
        {
            if (ActionsTotpProgressScale == null) return;
            long unixMs = new DateTimeOffset(utcNow).ToUnixTimeMilliseconds();
            const long periodMs = 30_000L;
            double remainingMs = periodMs - (unixMs % periodMs);
            if (remainingMs < 50) remainingMs = periodMs;
            double fromScale = Math.Clamp(remainingMs / periodMs, 0.0, 1.0);

            ActionsTotpProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            ActionsTotpProgressScale.ScaleX = fromScale;

            var anim = new DoubleAnimation(fromScale, 0.0, TimeSpan.FromMilliseconds(remainingMs))
            {
                FillBehavior = FillBehavior.HoldEnd
            };
            ActionsTotpProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            _totpBarAnimRunning = true;
        }

        private void UpdateTotpCodesTick()
        {
            if (ActionsTotpSecondsText == null || ActionsTotpProgressScale == null) return;

            var now = DateTime.UtcNow;
            long unixMs = new DateTimeOffset(now).ToUnixTimeMilliseconds();
            const long periodMs = 30_000L;
            long counter = unixMs / periodMs;
            int remaining = Math.Clamp((int)Math.Ceiling((periodMs - (unixMs % periodMs)) / 1000.0), 1, 30);

            ActionsTotpSecondsText.Text = $"{remaining}с";

            if (_isExpanded && _activeTabIndex == 7 && (!_totpBarAnimRunning || counter != _lastTotpCounter))
            {
                _lastTotpCounter = counter;
                StartSmoothTotpProgressAnimation(now);
            }

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            Color accent = GetReadableAccent(theme, _userAccentColor);
            Color warnCol = remaining <= 5 ? Color.FromRgb(255, 69, 58) : accent;
            ActionsTotpProgressFill.Background = UiBrushes.Get(warnCol);
            ActionsTotpSecondsText.Foreground = UiBrushes.Get(remaining <= 5 ? warnCol : theme.TextMuted);

            foreach (var kv in _totpCardBindings.Values)
            {
                if (kv.CodeText.Text == "✓") continue;
                var (_, formatted, _, _) = TotpAuthenticatorService.ComputeCode(kv.Account, now);
                if (kv.CodeText.Text != formatted)
                    kv.CodeText.Text = formatted;
                kv.CodeText.Foreground = UiBrushes.Get(remaining <= 5 ? Color.FromRgb(255, 112, 102) : accent);
            }
        }

        private void RenderQuickActionButtons()
        {
            if (ActionsButtonsGrid == null) return;
            ActionsButtonsGrid.Children.Clear();

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            Color accent = GetReadableAccent(theme, _userAccentColor);
            var items = _quickActionsService.Items;

            if (items.Count == 0)
            {
                ActionsEmptyButtonsHint.Visibility = Visibility.Visible;
                return;
            }
            ActionsEmptyButtonsHint.Visibility = Visibility.Collapsed;

            string? currentAudioId = null;
            if (items.Any(i => i.Kind == QuickActionKind.AudioOutputToggle))
            {
                try
                {
                    currentAudioId = _audioService.GetOutputDevices().FirstOrDefault(d => d.IsDefault)?.Id;
                }
                catch { }
            }

            foreach (var item in items)
            {
                var captured = item;
                Color itemCol = ParseHexOrDefault(captured.AccentHex, accent);
                bool isActive = false;
                string subText = GetQuickActionSubtitle(captured, currentAudioId, out isActive);

                var card = new Border
                {
                    Background = isActive
                        ? UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)36 : (byte)42, itemCol.R, itemCol.G, itemCol.B))
                        : UiBrushes.Get(theme.InnerBg),
                    BorderBrush = isActive
                        ? UiBrushes.Get(itemCol)
                        : UiBrushes.Get(theme.CardBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(10, 9, 10, 9),
                    Margin = new Thickness(0, 0, 6, 6),
                    Cursor = Cursors.Hand,
                    ToolTip = "Клик — выполнить · ПКМ — изменить / удалить"
                };

                var stack = new StackPanel();
                var topRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var iconBadge = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(7),
                    Background = UiBrushes.Get(Color.FromArgb(34, itemCol.R, itemCol.G, itemCol.B)),
                    BorderBrush = UiBrushes.Get(Color.FromArgb(80, itemCol.R, itemCol.G, itemCol.B)),
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(captured.IconGlyph) ? QuickActionsService.GetDefaultGlyph(captured.Kind) : captured.IconGlyph,
                        FontFamily = UiBrushes.FluentIconFont,
                        FontSize = 11.5,
                        Foreground = UiBrushes.Get(itemCol),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                topRow.Children.Add(iconBadge);

                if (isActive)
                {
                    var activeDot = new Border
                    {
                        Width = 7,
                        Height = 7,
                        CornerRadius = new CornerRadius(3.5),
                        Background = UiBrushes.Get(itemCol),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(activeDot, 1);
                    topRow.Children.Add(activeDot);
                }

                stack.Children.Add(topRow);
                stack.Children.Add(new TextBlock
                {
                    Text = captured.Name,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiBrushes.Get(theme.TextPrimary),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                stack.Children.Add(new TextBlock
                {
                    Text = subText,
                    FontSize = 9.5,
                    Foreground = UiBrushes.Get(isActive ? itemCol : theme.TextMuted),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 1, 0, 0)
                });
                card.Child = stack;

                card.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    ExecuteQuickAction(captured);
                };

                card.MouseRightButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    var menu = CreateThemedContextMenu(theme);
                    menu.Items.Add(CreateThemedMenuItem("Изменить", false, theme, accent, () => OpenQuickActionEditor(captured)));
                    menu.Items.Add(CreateThemedMenuItem("Удалить", false, theme, Color.FromRgb(255, 69, 58), () =>
                    {
                        _quickActionsService.Remove(captured.Id);
                        RenderQuickActionButtons();
                        ShowActionsFeedback($"Удалена: {captured.Name}");
                    }));
                    menu.PlacementTarget = card;
                    menu.IsOpen = true;
                };

                ActionsButtonsGrid.Children.Add(card);
            }
        }

        private static string GetQuickActionSubtitle(QuickActionItem item, string? currentAudioId, out bool isActive)
        {
            isActive = false;
            switch (item.Kind)
            {
                case QuickActionKind.DisplayResolution:
                    isActive = QuickActionsService.IsResolutionActive(item);
                    string hz = item.TargetHz > 0 ? $" @{item.TargetHz}Гц" : "";
                    return isActive
                        ? $"Активно · нажми для возврата"
                        : $"{item.TargetWidth}×{item.TargetHeight}{hz}";
                case QuickActionKind.AudioOutputToggle:
                    bool isA = !string.IsNullOrEmpty(currentAudioId) && currentAudioId == item.AudioDeviceIdA;
                    isActive = isA;
                    return isA
                        ? $"→ {item.AudioDeviceNameB}"
                        : $"→ {item.AudioDeviceNameA}";
                case QuickActionKind.LaunchOrScript:
                    return item.IsShellCommand ? "Скрипт / CMD" : "Запуск";
                case QuickActionKind.OpenUrl:
                    return item.Url;
                case QuickActionKind.CopySnippet:
                    return "Копировать текст";
                default:
                    return string.Empty;
            }
        }

        private void ExecuteQuickAction(QuickActionItem item)
        {
            switch (item.Kind)
            {
                case QuickActionKind.DisplayResolution:
                    var res = _quickActionsService.ToggleResolution(item);
                    ShowActionsFeedback(res.Message);
                    RenderQuickActionButtons();
                    break;

                case QuickActionKind.LaunchOrScript:
                    var launchRes = QuickActionsService.ExecuteLaunchOrScript(item);
                    ShowActionsFeedback(launchRes.Message);
                    break;

                case QuickActionKind.AudioOutputToggle:
                    try
                    {
                        var current = _audioService.GetOutputDevices().FirstOrDefault(d => d.IsDefault)?.Id;
                        bool switchToB = current == item.AudioDeviceIdA;
                        string targetId = switchToB ? item.AudioDeviceIdB : item.AudioDeviceIdA;
                        string targetName = switchToB ? item.AudioDeviceNameB : item.AudioDeviceNameA;
                        bool ok = _audioService.SetDefaultOutputDevice(targetId);
                        ShowActionsFeedback(ok ? $"Звук: {targetName}" : "Не удалось переключить аудио");
                        RenderQuickActionButtons();
                    }
                    catch
                    {
                        ShowActionsFeedback("Ошибка переключения аудио");
                    }
                    break;

                case QuickActionKind.OpenUrl:
                    var urlRes = QuickActionsService.ExecuteOpenUrl(item);
                    ShowActionsFeedback(urlRes.Message);
                    break;

                case QuickActionKind.CopySnippet:
                    try
                    {
                        Clipboard.SetText(item.SnippetText ?? string.Empty);
                        ShowActionsFeedback($"Скопировано: {item.Name} ✓");
                    }
                    catch
                    {
                        ShowActionsFeedback("Не удалось скопировать");
                    }
                    break;
            }
        }

        private void ActionsTotpAdd_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_totpAddWindow != null && _totpAddWindow.IsVisible)
            {
                _totpAddWindow.Activate();
                return;
            }
            var win = new TotpAddWindow();
            _totpAddWindow = win;
            win.Closed += (s, ev) =>
            {
                _totpAddWindow = null;
                if (win.RequestScreenScan)
                {
                    _ = LaunchNiobeCaptureAsync(CaptureOverlayMode.Ocr, CaptureOcrTarget.TotpQr);
                    return;
                }
                if (win.ImportedAccounts.Count > 0)
                {
                    int added = _totpService.AddAccounts(win.ImportedAccounts);
                    RenderTotpCards();
                    UpdateTotpCodesTick();
                    ShowActionsFeedback(added > 0 ? $"Добавлено аккаунтов: {added}" : "Аккаунт уже существует");
                }
            };
            win.Show();
            win.Activate();
        }

        private void ActionsTotpScanScreen_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _ = LaunchNiobeCaptureAsync(CaptureOverlayMode.Ocr, CaptureOcrTarget.TotpQr);
        }

        private void ImportTotpFromBitmap(BitmapSource bmp)
        {
            string? decoded = TotpAuthenticatorService.DecodeQrFromBitmap(bmp);
            if (string.IsNullOrWhiteSpace(decoded))
            {
                ShowActionsFeedback("QR-код на экране не распознан");
                return;
            }
            var parsed = TotpAuthenticatorService.ParseUriOrSecret(decoded);
            if (parsed.Count == 0)
            {
                ShowActionsFeedback("В QR-коде нет данных 2FA");
                return;
            }
            int added = _totpService.AddAccounts(parsed);
            RenderTotpCards();
            UpdateTotpCodesTick();
            ShowActionsFeedback(added > 0 ? $"Импортировано аккаунтов: {added} ✓" : "Все аккаунты уже добавлены");
        }

        private void ActionsButtonAdd_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            OpenQuickActionEditor(null);
        }

        private void OpenQuickActionEditor(QuickActionItem? existing)
        {
            if (_quickActionEditorWindow != null && _quickActionEditorWindow.IsVisible)
            {
                _quickActionEditorWindow.Activate();
                return;
            }
            var win = new QuickActionEditorWindow(existing, _audioService);
            _quickActionEditorWindow = win;
            win.Closed += (s, ev) =>
            {
                _quickActionEditorWindow = null;
                if (win.SavedItem != null)
                {
                    _quickActionsService.Upsert(win.SavedItem);
                    RenderQuickActionButtons();
                    ShowActionsFeedback(existing != null ? $"Сохранено: {win.SavedItem.Name}" : $"Добавлено: {win.SavedItem.Name}");
                }
            };
            win.Show();
            win.Activate();
        }

        private void ShowActionsFeedback(string message)
        {
            if (ActionsFeedbackText == null) return;
            ActionsFeedbackText.Text = message;
            if (_actionsFeedbackTimer == null)
            {
                _actionsFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
                _actionsFeedbackTimer.Tick += (s, e) =>
                {
                    _actionsFeedbackTimer.Stop();
                    if (ActionsFeedbackText != null)
                        ActionsFeedbackText.Text = string.Empty;
                };
            }
            _actionsFeedbackTimer.Stop();
            _actionsFeedbackTimer.Start();
        }

        private static Color ParseHexOrDefault(string? hex, Color fallback)
        {
            if (!string.IsNullOrWhiteSpace(hex))
            {
                try
                {
                    var obj = ColorConverter.ConvertFromString(hex.Trim());
                    if (obj is Color c) return c;
                }
                catch { }
            }
            return fallback;
        }
    }
}
