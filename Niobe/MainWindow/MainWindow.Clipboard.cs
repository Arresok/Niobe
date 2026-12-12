using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Niobe.Helpers;
using Niobe.Native;
using Niobe.Services;
using Niobe.Windows;

namespace Niobe
{
    public partial class MainWindow
    {
        #region Clipboard History, Win+V Hook & RMB Image Preview

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var kb = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);
                if ((kb.flags & Win32.LLKHF_INJECTED) == 0)
                {
                    if (_settings.InterceptWinV && kb.vkCode == Win32.VK_V)
                    {
                        if (wParam == (IntPtr)Win32.WM_KEYUP || wParam == (IntPtr)Win32.WM_SYSKEYUP)
                        {
                            if (_suppressNextVKeyUp)
                            {
                                _suppressNextVKeyUp = false;
                                return (IntPtr)1;
                            }
                        }
                        else if (wParam == (IntPtr)Win32.WM_KEYDOWN || wParam == (IntPtr)Win32.WM_SYSKEYDOWN)
                        {
                            bool winHeld = (Win32.GetAsyncKeyState(Win32.VK_LWIN) & 0x8000) != 0 ||
                                           (Win32.GetAsyncKeyState(Win32.VK_RWIN) & 0x8000) != 0;
                            bool ctrlHeld = (Win32.GetAsyncKeyState(Win32.VK_CONTROL) & 0x8000) != 0;
                            bool altHeld = (Win32.GetAsyncKeyState(Win32.VK_MENU) & 0x8000) != 0;
                            bool shiftHeld = (Win32.GetAsyncKeyState(Win32.VK_SHIFT) & 0x8000) != 0;

                            if (winHeld && !ctrlHeld && !altHeld && !shiftHeld)
                            {
                                Win32.SendWinKeyMask();
                                _suppressNextVKeyUp = true;
                                Dispatcher.BeginInvoke(new Action(ToggleClipboardFromWinV));
                                return (IntPtr)1;
                            }
                        }
                    }
                    else if (kb.vkCode == Win32.VK_S)
                    {
                        if (wParam == (IntPtr)Win32.WM_KEYUP || wParam == (IntPtr)Win32.WM_SYSKEYUP)
                        {
                            if (_suppressNextSKeyUp)
                            {
                                _suppressNextSKeyUp = false;
                                return (IntPtr)1;
                            }
                        }
                        else if (wParam == (IntPtr)Win32.WM_KEYDOWN || wParam == (IntPtr)Win32.WM_SYSKEYDOWN)
                        {
                            bool ctrlHeld = (Win32.GetAsyncKeyState(Win32.VK_CONTROL) & 0x8000) != 0 ||
                                            (Win32.GetAsyncKeyState(Win32.VK_LCONTROL) & 0x8000) != 0 ||
                                            (Win32.GetAsyncKeyState(Win32.VK_RCONTROL) & 0x8000) != 0;
                            bool shiftHeld = (Win32.GetAsyncKeyState(Win32.VK_SHIFT) & 0x8000) != 0 ||
                                             (Win32.GetAsyncKeyState(Win32.VK_LSHIFT) & 0x8000) != 0 ||
                                             (Win32.GetAsyncKeyState(Win32.VK_RSHIFT) & 0x8000) != 0;
                            bool altHeld = (Win32.GetAsyncKeyState(Win32.VK_MENU) & 0x8000) != 0 ||
                                           (Win32.GetAsyncKeyState(Win32.VK_LMENU) & 0x8000) != 0 ||
                                           (Win32.GetAsyncKeyState(Win32.VK_RMENU) & 0x8000) != 0;
                            bool winHeld = (Win32.GetAsyncKeyState(Win32.VK_LWIN) & 0x8000) != 0 ||
                                           (Win32.GetAsyncKeyState(Win32.VK_RWIN) & 0x8000) != 0;

                            bool isCtrlShiftS = ctrlHeld && shiftHeld && !altHeld && !winHeld;
                            bool isWinShiftS = winHeld && shiftHeld && !altHeld &&
                                               !string.Equals(_settings.CaptureProvider, "Windows", StringComparison.OrdinalIgnoreCase);

                            if (isCtrlShiftS || isWinShiftS)
                            {
                                if (winHeld)
                                {
                                    Win32.SendWinKeyMask();
                                }
                                if (!_suppressNextSKeyUp)
                                {
                                    _suppressNextSKeyUp = true;
                                    Dispatcher.BeginInvoke(new Action(TriggerScreenshotFromHotkey));
                                }
                                return (IntPtr)1;
                            }
                        }
                    }
                }
            }

            return Win32.CallNextHookEx(_keyboardHookId, nCode, wParam, lParam);
        }

        private void ToggleClipboardFromWinV()
        {
            if (_isExpanded && _activeTabIndex == 1 &&
                (SourcesMixerOverlay == null || SourcesMixerOverlay.Visibility != Visibility.Visible) &&
                (SettingsOverlay == null || SettingsOverlay.Visibility != Visibility.Visible))
            {
                CollapseNiobe();
                return;
            }

            _collapseDebounceTimer.Stop();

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
            }

            _clipboardDirty = true;
            SwitchTab(1);
            if (!_isExpanded)
            {
                ExpandNiobe();
            }
            _ = _clipboardService.RefreshAsync();
        }

        private void OnClipboardHistoryUpdated()
        {
            if (_isExpanded && _activeTabIndex == 1)
            {
                RenderClipboardHistory();
            }
            else
            {
                _clipboardDirty = true;
            }
        }

        private static Color DarkenForLightBg(Color c)
        {
            double luma = c.R * 0.299 + c.G * 0.587 + c.B * 0.114;
            if (luma > 220.0) return Color.FromRgb(54, 60, 82);
            return Color.FromRgb((byte)Math.Max(0, (int)(c.R * 0.58)), (byte)Math.Max(0, (int)(c.G * 0.58)), (byte)Math.Max(0, (int)(c.B * 0.58)));
        }

        private void RenderClipboardHistory()
        {
            if (ClipboardHistoryListContainer == null) return;
            _clipboardDirty = false;
            ClipboardHistoryListContainer.Children.Clear();

            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            var cardBg = UiBrushes.Get(theme.TileBg);
            var cardBorderNormal = UiBrushes.Get(theme.TileBorder);
            var cardBgHover = UiBrushes.Get(theme.TileHoverBg);
            var cardBorderHover = UiBrushes.Get(theme.PillBorder);

            var entries = _clipboardService.GetEntriesSnapshot();
            if (entries.Count == 0)
            {
                var emptyCard = new Border
                {
                    Background = cardBg,
                    BorderBrush = cardBorderNormal,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 18, 14, 18),
                    Child = new TextBlock
                    {
                        Text = "История буфера пуста — скопируйте текст или изображение",
                        Foreground = UiBrushes.Get(theme.TextMuted),
                        FontSize = 11.5,
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                };
                ClipboardHistoryListContainer.Children.Add(emptyCard);
                return;
            }

            var badgeBg = UiBrushes.Get(theme.InnerBg);
            var badgeBorder = UiBrushes.Get(theme.CardBorder);
            var timeFg = UiBrushes.Get(theme.TextMuted);
            var imgTimeFg = UiBrushes.Get(theme.TextMuted);
            var titleFg = UiBrushes.Get(theme.TextPrimary);
            var imgTitleFg = UiBrushes.Get(theme.TextPrimary);
            Color accentDisplay = theme.IsLight ? DarkenForLightBg(_userAccentColor) : _userAccentColor;
            var pasteBg = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)32 : (byte)46, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B));
            var pasteBorder = UiBrushes.Get(Color.FromArgb(theme.IsLight ? (byte)110 : (byte)125, _userAccentColor.R, _userAccentColor.G, _userAccentColor.B));
            var pasteFg = UiBrushes.Get(accentDisplay);
            var delBg = UiBrushes.Get(theme.InnerBg);
            var delBorder = UiBrushes.Get(theme.CardBorder);
            var delFg = UiBrushes.Get(theme.TextSecondary);

            foreach (var entry in entries)
            {
                var cardBorder = new Border
                {
                    Background = cardBg,
                    BorderBrush = cardBorderNormal,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 6),
                    Cursor = Cursors.Hand
                };

                cardBorder.MouseEnter += (s, e) =>
                {
                    cardBorder.Background = cardBgHover;
                    cardBorder.BorderBrush = cardBorderHover;
                };
                cardBorder.MouseLeave += (s, e) =>
                {
                    cardBorder.Background = cardBg;
                    cardBorder.BorderBrush = cardBorderNormal;
                };

                var cardGrid = new Grid();
                cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var leftRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0)
                };

                string timeLabel = entry.Timestamp.ToLocalTime().ToString("HH:mm");
                bool isLongText = false;
                string textGlyph = "\uE8A5";
                Color textGlyphColor = theme.TextSecondary;

                if (entry.HasImage)
                {
                    // Decode compact 96px thumbnail from disk cache instead of keeping raw buffers in RAM
                    var bmp = ClipboardHistoryService.DecodeBitmapFromFile(entry.ImageCachePath, decodePixelWidth: 96);
                    if (bmp != null)
                    {
                        var rect = new System.Windows.Shapes.Rectangle
                        {
                            RadiusX = 7,
                            RadiusY = 7,
                            Fill = new ImageBrush(bmp)
                            {
                                Stretch = Stretch.UniformToFill,
                                AlignmentX = AlignmentX.Center,
                                AlignmentY = AlignmentY.Center
                            }
                        };
                        RenderOptions.SetBitmapScalingMode(rect, BitmapScalingMode.HighQuality);

                        leftRow.Children.Add(new Border
                        {
                            Width = 32,
                            Height = 32,
                            CornerRadius = new CornerRadius(8),
                            BorderBrush = badgeBorder,
                            BorderThickness = new Thickness(1),
                            SnapsToDevicePixels = true,
                            Margin = new Thickness(0, 0, 10, 0),
                            Child = rect
                        });
                    }
                    else
                    {
                        leftRow.Children.Add(new Border
                        {
                            Width = 32,
                            Height = 32,
                            CornerRadius = new CornerRadius(8),
                            Background = badgeBg,
                            BorderBrush = badgeBorder,
                            BorderThickness = new Thickness(1),
                            Margin = new Thickness(0, 0, 10, 0),
                            Child = new TextBlock
                            {
                                Text = "\uEB9F",
                                FontFamily = UiBrushes.FluentIconFont,
                                Foreground = UiBrushes.Get(255, 159, 10),
                                FontSize = 13,
                                HorizontalAlignment = HorizontalAlignment.Center,
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        });
                    }

                    var imgInfoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    string dimLabel = (entry.ImageWidth > 0 && entry.ImageHeight > 0)
                        ? $"Изображение ({entry.ImageWidth}×{entry.ImageHeight})"
                        : "Изображение";
                    imgInfoStack.Children.Add(new TextBlock
                    {
                        Text = dimLabel,
                        Foreground = imgTitleFg,
                        FontSize = 11.5,
                        FontWeight = FontWeights.Medium
                    });
                    string imgSub = _settings.ClipboardRmbPreview ? $"{timeLabel} · ПКМ — просмотр" : timeLabel;
                    if (!string.IsNullOrWhiteSpace(entry.SourceDeviceName))
                    {
                        imgSub += $" · от {entry.SourceDeviceName}";
                    }
                    imgInfoStack.Children.Add(new TextBlock
                    {
                        Text = imgSub,
                        Foreground = imgTimeFg,
                        FontSize = 9.5
                    });
                    if (_settings.ClipboardRmbPreview)
                    {
                        cardBorder.ToolTip = "ЛКМ: вставить · Зажмите ПКМ: увеличить фото";
                    }
                    leftRow.Children.Add(imgInfoStack);
                }
                else
                {
                    string trimmed = entry.Text.Trim();
                    string glyph = "\uE8A5";
                    Color glyphColor = theme.TextSecondary;
                    bool isUrlEntry = (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                       trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
                                      Uri.TryCreate(trimmed, UriKind.Absolute, out _);
                    if (isUrlEntry)
                    {
                        glyph = "\uE71B";
                        glyphColor = accentDisplay;
                    }
                    else if (trimmed.StartsWith("git ", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.StartsWith("cd ", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.StartsWith("npm ", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.StartsWith("dotnet ", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.Contains(":\\"))
                    {
                        glyph = "\uE943";
                        glyphColor = theme.IsLight ? Color.FromRgb(20, 136, 56) : Color.FromRgb(48, 209, 88);
                    }

                    leftRow.Children.Add(new Border
                    {
                        Width = 32,
                        Height = 32,
                        CornerRadius = new CornerRadius(8),
                        Background = badgeBg,
                        BorderBrush = badgeBorder,
                        BorderThickness = new Thickness(1),
                        Margin = new Thickness(0, 0, 10, 0),
                        Child = new TextBlock
                        {
                            Text = glyph,
                            FontFamily = UiBrushes.FluentIconFont,
                            Foreground = UiBrushes.Get(glyphColor),
                            FontSize = 12.5,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    });

                    string singleLine = entry.Text
                        .Replace("\r\n", " ")
                        .Replace("\n", " ")
                        .Replace("\r", " ")
                        .Trim();
                    if (singleLine.Length > 140)
                    {
                        singleLine = singleLine.Substring(0, 140) + "…";
                    }

                    var textStack = new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        MaxWidth = 435
                    };
                    textStack.Children.Add(new TextBlock
                    {
                        Text = singleLine,
                        Foreground = titleFg,
                        FontSize = 11.5,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });

                    isLongText = IsLongClipboardText(entry.Text);
                    textGlyph = glyph;
                    textGlyphColor = glyphColor;

                    string textSub = (_settings.ClipboardRmbPreview && isLongText) ? $"{timeLabel} · ПКМ — просмотр" : timeLabel;
                    if (!string.IsNullOrWhiteSpace(entry.SourceDeviceName))
                    {
                        textSub += $" · от {entry.SourceDeviceName}";
                    }
                    textStack.Children.Add(new TextBlock
                    {
                        Text = textSub,
                        Foreground = timeFg,
                        FontSize = 9.5
                    });
                    if (_settings.ClipboardRmbPreview && isLongText)
                    {
                        cardBorder.ToolTip = "ЛКМ: вставить · Зажмите ПКМ: открыть текст";
                    }
                    leftRow.Children.Add(textStack);
                }

                Grid.SetColumn(leftRow, 0);
                cardGrid.Children.Add(leftRow);

                var rightActions = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };

                if (!entry.IsImage)
                {
                    string trimmedForUrl = entry.Text.Trim();
                    bool isValidUrl = (trimmedForUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                       trimmedForUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
                                      Uri.TryCreate(trimmedForUrl, UriKind.Absolute, out _);
                    if (isValidUrl && GetCombinedRemoteDevices().Count > 0)
                    {
                        var greenTextBrush = UiBrushes.Get(theme.IsLight ? Color.FromRgb(20, 125, 56) : Color.FromRgb(126, 224, 152));
                        var phoneUrlPill = new Border
                        {
                            Height = 24,
                            Background = UiBrushes.Get(theme.IsLight ? Color.FromRgb(220, 246, 228) : Color.FromArgb(40, 48, 209, 88)),
                            BorderBrush = UiBrushes.Get(theme.IsLight ? Color.FromRgb(130, 205, 152) : Color.FromArgb(105, 48, 209, 88)),
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(8),
                            Padding = new Thickness(8, 0, 8, 0),
                            Margin = new Thickness(0, 0, 6, 0),
                            ToolTip = "Открыть ссылку сразу на телефоне",
                            Child = new StackPanel
                            {
                                Orientation = Orientation.Horizontal,
                                VerticalAlignment = VerticalAlignment.Center,
                                Children =
                                {
                                    new TextBlock
                                    {
                                        Text = "\uE8EA",
                                        FontFamily = UiBrushes.FluentIconFont,
                                        Foreground = greenTextBrush,
                                        FontSize = 10,
                                        Margin = new Thickness(0, 0, 4, 0),
                                        VerticalAlignment = VerticalAlignment.Center
                                    },
                                    new TextBlock
                                    {
                                        Text = "На телефон",
                                        Foreground = greenTextBrush,
                                        FontSize = 10,
                                        FontWeight = FontWeights.SemiBold,
                                        VerticalAlignment = VerticalAlignment.Center
                                    }
                                }
                            }
                        };
                        phoneUrlPill.MouseLeftButtonDown += (ps, pe) =>
                        {
                            pe.Handled = true;
                            _ = SendOpenUrlToPhoneAsync(trimmedForUrl);
                        };
                        rightActions.Children.Add(phoneUrlPill);
                    }
                }

                rightActions.Children.Add(new Border
                {
                    Height = 24,
                    Background = pasteBg,
                    BorderBrush = pasteBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(9, 0, 9, 0),
                    Margin = new Thickness(0, 0, 6, 0),
                    Child = new TextBlock
                    {
                        Text = "Вставить",
                        Foreground = pasteFg,
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                });

                var deletePill = new Border
                {
                    Width = 24,
                    Height = 24,
                    Background = delBg,
                    BorderBrush = delBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    ToolTip = "Удалить из истории",
                    Child = new TextBlock
                    {
                        Text = "\uE711",
                        FontFamily = UiBrushes.FluentIconFont,
                        Foreground = delFg,
                        FontSize = 9.5,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };

                var capturedEntry = entry;
                deletePill.MouseLeftButtonDown += (s, e) =>
                {
                    _clipboardService.DeleteEntry(capturedEntry);
                    e.Handled = true;
                };
                rightActions.Children.Add(deletePill);

                Grid.SetColumn(rightActions, 1);
                cardGrid.Children.Add(rightActions);

                cardBorder.Child = cardGrid;
                cardBorder.MouseLeftButtonDown += async (s, e) =>
                {
                    e.Handled = true;
                    CloseImagePreview();
                    if (!_isPinned)
                    {
                        CollapseNiobe();
                    }
                    await _clipboardService.PasteEntryAsync(capturedEntry);
                };

                if (_settings.ClipboardRmbPreview && capturedEntry.HasImage && !string.IsNullOrEmpty(capturedEntry.ImageCachePath))
                {
                    cardBorder.MouseRightButtonDown += (s, e) =>
                    {
                        OpenImagePreview(cardBorder, capturedEntry.ImageCachePath!, capturedEntry.ImageWidth, capturedEntry.ImageHeight);
                        e.Handled = true;
                    };
                    cardBorder.MouseRightButtonUp += (s, e) =>
                    {
                        CloseImagePreview();
                        e.Handled = true;
                    };
                    cardBorder.LostMouseCapture += (s, e) =>
                    {
                        if (_isImagePreviewOpen && (Win32.GetAsyncKeyState(Win32.VK_RBUTTON) & 0x8000) == 0)
                        {
                            CloseImagePreview();
                        }
                    };
                }
                else if (_settings.ClipboardRmbPreview && !capturedEntry.IsImage && isLongText)
                {
                    string capturedTextGlyph = textGlyph;
                    Color capturedTextGlyphColor = textGlyphColor;

                    cardBorder.MouseRightButtonDown += (s, e) =>
                    {
                        OpenTextPreview(cardBorder, capturedEntry.Text, capturedTextGlyph, capturedTextGlyphColor);
                        e.Handled = true;
                    };
                    cardBorder.MouseRightButtonUp += (s, e) =>
                    {
                        CloseImagePreview();
                        e.Handled = true;
                    };
                    cardBorder.PreviewMouseWheel += (s, e) =>
                    {
                        if (_isImagePreviewOpen)
                        {
                            _imagePreviewWindow?.ScrollTextPreview(e.Delta);
                            e.Handled = true;
                        }
                    };
                    cardBorder.LostMouseCapture += (s, e) =>
                    {
                        if (_isImagePreviewOpen && (Win32.GetAsyncKeyState(Win32.VK_RBUTTON) & 0x8000) == 0)
                        {
                            CloseImagePreview();
                        }
                    };
                }

                ClipboardHistoryListContainer.Children.Add(cardBorder);
            }
        }

        private static bool IsLongClipboardText(string? text) =>
            !string.IsNullOrWhiteSpace(text) &&
            (text.Trim().Length > 60 || text.IndexOf('\n') >= 0 || text.IndexOf('\r') >= 0);

        private void OpenImagePreview(UIElement sourceEl, string imagePath, int width, int height)
        {
            int decodeW = width > 1280 ? 1280 : 0;
            var bmp = ClipboardHistoryService.DecodeBitmapFromFile(imagePath, decodeW);
            if (bmp == null) return;

            _collapseDebounceTimer.Stop();
            _isImagePreviewOpen = true;
            _previewCaptureElement = sourceEl;
            Mouse.Capture(sourceEl, CaptureMode.Element);

            _imagePreviewWindow ??= new ClipboardImagePreviewWindow();
            _imagePreviewWindow.ShowPreview(bmp, width, height);
            _previewReleaseTimer.Start();
        }

        private void OpenTextPreview(UIElement sourceEl, string text, string glyph, Color glyphColor)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            _collapseDebounceTimer.Stop();
            _isImagePreviewOpen = true;
            _previewCaptureElement = sourceEl;
            Mouse.Capture(sourceEl, CaptureMode.Element);

            _imagePreviewWindow ??= new ClipboardImagePreviewWindow();
            _imagePreviewWindow.ShowTextPreview(text, glyph, glyphColor);
            _previewReleaseTimer.Start();
        }

        private void CloseImagePreview()
        {
            if (!_isImagePreviewOpen && _previewCaptureElement == null) return;

            _previewReleaseTimer.Stop();
            _isImagePreviewOpen = false;

            if (_previewCaptureElement != null)
            {
                if (_previewCaptureElement.IsMouseCaptured)
                {
                    Mouse.Capture(null);
                }
                _previewCaptureElement = null;
            }

            _imagePreviewWindow?.HidePreview();
            _imagePreviewWindow?.ClearContent();

            if (!_isPinned && _isExpanded && !PillBorder.IsMouseOver)
            {
                _collapseDebounceTimer.Start();
            }
        }

        private async void ClipboardRefresh_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            await _clipboardService.RefreshAsync();
        }

        private void ClipboardClear_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _clipboardService.ClearAll();
            ShowTemporaryStatus("История буфера очищена", 2.0);
        }

        #endregion
    }
}
