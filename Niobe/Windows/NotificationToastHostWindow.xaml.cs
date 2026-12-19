using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Niobe.Helpers;
using Niobe.Native;
using Niobe.Services;
using Niobe.Sync.Protocol;

namespace Niobe.Windows
{
    public partial class NotificationToastHostWindow : Window
    {
        private const int MaxVisibleToasts = 4;
        private static readonly CubicEase SlideEase = CreateFrozenEase();

        private readonly List<ToastEntry> _activeToasts = new();
        private IntPtr _hWnd;
        private int _monitorIndex;
        private ThemePalette _theme = NiobeSettingsService.GetThemeColors("Obsidian", 1.0, 0.35);

        public void SetTheme(ThemePalette theme)
        {
            _theme = theme;
        }

        private Brush GetToastCardBackground()
        {
            if (_theme.IsLiquidGlass)
            {
                var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                g.GradientStops.Add(new GradientStop(_theme.PillBg, 0.0));
                g.GradientStops.Add(new GradientStop(_theme.PillBgSecondary, 1.0));
                g.Freeze();
                return g;
            }
            return UiBrushes.Get(_theme.IsLight ? _theme.PillBg : Color.FromArgb(242, _theme.CardBg.R, _theme.CardBg.G, _theme.CardBg.B));
        }

        public event Action<string, string, string>? ReplyRequested;
        public event Action<string, string>? DismissedByUser;

        private static CubicEase CreateFrozenEase()
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            ease.Freeze();
            return ease;
        }

        public NotificationToastHostWindow()
        {
            InitializeComponent();
            SourceInitialized += (s, e) =>
            {
                _hWnd = new WindowInteropHelper(this).Handle;
                Win32.SetNoActivate(_hWnd);
                PositionTopRight();
            };
            Deactivated += (s, e) =>
            {
                if (_hWnd != IntPtr.Zero)
                {
                    Win32.SetActivatable(_hWnd, false);
                }
            };
            Closed += (s, e) =>
            {
                foreach (var toast in _activeToasts.ToArray())
                {
                    toast.Timer.Stop();
                    toast.CloseFailsafeTimer?.Stop();
                }
                _activeToasts.Clear();
            };
        }

        public void SetMonitorIndex(int monitorIndex)
        {
            _monitorIndex = monitorIndex;
            if (IsVisible)
            {
                PositionTopRight();
            }
        }

        public void ShowNotification(
            NotificationSyncPayload payload,
            string fromDeviceId,
            string fromDeviceName,
            string? localFilePath = null,
            string? iconFilePath = null,
            Action? onCardClick = null)
        {
            if (payload == null) return;

            while (_activeToasts.Count(t => !t.IsClosing) >= MaxVisibleToasts)
            {
                var oldest = _activeToasts.FirstOrDefault(t => !t.IsClosing);
                if (oldest == null) break;
                DismissToast(oldest, notifyRemote: false);
            }

            string? otp = !string.IsNullOrWhiteSpace(payload.OtpCode)
                ? payload.OtpCode.Trim()
                : SyncCryptoHelper.ExtractOtpCode(payload.Title, payload.Body);

            var (normalizedAppName, normalizedAccent, _) = WindowsNotificationService.NormalizeAppInfo(payload.AppPackage, payload.AppName);
            Color accent = ParseAccentColor(!string.IsNullOrWhiteSpace(payload.AccentHex) ? payload.AccentHex : normalizedAccent);
            double durationMs = (!string.IsNullOrEmpty(otp) || !string.IsNullOrEmpty(localFilePath)) ? 8000.0 : 4800.0;

            var slideTransform = new TranslateTransform(64, 0);
            var card = new Border
            {
                Background = GetToastCardBackground(),
                BorderBrush = UiBrushes.Get(_theme.CardBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(18),
                Margin = new Thickness(0, 0, 0, 10),
                ClipToBounds = true,
                Opacity = 0.0,
                RenderTransform = slideTransform,
                SnapsToDevicePixels = true
            };

            var contentRoot = new Grid { Margin = new Thickness(14, 12, 14, 0) };
            contentRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Row 0: App Icon + App Name + Source Device + Close Button
            var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var headerLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            BitmapSource? iconBmp = DecodeBase64Bitmap(payload.AppIconBase64);
            if (iconBmp == null && !string.IsNullOrWhiteSpace(iconFilePath) && File.Exists(iconFilePath))
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 48;
                    bmp.UriSource = new Uri(iconFilePath, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    iconBmp = bmp;
                }
                catch { }
            }
            if (iconBmp != null)
            {
                headerLeft.Children.Add(new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(7),
                    ClipToBounds = true,
                    Margin = new Thickness(0, 0, 9, 0),
                    Child = new Image
                    {
                        Source = iconBmp,
                        Stretch = Stretch.UniformToFill
                    }
                });
            }
            else
            {
                headerLeft.Children.Add(new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(7),
                    Background = UiBrushes.Get(Color.FromArgb(30, accent.R, accent.G, accent.B)),
                    BorderBrush = UiBrushes.Get(Color.FromArgb(68, accent.R, accent.G, accent.B)),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 9, 0),
                    Child = new TextBlock
                    {
                        Text = !string.IsNullOrEmpty(localFilePath) ? "\uE8E5" : "\uEA8F",
                        FontFamily = UiBrushes.FluentIconFont,
                        Foreground = UiBrushes.Get(accent),
                        FontSize = 11.5,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                });
            }

            string appLabel = string.IsNullOrWhiteSpace(normalizedAppName) ? "Уведомление" : normalizedAppName;
            headerLeft.Children.Add(new TextBlock
            {
                Text = appLabel,
                Foreground = UiBrushes.Get(_theme.TextSecondary),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 170,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            if (!string.IsNullOrWhiteSpace(fromDeviceName))
            {
                headerLeft.Children.Add(new TextBlock
                {
                    Text = " \u2022 ",
                    Foreground = UiBrushes.Get(_theme.TextMuted),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center
                });
                headerLeft.Children.Add(new TextBlock
                {
                    Text = fromDeviceName,
                    Foreground = UiBrushes.Get(_theme.TextMuted),
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 105,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            Grid.SetColumn(headerLeft, 0);
            headerGrid.Children.Add(headerLeft);

            var closeBtn = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = UiBrushes.Get(_theme.InnerBg),
                Cursor = Cursors.Hand,
                ToolTip = "Закрыть",
                Child = new TextBlock
                {
                    Text = "\uE711",
                    FontFamily = UiBrushes.FluentIconFont,
                    Foreground = UiBrushes.Get(_theme.TextMuted),
                    FontSize = 9.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(closeBtn, 1);
            headerGrid.Children.Add(closeBtn);
            Grid.SetRow(headerGrid, 0);
            contentRoot.Children.Add(headerGrid);

            // Row 1: Title + Body
            var textStack = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };
            if (!string.IsNullOrWhiteSpace(payload.Title))
            {
                textStack.Children.Add(new TextBlock
                {
                    Text = payload.Title,
                    Foreground = UiBrushes.Get(_theme.TextPrimary),
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 42,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 0, 3)
                });
            }
            if (!string.IsNullOrWhiteSpace(payload.Body))
            {
                textStack.Children.Add(new TextBlock
                {
                    Text = payload.Body,
                    Foreground = UiBrushes.Get(_theme.TextSecondary),
                    FontSize = 12,
                    LineHeight = 17,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 72,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            Grid.SetRow(textStack, 1);
            contentRoot.Children.Add(textStack);

            // Row 2: Action buttons + Inline Reply Box
            var actionsArea = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };
            var buttonsRow = new WrapPanel { Orientation = Orientation.Horizontal };
            bool hasActions = false;

            if (!string.IsNullOrEmpty(otp))
            {
                hasActions = true;
                var otpLabel = new TextBlock
                {
                    Text = $"Копировать {otp}",
                    Foreground = Brushes.White,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var otpBtn = CreateActionPill(accent, otpLabel);
                otpBtn.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    try { Clipboard.SetText(otp); } catch { }
                    otpLabel.Text = "Скопировано ✓";
                };
                buttonsRow.Children.Add(otpBtn);
            }

            if (!string.IsNullOrEmpty(localFilePath) && File.Exists(localFilePath))
            {
                hasActions = true;
                var openBtn = CreateActionPill(Color.FromRgb(48, 209, 88), new TextBlock
                {
                    Text = "Открыть",
                    Foreground = Brushes.White,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
                openBtn.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    try { Process.Start(new ProcessStartInfo(localFilePath) { UseShellExecute = true }); } catch { }
                };
                buttonsRow.Children.Add(openBtn);

                var folderBtn = CreateSecondaryPill("В папке");
                folderBtn.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{localFilePath}\"") { UseShellExecute = true }); } catch { }
                };
                buttonsRow.Children.Add(folderBtn);
            }

            Grid? replyRow = null;
            TextBox? replyBox = null;
            if (payload.CanReply && string.IsNullOrEmpty(localFilePath))
            {
                hasActions = true;
                var replyBtn = CreateSecondaryPill("Ответить");
                buttonsRow.Children.Add(replyBtn);

                replyRow = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 7, 0, 0) };
                replyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                replyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                replyBox = new TextBox
                {
                    Height = 28,
                    Background = UiBrushes.Get(_theme.InnerBg),
                    Foreground = UiBrushes.Get(_theme.TextPrimary),
                    CaretBrush = UiBrushes.Get(_theme.TextPrimary),
                    BorderBrush = UiBrushes.Get(_theme.CardBorder),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 4, 8, 4),
                    FontSize = 11,
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(replyBox, 0);
                replyRow.Children.Add(replyBox);

                var sendBtn = CreateActionPill(accent, new TextBlock
                {
                    Text = "Отправить",
                    Foreground = Brushes.White,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
                sendBtn.Margin = new Thickness(6, 0, 0, 0);
                Grid.SetColumn(sendBtn, 1);
                replyRow.Children.Add(sendBtn);

                replyBtn.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    if (replyRow.Visibility != Visibility.Visible)
                    {
                        replyRow.Visibility = Visibility.Visible;
                        replyBtn.Visibility = Visibility.Collapsed;
                        if (_hWnd != IntPtr.Zero)
                        {
                            Win32.SetActivatable(_hWnd, true);
                        }
                        Activate();
                        replyBox.Focus();
                        PositionTopRight();
                    }
                };

                void SubmitReply()
                {
                    string replyText = replyBox.Text.Trim();
                    if (string.IsNullOrEmpty(replyText)) return;
                    ReplyRequested?.Invoke(fromDeviceId, payload.NotificationId, replyText);
                    if (_hWnd != IntPtr.Zero)
                    {
                        Win32.SetActivatable(_hWnd, false);
                    }
                }

                sendBtn.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    var entry = _activeToasts.FirstOrDefault(t => ReferenceEquals(t.Card, card));
                    SubmitReply();
                    if (entry != null) DismissToast(entry, notifyRemote: false);
                };

                replyBox.KeyDown += (s, e) =>
                {
                    if (e.Key == Key.Enter)
                    {
                        e.Handled = true;
                        var entry = _activeToasts.FirstOrDefault(t => ReferenceEquals(t.Card, card));
                        SubmitReply();
                        if (entry != null) DismissToast(entry, notifyRemote: false);
                    }
                    else if (e.Key == Key.Escape)
                    {
                        e.Handled = true;
                        var entry = _activeToasts.FirstOrDefault(t => ReferenceEquals(t.Card, card));
                        if (entry != null) DismissToast(entry, notifyRemote: false);
                    }
                };
            }

            if (hasActions)
            {
                actionsArea.Children.Add(buttonsRow);
                if (replyRow != null) actionsArea.Children.Add(replyRow);
                Grid.SetRow(actionsArea, 2);
                contentRoot.Children.Add(actionsArea);
            }

            // Row 3: Auto-dismiss countdown strip
            var progressScale = new ScaleTransform(1.0, 1.0);
            var progressTrack = CreateCountdownStrip(accent, progressScale);
            Grid.SetRow(progressTrack, 3);
            contentRoot.Children.Add(progressTrack);

            card.Child = contentRoot;

            if (onCardClick != null)
            {
                card.Cursor = Cursors.Hand;
                card.MouseLeftButtonDown += (s, e) =>
                {
                    if (replyRow != null && replyRow.Visibility == Visibility.Visible) return;
                    e.Handled = true;
                    try { onCardClick(); } catch { }
                    var entry = _activeToasts.FirstOrDefault(t => ReferenceEquals(t.Card, card));
                    if (entry != null) DismissToast(entry, notifyRemote: false);
                };
            }

            EnqueueToastCard(
                card,
                slideTransform,
                progressScale,
                durationMs,
                payload.NotificationId,
                fromDeviceId,
                replyRow,
                closeBtn);
        }

        public void ShowPairingRequest(
            string requestId,
            string deviceName,
            string remoteIp,
            string verificationCode,
            Action<bool> onDecision)
        {
            Color accent = Color.FromRgb(48, 209, 88);
            bool decided = false;
            void Decide(bool approved)
            {
                if (decided) return;
                decided = true;
                try { onDecision(approved); } catch { }
            }

            var slideTransform = new TranslateTransform(64, 0);
            var (card, contentRoot, headerLeft, closeBtn) = CreateCardScaffold(
                accent,
                slideTransform,
                iconGlyph: "\uE8EA",
                headerLabel: "Запрос подключения",
                badgeText: string.IsNullOrWhiteSpace(remoteIp) ? null : remoteIp);

            var infoStack = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            infoStack.Children.Add(new TextBlock
            {
                Text = $"Устройство «{deviceName}» хочет подключиться к этому ПК",
                Foreground = UiBrushes.Get(_theme.TextPrimary),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            string formattedCode = verificationCode.Length == 6
                ? $"{verificationCode[..3]} {verificationCode[3..]}"
                : verificationCode;

            var codeBox = new Border
            {
                Background = UiBrushes.Get(18, 26, 22),
                BorderBrush = UiBrushes.Get(Color.FromArgb(130, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 12, 8),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = formattedCode,
                            Foreground = UiBrushes.Get(126, 224, 152),
                            FontSize = 21,
                            FontWeight = FontWeights.Bold,
                            HorizontalAlignment = HorizontalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = "Сверьте код на телефоне перед подтверждением",
                            Foreground = UiBrushes.Get(172, 182, 196),
                            FontSize = 10,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 2, 0, 0)
                        }
                    }
                }
            };
            infoStack.Children.Add(codeBox);
            Grid.SetRow(infoStack, 1);
            contentRoot.Children.Add(infoStack);

            var buttonsRow = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 9)
            };

            var approveBtn = CreateActionPill(accent, new TextBlock
            {
                Text = "Разрешить",
                Foreground = Brushes.White,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            approveBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                Decide(true);
                var entry = _activeToasts.FirstOrDefault(t => ReferenceEquals(t.Card, card));
                if (entry != null) DismissToast(entry, notifyRemote: false);
            };
            buttonsRow.Children.Add(approveBtn);

            var rejectBtn = CreateSecondaryPill("Отклонить");
            rejectBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                Decide(false);
                var entry = _activeToasts.FirstOrDefault(t => ReferenceEquals(t.Card, card));
                if (entry != null) DismissToast(entry, notifyRemote: false);
            };
            buttonsRow.Children.Add(rejectBtn);

            Grid.SetRow(buttonsRow, 2);
            contentRoot.Children.Add(buttonsRow);

            var progressScale = new ScaleTransform(1.0, 1.0);
            var progressTrack = CreateCountdownStrip(accent, progressScale);
            Grid.SetRow(progressTrack, 3);
            contentRoot.Children.Add(progressTrack);

            EnqueueToastCard(
                card,
                slideTransform,
                progressScale,
                durationMs: 60000.0,
                notificationId: "pair-" + requestId,
                fromDeviceId: string.Empty,
                replyRow: null,
                closeBtn: closeBtn,
                onDismissed: () => Decide(false));
        }

        private (Border Card, Grid ContentRoot, StackPanel HeaderLeft, Border CloseBtn) CreateCardScaffold(
            Color accent,
            TranslateTransform slideTransform,
            string iconGlyph,
            string headerLabel,
            string? badgeText)
        {
            var card = new Border
            {
                Background = GetToastCardBackground(),
                BorderBrush = UiBrushes.Get(_theme.CardBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(18),
                Margin = new Thickness(0, 0, 0, 10),
                ClipToBounds = true,
                Opacity = 0.0,
                RenderTransform = slideTransform,
                SnapsToDevicePixels = true
            };

            var contentRoot = new Grid { Margin = new Thickness(14, 12, 14, 0) };
            contentRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var headerLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            headerLeft.Children.Add(new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(7),
                Background = UiBrushes.Get(Color.FromArgb(30, accent.R, accent.G, accent.B)),
                BorderBrush = UiBrushes.Get(Color.FromArgb(68, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 9, 0),
                Child = new TextBlock
                {
                    Text = iconGlyph,
                    FontFamily = UiBrushes.FluentIconFont,
                    Foreground = UiBrushes.Get(accent),
                    FontSize = 11.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });

            headerLeft.Children.Add(new TextBlock
            {
                Text = headerLabel,
                Foreground = UiBrushes.Get(_theme.TextSecondary),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 170,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            if (!string.IsNullOrWhiteSpace(badgeText))
            {
                headerLeft.Children.Add(new TextBlock
                {
                    Text = " \u2022 ",
                    Foreground = UiBrushes.Get(_theme.TextMuted),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center
                });
                headerLeft.Children.Add(new TextBlock
                {
                    Text = badgeText,
                    Foreground = UiBrushes.Get(_theme.TextMuted),
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 105,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            Grid.SetColumn(headerLeft, 0);
            headerGrid.Children.Add(headerLeft);

            var closeBtn = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = UiBrushes.Get(_theme.InnerBg),
                Cursor = Cursors.Hand,
                ToolTip = "Закрыть",
                Child = new TextBlock
                {
                    Text = "\uE711",
                    FontFamily = UiBrushes.FluentIconFont,
                    Foreground = UiBrushes.Get(_theme.TextMuted),
                    FontSize = 9.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(closeBtn, 1);
            headerGrid.Children.Add(closeBtn);
            Grid.SetRow(headerGrid, 0);
            contentRoot.Children.Add(headerGrid);

            card.Child = contentRoot;
            return (card, contentRoot, headerLeft, closeBtn);
        }

        private Border CreateCountdownStrip(Color accent, ScaleTransform progressScale) =>
            new()
            {
                Height = 2.5,
                Margin = new Thickness(0, 2, 0, 10),
                CornerRadius = new CornerRadius(1.25),
                Background = UiBrushes.Get(_theme.InnerBg),
                Child = new Border
                {
                    Background = UiBrushes.Get(accent),
                    Opacity = 0.9,
                    CornerRadius = new CornerRadius(1.25),
                    RenderTransformOrigin = new Point(0, 0.5),
                    RenderTransform = progressScale
                }
            };

        private void EnqueueToastCard(
            Border card,
            TranslateTransform slideTransform,
            ScaleTransform progressScale,
            double durationMs,
            string notificationId,
            string fromDeviceId,
            Grid? replyRow,
            Border closeBtn,
            Action? onDismissed = null)
        {
            var toastEntry = new ToastEntry
            {
                NotificationId = notificationId,
                FromDeviceId = fromDeviceId,
                Card = card,
                SlideTransform = slideTransform,
                ProgressScale = progressScale,
                ReplyRow = replyRow,
                RemainingMs = durationMs,
                TotalMs = durationMs,
                OnDismissed = onDismissed
            };

            toastEntry.Timer.Interval = TimeSpan.FromMilliseconds(50);
            toastEntry.Timer.Tick += (s, e) =>
            {
                if (toastEntry.IsClosing)
                {
                    toastEntry.Timer.Stop();
                    return;
                }

                // Always verify actual cursor position so a dropped MouseLeave on WS_EX_NOACTIVATE never leaves a toast stuck.
                bool replyOpen = toastEntry.ReplyRow != null && toastEntry.ReplyRow.Visibility == Visibility.Visible;
                bool hovered = IsCursorInsideCard(toastEntry.Card);
                toastEntry.IsHovered = hovered;

                if (hovered || replyOpen)
                {
                    if (toastEntry.IsTimerRunning)
                    {
                        PauseProgressAnimation(toastEntry);
                    }
                    return;
                }

                if (!toastEntry.IsTimerRunning)
                {
                    if (toastEntry.RemainingMs <= 16)
                    {
                        toastEntry.RemainingMs = 0;
                        DismissToast(toastEntry, notifyRemote: false);
                        return;
                    }
                    StartProgressAnimation(toastEntry);
                    return;
                }

                double elapsed = toastEntry.RunStopwatch.Elapsed.TotalMilliseconds;
                if (elapsed >= toastEntry.RemainingMs)
                {
                    toastEntry.RemainingMs = 0;
                    DismissToast(toastEntry, notifyRemote: false);
                }
            };

            card.MouseEnter += (s, e) =>
            {
                if (toastEntry.IsClosing) return;
                toastEntry.IsHovered = true;
                PauseProgressAnimation(toastEntry);
            };
            card.MouseLeave += (s, e) =>
            {
                if (toastEntry.IsClosing) return;
                toastEntry.IsHovered = false;
                bool replyOpen = toastEntry.ReplyRow != null && toastEntry.ReplyRow.Visibility == Visibility.Visible;
                if (!replyOpen)
                {
                    if (toastEntry.RemainingMs <= 16)
                    {
                        DismissToast(toastEntry, notifyRemote: false);
                    }
                    else
                    {
                        StartProgressAnimation(toastEntry);
                    }
                }
            };
            closeBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                DismissToast(toastEntry, notifyRemote: !string.IsNullOrWhiteSpace(fromDeviceId));
            };

            _activeToasts.Add(toastEntry);
            ToastStack.Children.Add(card);

            if (!IsVisible)
            {
                Show();
            }

            UpdateLayout();
            PositionTopRight();

            if (_hWnd != IntPtr.Zero)
            {
                Win32.SetWindowPos(_hWnd, Win32.HWND_TOPMOST, 0, 0, 0, 0,
                    Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
            }

            var inDur = TimeSpan.FromMilliseconds(240);
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, inDur) { EasingFunction = SlideEase });
            slideTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(64.0, 0.0, inDur) { EasingFunction = SlideEase });
            StartProgressAnimation(toastEntry);
            toastEntry.Timer.Start();
        }

        private static bool IsCursorInsideCard(Border card)
        {
            if (!card.IsVisible || card.ActualWidth <= 0 || card.ActualHeight <= 0)
                return false;
            if (!Win32.GetCursorPos(out Win32.POINT pt))
                return false;
            try
            {
                var tl = card.PointToScreen(new Point(0, 0));
                var br = card.PointToScreen(new Point(card.ActualWidth, card.ActualHeight));
                return pt.X >= tl.X && pt.X <= br.X && pt.Y >= tl.Y && pt.Y <= br.Y;
            }
            catch
            {
                return false;
            }
        }

        private void StartProgressAnimation(ToastEntry entry)
        {
            if (entry.IsClosing) return;
            int gen = ++entry.AnimationGeneration;
            if (entry.RemainingMs <= 16)
            {
                entry.RemainingMs = 0;
                entry.IsTimerRunning = false;
                entry.RunStopwatch.Reset();
                entry.ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                entry.ProgressScale.ScaleX = 0.0;
                DismissToast(entry, notifyRemote: false);
                return;
            }

            double fromScale = entry.TotalMs > 0 ? Math.Clamp(entry.RemainingMs / entry.TotalMs, 0.0, 1.0) : 0.0;
            entry.ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            entry.ProgressScale.ScaleX = fromScale;

            var anim = new DoubleAnimation(fromScale, 0.0, TimeSpan.FromMilliseconds(entry.RemainingMs))
            {
                FillBehavior = FillBehavior.HoldEnd
            };
            anim.Completed += (s, e) =>
            {
                if (entry.IsClosing || !entry.IsTimerRunning || entry.AnimationGeneration != gen) return;
                bool replyOpen = entry.ReplyRow != null && entry.ReplyRow.Visibility == Visibility.Visible;
                if (replyOpen || IsCursorInsideCard(entry.Card))
                {
                    entry.RemainingMs = 0;
                    entry.IsTimerRunning = false;
                    entry.RunStopwatch.Reset();
                    entry.ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    entry.ProgressScale.ScaleX = 0.0;
                    return;
                }
                entry.RemainingMs = 0;
                DismissToast(entry, notifyRemote: false);
            };
            entry.RunStopwatch.Restart();
            entry.IsTimerRunning = true;
            entry.ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        }

        private static void PauseProgressAnimation(ToastEntry entry)
        {
            if (!entry.IsTimerRunning) return;
            entry.AnimationGeneration++;
            double elapsed = entry.RunStopwatch.Elapsed.TotalMilliseconds;
            entry.RunStopwatch.Stop();

            double visualScale = Math.Clamp(entry.ProgressScale.ScaleX, 0.0, 1.0);
            double timeScale = entry.TotalMs > 0
                ? Math.Clamp((entry.RemainingMs - Math.Max(0, elapsed)) / entry.TotalMs, 0.0, 1.0)
                : 0.0;
            double currentScale = Math.Min(visualScale, timeScale);
            entry.RemainingMs = currentScale * entry.TotalMs;
            entry.IsTimerRunning = false;

            entry.ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            entry.ProgressScale.ScaleX = currentScale;
        }

        public void DismissById(string notificationId)
        {
            if (string.IsNullOrWhiteSpace(notificationId)) return;
            var match = _activeToasts.FirstOrDefault(t => string.Equals(t.NotificationId, notificationId, StringComparison.Ordinal));
            if (match != null)
            {
                DismissToast(match, notifyRemote: false);
            }
        }

        private void DismissToast(ToastEntry entry, bool notifyRemote)
        {
            if (entry.IsClosing) return;
            entry.IsClosing = true;
            entry.AnimationGeneration++;
            entry.IsTimerRunning = false;
            entry.RunStopwatch.Stop();
            entry.Timer.Stop();
            double frozenScale = entry.RemainingMs <= 0 ? 0.0 : Math.Clamp(entry.ProgressScale.ScaleX, 0.0, 1.0);
            entry.ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            entry.ProgressScale.ScaleX = frozenScale;

            try { entry.OnDismissed?.Invoke(); } catch { }

            if (notifyRemote && !string.IsNullOrWhiteSpace(entry.NotificationId))
            {
                DismissedByUser?.Invoke(entry.FromDeviceId, entry.NotificationId);
            }

            bool cleaned = false;
            void CompleteClose()
            {
                if (cleaned) return;
                cleaned = true;
                entry.CloseFailsafeTimer?.Stop();
                entry.CloseFailsafeTimer = null;

                _activeToasts.Remove(entry);
                ToastStack.Children.Remove(entry.Card);
                if (_activeToasts.Count == 0)
                {
                    if (_hWnd != IntPtr.Zero)
                    {
                        Win32.SetActivatable(_hWnd, false);
                    }
                    if (IsVisible) Hide();
                }
                else
                {
                    UpdateLayout();
                    PositionTopRight();
                }
            }

            var outDur = TimeSpan.FromMilliseconds(110);
            var fade = new DoubleAnimation(entry.Card.Opacity, 0.0, outDur) { EasingFunction = SlideEase };
            var slide = new DoubleAnimation(entry.SlideTransform.X, 40.0, outDur) { EasingFunction = SlideEase };
            fade.Completed += (s, e) => CompleteClose();

            var failsafe = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(170) };
            failsafe.Tick += (s, e) => CompleteClose();
            entry.CloseFailsafeTimer = failsafe;
            failsafe.Start();

            entry.Card.BeginAnimation(OpacityProperty, fade);
            entry.SlideTransform.BeginAnimation(TranslateTransform.XProperty, slide);
        }

        private void PositionTopRight()
        {
            try
            {
                var monitors = Win32.GetMonitors();
                Win32.MonitorDisplayInfo? target = null;
                if (monitors.Count > 0)
                {
                    if (_monitorIndex > 0)
                    {
                        target = monitors.FirstOrDefault(m => m.Index == _monitorIndex);
                    }
                    target ??= monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
                }

                if (target != null)
                {
                    IntPtr hMon = NativeMonitorFromRect(target.Bounds);
                    Win32.MONITORINFO mi = new() { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
                    Win32.RECT work = Win32.GetMonitorInfo(hMon, ref mi) ? mi.rcWork : target.Bounds;

                    var source = PresentationSource.FromVisual(this);
                    var transform = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                    var topRight = transform.Transform(new Point(work.Right, work.Top));

                    Left = Math.Round(topRight.X - Width);
                    Top = Math.Round(topRight.Y + 8.0);
                    return;
                }
            }
            catch { }

            var wa = SystemParameters.WorkArea;
            Left = Math.Round(wa.Right - Width);
            Top = Math.Round(wa.Top + 8.0);
        }

        private static IntPtr NativeMonitorFromRect(Win32.RECT rect)
        {
            var r = rect;
            return MonitorFromRect(ref r, 2);
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect([In] ref Win32.RECT lprc, uint dwFlags);

        private static Border CreateActionPill(Color accent, UIElement child)
        {
            Color bg = Color.FromArgb(46, accent.R, accent.G, accent.B);
            Color border = Color.FromArgb(140, accent.R, accent.G, accent.B);
            return new Border
            {
                Height = 26,
                CornerRadius = new CornerRadius(8),
                Background = UiBrushes.Get(bg),
                BorderBrush = UiBrushes.Get(border),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
                Child = child
            };
        }

        private Border CreateSecondaryPill(string label)
        {
            return new Border
            {
                Height = 26,
                CornerRadius = new CornerRadius(8),
                Background = UiBrushes.Get(_theme.TileBg),
                BorderBrush = UiBrushes.Get(_theme.TileBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = label,
                    Foreground = UiBrushes.Get(_theme.TextPrimary),
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        private static Color ParseAccentColor(string? hex)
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
            return Color.FromRgb(142, 162, 255);
        }

        private static BitmapSource? DecodeBase64Bitmap(string? base64)
        {
            if (string.IsNullOrWhiteSpace(base64)) return null;
            try
            {
                byte[] bytes = Convert.FromBase64String(base64);
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 40;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private sealed class ToastEntry
        {
            public string NotificationId { get; init; } = string.Empty;
            public string FromDeviceId { get; init; } = string.Empty;
            public Border Card { get; init; } = null!;
            public TranslateTransform SlideTransform { get; init; } = null!;
            public ScaleTransform ProgressScale { get; init; } = null!;
            public Grid? ReplyRow { get; init; }
            public DispatcherTimer Timer { get; } = new(DispatcherPriority.Normal);
            public DispatcherTimer? CloseFailsafeTimer { get; set; }
            public Stopwatch RunStopwatch { get; } = new();
            public int AnimationGeneration { get; set; }
            public bool IsTimerRunning { get; set; }
            public double RemainingMs { get; set; }
            public double TotalMs { get; init; }
            public bool IsHovered { get; set; }
            public bool IsClosing { get; set; }
            public Action? OnDismissed { get; init; }
        }
    }
}
