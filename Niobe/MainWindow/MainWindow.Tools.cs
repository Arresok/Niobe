using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Niobe.Helpers;
using Niobe.Services;
using Niobe.Windows;

namespace Niobe
{
    public partial class MainWindow
    {
        private int _toolsMode; // 0 = Translator, 1 = Smart Calculator & Converter
        private string _translateSourceCode = "auto";
        private string _translateTargetCode = "smart";
        private string _lastDetectedLang = string.Empty;
        private string _lastTranslatedText = string.Empty;
        private DispatcherTimer? _translateDebounceTimer;
        private CancellationTokenSource? _translateCts;
        private bool _isSuppressingTranslateEvent;
        private readonly List<(string Expr, string Result, string CopyValue)> _calcHistory = new();
        private SmartCalcResult? _lastCalcResult;
        private bool _toolsInitialized;

        private static readonly string[] CalcExampleChips =
        {
            "150$ в руб",
            "25% от 4800",
            "100 км/ч в м/с",
            "256 ГБ в МБ",
            "25°C в F",
            "255 в hex"
        };

        private void InitializeToolsTab()
        {
            if (_toolsInitialized) return;
            _toolsInitialized = true;

            _translateDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _translateDebounceTimer.Tick += (s, e) =>
            {
                _translateDebounceTimer.Stop();
                _ = ExecuteTranslateAsync();
            };

            UpdateTranslateLanguageLabels();
            UpdateToolsModeUI();
            RenderCalcHistoryAndExamples();
            RenderCalcSecondaryItems(null);
            UpdateFxStatusLabel();
        }

        private void OnToolsTabOpened()
        {
            if (!_toolsInitialized) InitializeToolsTab();
            RefreshToolsTabTheme();
            UpdateToolsModeUI();
            _ = RefreshFxRatesAndUpdateAsync(force: false);

            if (_toolsMode == 1 && !string.IsNullOrWhiteSpace(ToolsCalcInput?.Text))
            {
                EvaluateCalcInputNow();
            }
        }

        private bool IsToolsTextBoxFocused()
        {
            if (!IsActive || _activeTabIndex != 6) return false;
            return (ToolsTranslateInput?.IsKeyboardFocused == true) ||
                   (ToolsCalcInput?.IsKeyboardFocused == true);
        }

        private void RefreshToolsTabTheme()
        {
            if (!_toolsInitialized) return;
            UpdateToolsModeUI();
            RenderCalcHistoryAndExamples();
            RenderCalcSecondaryItems(_lastCalcResult);
        }

        private void UpdateToolsModeUI()
        {
            if (ToolsTranslatePanel == null || ToolsCalcPanel == null) return;
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            bool isTranslate = _toolsMode == 0;

            ToolsTranslatePanel.Visibility = isTranslate ? Visibility.Visible : Visibility.Collapsed;
            ToolsCalcPanel.Visibility = isTranslate ? Visibility.Collapsed : Visibility.Visible;
            ToolsTranslateHeaderActions.Visibility = isTranslate ? Visibility.Visible : Visibility.Collapsed;
            ToolsCalcHeaderActions.Visibility = isTranslate ? Visibility.Collapsed : Visibility.Visible;
            ToolsHeaderIcon.Text = isTranslate ? "\uE8C1" : "\uE8EF";

            var activeBg = UiBrushes.Get(theme.NavActiveBg);
            var activeFg = UiBrushes.Get(theme.TextPrimary);
            var inactiveFg = UiBrushes.Get(theme.TextSecondary);

            ToolsModeTranslateBtn.Background = isTranslate ? activeBg : Brushes.Transparent;
            ToolsModeTranslateLabel.Foreground = isTranslate ? activeFg : inactiveFg;
            ToolsModeCalcBtn.Background = isTranslate ? Brushes.Transparent : activeBg;
            ToolsModeCalcLabel.Foreground = isTranslate ? inactiveFg : activeFg;
        }

        private void ToolsModeTranslate_Click(object sender, MouseButtonEventArgs e)
        {
            _toolsMode = 0;
            UpdateToolsModeUI();
        }

        private void ToolsModeCalc_Click(object sender, MouseButtonEventArgs e)
        {
            _toolsMode = 1;
            UpdateToolsModeUI();
            if (_lastCalcResult == null && !string.IsNullOrWhiteSpace(ToolsCalcInput?.Text))
            {
                EvaluateCalcInputNow();
            }
            _ = RefreshFxRatesAndUpdateAsync(force: false);
        }

        // ==================== TRANSLATOR ====================

        private void UpdateTranslateLanguageLabels()
        {
            if (ToolsSrcLangText != null)
                ToolsSrcLangText.Text = QuickToolsService.GetLanguageName(_translateSourceCode);
            if (ToolsDstLangText != null)
                ToolsDstLangText.Text = QuickToolsService.GetLanguageName(_translateTargetCode);
        }

        private void ToolsSrcLang_Click(object sender, MouseButtonEventArgs e)
        {
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            Color accent = Color.FromRgb(142, 162, 255);
            var menu = CreateThemedContextMenu(theme);
            foreach (var lang in QuickToolsService.SourceLanguages)
            {
                var captured = lang;
                menu.Items.Add(CreateThemedMenuItem(
                    captured.Name,
                    string.Equals(_translateSourceCode, captured.Code, StringComparison.OrdinalIgnoreCase),
                    theme,
                    accent,
                    () =>
                    {
                        _translateSourceCode = captured.Code;
                        UpdateTranslateLanguageLabels();
                        _ = ExecuteTranslateAsync();
                    }));
            }
            menu.PlacementTarget = ToolsSrcLangBtn;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void ToolsDstLang_Click(object sender, MouseButtonEventArgs e)
        {
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);
            Color accent = Color.FromRgb(142, 162, 255);
            var menu = CreateThemedContextMenu(theme);
            foreach (var lang in QuickToolsService.TargetLanguages)
            {
                var captured = lang;
                menu.Items.Add(CreateThemedMenuItem(
                    captured.Name,
                    string.Equals(_translateTargetCode, captured.Code, StringComparison.OrdinalIgnoreCase),
                    theme,
                    accent,
                    () =>
                    {
                        _translateTargetCode = captured.Code;
                        UpdateTranslateLanguageLabels();
                        _ = ExecuteTranslateAsync();
                    }));
            }
            menu.PlacementTarget = ToolsDstLangBtn;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void ToolsSwapLang_Click(object sender, MouseButtonEventArgs e)
        {
            string oldSrc = _translateSourceCode;
            string oldDst = _translateTargetCode;

            string effectiveSrc = oldSrc == "auto"
                ? (!string.IsNullOrWhiteSpace(_lastDetectedLang) ? _lastDetectedLang : "ru")
                : oldSrc;
            string effectiveDst = oldDst == "smart"
                ? QuickToolsService.ResolveTargetLanguage(ToolsTranslateInput.Text ?? "", effectiveSrc, oldDst)
                : oldDst;

            _translateSourceCode = effectiveDst;
            _translateTargetCode = effectiveSrc;
            UpdateTranslateLanguageLabels();

            if (!string.IsNullOrWhiteSpace(_lastTranslatedText))
            {
                _isSuppressingTranslateEvent = true;
                ToolsTranslateInput.Text = _lastTranslatedText;
                ToolsTranslateInput.CaretIndex = ToolsTranslateInput.Text.Length;
                _isSuppressingTranslateEvent = false;
                UpdateTranslateInputChrome();
                _ = ExecuteTranslateAsync();
            }
            else if (!string.IsNullOrWhiteSpace(ToolsTranslateInput.Text))
            {
                _ = ExecuteTranslateAsync();
            }
        }

        private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".tif", ".tiff"
        };

        private static bool HasImageFileDrop(IDataObject data)
        {
            return TryGetFirstImageFileFromDrop(data, out _);
        }

        private static bool TryGetFirstImageFileFromDrop(IDataObject data, out string imagePath)
        {
            imagePath = string.Empty;
            if (!data.GetDataPresent(DataFormats.FileDrop)) return false;
            if (data.GetData(DataFormats.FileDrop) is not string[] paths) return false;
            foreach (var p in paths)
            {
                if (!string.IsNullOrWhiteSpace(p) &&
                    File.Exists(p) &&
                    ImageExtensions.Contains(Path.GetExtension(p)))
                {
                    imagePath = p;
                    return true;
                }
            }
            return false;
        }

        private void HighlightTranslateDropZone(bool active)
        {
            if (ToolsTranslateInputCard == null) return;
            if (active)
            {
                ToolsTranslateInputCard.BorderBrush = UiBrushes.Get(Color.FromRgb(142, 162, 255));
                ToolsTranslateInputCard.BorderThickness = new Thickness(1.6);
            }
            else
            {
                ToolsTranslateInputCard.SetResourceReference(Border.BorderBrushProperty, "ThemeCardBorder");
                ToolsTranslateInputCard.BorderThickness = new Thickness(1);
            }
        }

        private static bool TryGetClipboardBitmap(out BitmapSource? bitmap, out string sourceLabel)
        {
            bitmap = null;
            sourceLabel = "Фото";
            try
            {
                if (Clipboard.ContainsImage())
                {
                    // Prefer lossless PNG stream if present in clipboard
                    try
                    {
                        if (Clipboard.GetData("PNG") is Stream pngStream)
                        {
                            using var ms = new MemoryStream();
                            pngStream.CopyTo(ms);
                            ms.Position = 0;
                            var frame = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                            frame.Freeze();
                            bitmap = frame;
                            sourceLabel = "Фото";
                            return true;
                        }
                    }
                    catch { }

                    var img = Clipboard.GetImage();
                    if (img != null)
                    {
                        img.Freeze();
                        bitmap = img;
                        sourceLabel = "Фото";
                        return true;
                    }
                }

                if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList();
                    foreach (var f in files)
                    {
                        if (!string.IsNullOrWhiteSpace(f) &&
                            File.Exists(f) &&
                            ImageExtensions.Contains(Path.GetExtension(f)))
                        {
                            var bmp = LoadBitmapFromFile(f);
                            if (bmp != null)
                            {
                                bitmap = bmp;
                                sourceLabel = Path.GetFileName(f);
                                return true;
                            }
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private static BitmapSource? LoadBitmapFromFile(string path)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private async Task TranslateImageFileAsync(string path)
        {
            var bmp = LoadBitmapFromFile(path);
            if (bmp == null)
            {
                ToolsTranslateStatusText.Text = "Не удалось открыть изображение";
                return;
            }
            await TranslateBitmapAsync(bmp, Path.GetFileName(path));
        }

        private async Task TranslateBitmapAsync(BitmapSource bitmap, string sourceTag)
        {
            _translateDebounceTimer?.Stop();
            _translateCts?.Cancel();

            ToolsTranslateStatusText.Text = $"Распознавание ({sourceTag})...";
            var ocr = await OcrService.RecognizeBitmapAsync(bitmap, _translateSourceCode);
            if (!ocr.Success || string.IsNullOrWhiteSpace(ocr.Text))
            {
                ToolsTranslateStatusText.Text = ocr.Error ?? "Текст на изображении не найден";
                return;
            }

            _isSuppressingTranslateEvent = true;
            ToolsTranslateInput.Text = ocr.Text.Trim();
            ToolsTranslateInput.CaretIndex = ToolsTranslateInput.Text.Length;
            _isSuppressingTranslateEvent = false;
            UpdateTranslateInputChrome();

            ToolsTranslateStatusText.Text = $"Распознано ({sourceTag}) · перевод...";
            await ExecuteTranslateAsync();
        }

        private void ToolsTranslateScreen_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _ = LaunchNiobeCaptureAsync(CaptureOverlayMode.Ocr, CaptureOcrTarget.Translator);
        }

        private void ToolsTranslatePaste_Click(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    string text = Clipboard.GetText();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        ToolsTranslateInput.Text = text.Trim();
                        ToolsTranslateInput.CaretIndex = ToolsTranslateInput.Text.Length;
                        _translateDebounceTimer?.Stop();
                        _ = ExecuteTranslateAsync();
                        return;
                    }
                }
                if (TryGetClipboardBitmap(out var bmp, out var tag) && bmp != null)
                {
                    _ = TranslateBitmapAsync(bmp, tag);
                    return;
                }
                ToolsTranslateStatusText.Text = "В буфере нет текста или фото";
            }
            catch
            {
                ToolsTranslateStatusText.Text = "Не удалось прочитать буфер";
            }
        }

        private void ToolsTranslateClear_Click(object sender, MouseButtonEventArgs e)
        {
            _translateDebounceTimer?.Stop();
            _translateCts?.Cancel();
            _lastTranslatedText = string.Empty;
            _lastDetectedLang = string.Empty;
            ToolsTranslateInput.Text = string.Empty;
            ToolsTranslateOutput.Text = string.Empty;
            ToolsTranslateOutPlaceholder.Visibility = Visibility.Visible;
            ToolsDetectedLangText.Text = string.Empty;
            ToolsTranslateStatusText.Text = "Без API-ключей";
            UpdateTranslateInputChrome();
        }

        private void ToolsTranslateNow_Click(object sender, MouseButtonEventArgs e)
        {
            _translateDebounceTimer?.Stop();
            _ = ExecuteTranslateAsync();
        }

        private void ToolsTranslateCopy_Click(object sender, MouseButtonEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastTranslatedText)) return;
            try
            {
                Clipboard.SetText(_lastTranslatedText);
                FlashCopyLabel(ToolsTranslateCopyLabel, "Скопировано ✓", "Копировать");
            }
            catch { }
        }

        private void ToolsTranslateInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateTranslateInputChrome();
            if (_isSuppressingTranslateEvent) return;

            _translateDebounceTimer?.Stop();
            if (string.IsNullOrWhiteSpace(ToolsTranslateInput.Text))
            {
                _translateCts?.Cancel();
                _lastTranslatedText = string.Empty;
                _lastDetectedLang = string.Empty;
                ToolsTranslateOutput.Text = string.Empty;
                ToolsTranslateOutPlaceholder.Visibility = Visibility.Visible;
                ToolsDetectedLangText.Text = string.Empty;
                ToolsTranslateStatusText.Text = "Без API-ключей";
                return;
            }
            _translateDebounceTimer?.Start();
        }

        private void ToolsTranslateInput_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                try
                {
                    if (!Clipboard.ContainsText() && TryGetClipboardBitmap(out var bmp, out var tag) && bmp != null)
                    {
                        e.Handled = true;
                        _ = TranslateBitmapAsync(bmp, tag);
                        return;
                    }
                }
                catch { }
            }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                _translateDebounceTimer?.Stop();
                _ = ExecuteTranslateAsync();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Keyboard.ClearFocus();
            }
        }

        private void UpdateTranslateInputChrome()
        {
            string text = ToolsTranslateInput?.Text ?? string.Empty;
            if (ToolsTranslatePlaceholder != null)
                ToolsTranslatePlaceholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (ToolsTranslateCharCount != null)
                ToolsTranslateCharCount.Text = $"{Math.Min(text.Length, 2500)} / 2500";
        }

        private async Task ExecuteTranslateAsync()
        {
            string input = ToolsTranslateInput?.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(input)) return;

            _translateCts?.Cancel();
            var cts = new CancellationTokenSource();
            _translateCts = cts;

            ToolsTranslateStatusText.Text = "Перевод...";
            try
            {
                var res = await QuickToolsService.TranslateAsync(input, _translateSourceCode, _translateTargetCode, cts.Token);
                if (cts.IsCancellationRequested) return;

                if (res.Success)
                {
                    _lastTranslatedText = res.TranslatedText;
                    _lastDetectedLang = res.DetectedSourceCode;
                    ToolsTranslateOutput.Text = res.TranslatedText;
                    ToolsTranslateOutPlaceholder.Visibility = Visibility.Collapsed;

                    string srcShort = QuickToolsService.GetLanguageShort(res.DetectedSourceCode);
                    string dstShort = QuickToolsService.GetLanguageShort(res.EffectiveTargetCode);
                    ToolsDetectedLangText.Text = $"{srcShort} → {dstShort}";
                    ToolsTranslateStatusText.Text = res.Provider;
                }
                else
                {
                    ToolsTranslateStatusText.Text = res.Error ?? "Ошибка перевода";
                }
            }
            catch (OperationCanceledException) { }
            catch
            {
                if (!cts.IsCancellationRequested)
                    ToolsTranslateStatusText.Text = "Ошибка сети";
            }
        }

        // ==================== SMART CALCULATOR & CONVERTER ====================

        private async Task RefreshFxRatesAndUpdateAsync(bool force)
        {
            bool ok = await QuickToolsService.RefreshRatesAsync(force);
            UpdateFxStatusLabel();
            if (ok && _toolsMode == 1 && !string.IsNullOrWhiteSpace(ToolsCalcInput?.Text))
            {
                EvaluateCalcInputNow();
            }
        }

        private void UpdateFxStatusLabel()
        {
            if (ToolsFxStatusText == null) return;
            if (QuickToolsService.RatesUpdatedLocal.HasValue)
            {
                ToolsFxStatusText.Text = $"Курсы: {QuickToolsService.RatesSourceLabel} ({QuickToolsService.RatesUpdatedLocal.Value:HH:mm})";
            }
            else
            {
                ToolsFxStatusText.Text = $"Курсы: {QuickToolsService.RatesSourceLabel}";
            }
        }

        private void ToolsFxRefresh_Click(object sender, MouseButtonEventArgs e)
        {
            ToolsFxStatusText.Text = "Обновление...";
            _ = RefreshFxRatesAndUpdateAsync(force: true);
        }

        private void ToolsCalcClear_Click(object sender, MouseButtonEventArgs e)
        {
            ToolsCalcInput.Text = string.Empty;
            ToolsCalcPlaceholder.Visibility = Visibility.Visible;
            _lastCalcResult = null;
            ToolsCalcResultText.Text = "—";
            ToolsCalcSubtitleText.Text = "Поддерживает формулы, проценты, валюты, единицы, пропорции и HEX/BIN";
            ToolsCalcTagBadge.Visibility = Visibility.Collapsed;
            RenderCalcSecondaryItems(null);
        }

        private void ToolsCalcCopy_Click(object sender, MouseButtonEventArgs e)
        {
            if (_lastCalcResult == null || !_lastCalcResult.HasResult) return;
            try
            {
                Clipboard.SetText(_lastCalcResult.CopyValue);
                FlashCopyLabel(ToolsCalcCopyLabel, "Скопировано ✓", "Копировать");
            }
            catch { }
        }

        private void ToolsCalcInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            ToolsCalcPlaceholder.Visibility = string.IsNullOrEmpty(ToolsCalcInput.Text) ? Visibility.Visible : Visibility.Collapsed;
            EvaluateCalcInputNow();
        }

        private void ToolsCalcInput_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (_lastCalcResult != null && _lastCalcResult.HasResult)
                {
                    string expr = ToolsCalcInput.Text.Trim();
                    _calcHistory.RemoveAll(h => string.Equals(h.Expr, expr, StringComparison.OrdinalIgnoreCase));
                    _calcHistory.Insert(0, (expr, _lastCalcResult.PrimaryResult, _lastCalcResult.CopyValue));
                    if (_calcHistory.Count > 6) _calcHistory.RemoveAt(_calcHistory.Count - 1);
                    RenderCalcHistoryAndExamples();
                    try
                    {
                        Clipboard.SetText(_lastCalcResult.CopyValue);
                        FlashCopyLabel(ToolsCalcCopyLabel, "Скопировано ✓", "Копировать");
                    }
                    catch { }
                }
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Keyboard.ClearFocus();
            }
        }

        private void EvaluateCalcInputNow()
        {
            string raw = ToolsCalcInput?.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(raw))
            {
                _lastCalcResult = null;
                ToolsCalcResultText.Text = "—";
                ToolsCalcSubtitleText.Text = "Поддерживает формулы, проценты, валюты, единицы, пропорции и HEX/BIN";
                ToolsCalcTagBadge.Visibility = Visibility.Collapsed;
                RenderCalcSecondaryItems(null);
                return;
            }

            var res = QuickToolsService.EvaluateSmart(raw);
            _lastCalcResult = res;

            if (res.HasResult)
            {
                ToolsCalcResultText.Text = res.PrimaryResult;
                ToolsCalcSubtitleText.Text = res.Subtitle;
                ToolsCalcTagText.Text = res.CategoryTag;
                ToolsCalcTagBadge.Visibility = Visibility.Visible;
                RenderCalcSecondaryItems(res);
            }
            else
            {
                ToolsCalcResultText.Text = "…";
                ToolsCalcSubtitleText.Text = "Продолжайте ввод (например: 150$ в руб, 25% от 4800, 16:9 для 1440)";
                ToolsCalcTagBadge.Visibility = Visibility.Collapsed;
                RenderCalcSecondaryItems(null);
            }
        }

        private void RenderCalcHistoryAndExamples()
        {
            if (ToolsCalcHistoryPanel == null) return;
            ToolsCalcHistoryPanel.Children.Clear();
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);

            foreach (var item in _calcHistory)
            {
                var captured = item;
                var row = new Border
                {
                    Background = UiBrushes.Get(theme.InnerBg),
                    BorderBrush = UiBrushes.Get(theme.CardBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(9, 6, 9, 6),
                    Margin = new Thickness(0, 0, 0, 5),
                    Cursor = Cursors.Hand,
                    ToolTip = "Клик — подставить выражение"
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                grid.Children.Add(new TextBlock
                {
                    Text = captured.Expr,
                    FontSize = 10.5,
                    Foreground = UiBrushes.Get(theme.TextSecondary),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                });

                var valBlock = new TextBlock
                {
                    Text = captured.Result,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiBrushes.Get(theme.TextPrimary),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(valBlock, 1);
                grid.Children.Add(valBlock);
                row.Child = grid;

                row.MouseLeftButtonDown += (s, e) =>
                {
                    ToolsCalcInput.Text = captured.Expr;
                    ToolsCalcInput.CaretIndex = ToolsCalcInput.Text.Length;
                };
                ToolsCalcHistoryPanel.Children.Add(row);
            }

            // Quick examples as compact wrap chips
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, _calcHistory.Count > 0 ? 3 : 0, 0, 0) };
            foreach (var example in CalcExampleChips)
            {
                var captured = example;
                var chip = new Border
                {
                    Background = UiBrushes.Get(theme.TileBg),
                    BorderBrush = UiBrushes.Get(theme.TileBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(9, 5, 9, 5),
                    Margin = new Thickness(0, 0, 5, 5),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = captured,
                        FontSize = 10.5,
                        Foreground = UiBrushes.Get(theme.TextPrimary)
                    }
                };
                chip.MouseLeftButtonDown += (s, e) =>
                {
                    ToolsCalcInput.Text = captured;
                    ToolsCalcInput.CaretIndex = ToolsCalcInput.Text.Length;
                };
                wrap.Children.Add(chip);
            }
            ToolsCalcHistoryPanel.Children.Add(wrap);
        }

        private void RenderCalcSecondaryItems(SmartCalcResult? result)
        {
            if (ToolsCalcSecondaryPanel == null) return;
            ToolsCalcSecondaryPanel.Children.Clear();
            var theme = NiobeSettingsService.GetThemeColors(_settings.ThemePreset, _settings.PanelOpacity, _settings.BorderBrightness);

            if (result == null || !result.HasResult || result.SecondaryItems.Count == 0)
            {
                ToolsCalcSecondaryPanel.Children.Add(new Border
                {
                    Background = UiBrushes.Get(theme.InnerBg),
                    BorderBrush = UiBrushes.Get(theme.CardBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 8, 10, 8),
                    Child = new TextBlock
                    {
                        Text = "Введите выражение, сумму (150$), единицы (100 км/ч) или пропорцию (16:9 для 1440) — здесь появятся быстрые варианты для копирования.",
                        FontSize = 10.5,
                        Foreground = UiBrushes.Get(theme.TextMuted),
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = 15
                    }
                });
                return;
            }

            foreach (var item in result.SecondaryItems)
            {
                var captured = item;
                var valueText = new TextBlock
                {
                    Text = captured.Value,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiBrushes.Get(theme.TextPrimary),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var row = new Border
                {
                    Background = UiBrushes.Get(theme.InnerBg),
                    BorderBrush = UiBrushes.Get(theme.CardBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 0, 0, 5),
                    Cursor = Cursors.Hand,
                    ToolTip = "Клик — скопировать значение"
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                grid.Children.Add(new TextBlock
                {
                    Text = captured.Label,
                    FontSize = 10.5,
                    Foreground = UiBrushes.Get(theme.TextSecondary),
                    VerticalAlignment = VerticalAlignment.Center
                });
                Grid.SetColumn(valueText, 1);
                grid.Children.Add(valueText);
                row.Child = grid;

                row.MouseLeftButtonDown += (s, e) =>
                {
                    try
                    {
                        Clipboard.SetText(captured.CopyValue);
                        FlashCopyLabel(valueText, "Скопировано ✓", captured.Value);
                    }
                    catch { }
                };
                ToolsCalcSecondaryPanel.Children.Add(row);
            }
        }

        private void FlashCopyLabel(TextBlock label, string tempText, string originalText)
        {
            label.Text = tempText;
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (label.Text == tempText) label.Text = originalText;
            };
            t.Start();
        }
    }
}
