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
            if (nCode >= 0 && _settings.InterceptWinV)
            {
                var kb = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);
                if ((kb.flags & Win32.LLKHF_INJECTED) == 0 && kb.vkCode == Win32.VK_V)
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

        private void RenderClipboardHistory()
        {
            if (ClipboardHistoryListContainer == null) return;
            _clipboardDirty = false;
            ClipboardHistoryListContainer.Children.Clear();

            var cardBg = UiBrushes.Get(22, 22, 26);
            var cardBorderNormal = UiBrushes.Get(38, 38, 46);
            var cardBgHover = UiBrushes.Get(30, 30, 38);
            var cardBorderHover = UiBrushes.Get(54, 54, 68);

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
                        Foreground = UiBrushes.Get(126, 126, 142),
                        FontSize = 11.5,
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                };
                ClipboardHistoryListContainer.Children.Add(emptyCard);
                return;
            }

            var badgeBg = UiBrushes.Get(30, 30, 40);
            var badgeBorder = UiBrushes.Get(46, 46, 62);
            var timeFg = UiBrushes.Get(106, 106, 122);
            var imgTimeFg = UiBrushes.Get(120, 122, 140);
            var titleFg = UiBrushes.Get(224, 224, 230);
            var imgTitleFg = UiBrushes.Get(230, 230, 236);
            var pasteBg = UiBrushes.Get(32, 32, 42);
            var pasteBorder = UiBrushes.Get(48, 48, 62);
            var pasteFg = UiBrushes.Get(142, 162, 255);
            var delBg = UiBrushes.Get(26, 26, 32);
            var delBorder = UiBrushes.Get(40, 40, 48);
            var delFg = UiBrushes.Get(176, 176, 192);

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
                Color textGlyphColor = Color.FromRgb(212, 212, 224);

                if (entry.IsImage && entry.ImageBytes != null)
                {
                    // Decode compact 96px thumbnail instead of full 4K frame in list view
                    var bmp = ClipboardHistoryService.DecodeBitmapFromBytes(entry.ImageBytes, decodePixelWidth: 96);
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
                            BorderBrush = UiBrushes.Get(48, 48, 60),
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
                    Color glyphColor = Color.FromRgb(212, 212, 224);
                    bool isUrlEntry = (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                       trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
                                      Uri.TryCreate(trimmed, UriKind.Absolute, out _);
                    if (isUrlEntry)
                    {
                        glyph = "\uE71B";
                        glyphColor = Color.FromRgb(142, 162, 255);
                    }
                    else if (trimmed.StartsWith("git ", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.StartsWith("cd ", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.StartsWith("npm ", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.StartsWith("dotnet ", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.Contains(":\\"))
                    {
                        glyph = "\uE943";
                        glyphColor = Color.FromRgb(48, 209, 88);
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
                        var phoneUrlPill = new Border
                        {
                            Height = 24,
                            Background = UiBrushes.Get(20, 34, 28),
                            BorderBrush = UiBrushes.Get(42, 74, 58),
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
                                        Foreground = UiBrushes.Get(126, 224, 152),
                                        FontSize = 10,
                                        Margin = new Thickness(0, 0, 4, 0),
                                        VerticalAlignment = VerticalAlignment.Center
                                    },
                                    new TextBlock
                                    {
                                        Text = "На телефон",
                                        Foreground = UiBrushes.Get(126, 224, 152),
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

                if (_settings.ClipboardRmbPreview && capturedEntry.IsImage && capturedEntry.ImageBytes != null)
                {
                    cardBorder.MouseRightButtonDown += (s, e) =>
                    {
                        OpenImagePreview(cardBorder, capturedEntry.ImageBytes, capturedEntry.ImageWidth, capturedEntry.ImageHeight);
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

        private void OpenImagePreview(UIElement sourceEl, byte[] imageBytes, int width, int height)
        {
            var bmp = ClipboardHistoryService.DecodeBitmapFromBytes(imageBytes);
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
