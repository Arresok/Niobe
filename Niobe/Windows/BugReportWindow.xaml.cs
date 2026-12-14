using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Niobe.Helpers;
using Niobe.Services;

namespace Niobe.Windows
{
    public partial class BugReportWindow : Window
    {
        private static readonly string[] Categories =
        {
            "Баг",
            "UI / Анимация",
            "Звук",
            "Синхронизация",
            "Идея"
        };

        private readonly string _diagnosticsSummary;
        private readonly Color _accentColor;
        private readonly int _monitorIndex;
        private string _selectedCategory = Categories[0];
        private string _screenshotBase64 = string.Empty;
        private bool _includeDiagnostics = true;
        private bool _isSending = false;

        public BugReportWindow(string diagnosticsSummary, Color accentColor, int monitorIndex = 0)
        {
            _diagnosticsSummary = diagnosticsSummary;
            _accentColor = accentColor;
            _monitorIndex = monitorIndex;

            InitializeComponent();

            DiagPreviewText.Text = $"Niobe v{UpdateService.GetCurrentVersionString()} · {Environment.OSVersion.VersionString}";
            UpdateDiagnosticsCheckboxVisual();
            RenderCategories();

            Loaded += (_, _) =>
            {
                TitleBox.Focus();
            };
        }

        private void RenderCategories()
        {
            CategoryPanel.Children.Clear();

            var accentBg = UiBrushes.Get(Color.FromArgb(38, _accentColor.R, _accentColor.G, _accentColor.B));
            var accentBorder = UiBrushes.Get(Color.FromArgb(145, _accentColor.R, _accentColor.G, _accentColor.B));

            foreach (string cat in Categories)
            {
                bool selected = string.Equals(cat, _selectedCategory, StringComparison.Ordinal);
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 4.5, 10, 4.5),
                    Margin = new Thickness(0, 0, 6, 6),
                    Cursor = Cursors.Hand
                };

                var label = new TextBlock
                {
                    Text = cat,
                    FontSize = 11,
                    FontWeight = selected ? FontWeights.SemiBold : FontWeights.Medium
                };

                if (selected)
                {
                    pill.Background = accentBg;
                    pill.BorderBrush = accentBorder;
                    label.SetResourceReference(TextBlock.ForegroundProperty, "ThemeAccentText");
                }
                else
                {
                    pill.SetResourceReference(Border.BackgroundProperty, "ThemeInnerBg");
                    pill.SetResourceReference(Border.BorderBrushProperty, "ThemeCardBorder");
                    label.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextSecondary");
                }

                pill.Child = label;
                string captured = cat;
                pill.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    _selectedCategory = captured;
                    RenderCategories();
                };

                CategoryPanel.Children.Add(pill);
            }
        }

        private void UpdateDiagnosticsCheckboxVisual()
        {
            if (_includeDiagnostics)
            {
                DiagCheckBoxVisual.SetResourceReference(Border.BackgroundProperty, "ThemeAccentText");
                DiagCheckGlyph.Visibility = Visibility.Visible;
            }
            else
            {
                DiagCheckBoxVisual.SetResourceReference(Border.BackgroundProperty, "ThemeInputBg");
                DiagCheckGlyph.Visibility = Visibility.Collapsed;
            }
        }

        private BugReportPayload BuildPayload()
        {
            return new BugReportPayload
            {
                Category = _selectedCategory,
                Title = TitleBox.Text.Trim(),
                Description = DescriptionBox.Text.Trim(),
                Contact = ContactBox.Text.Trim(),
                AppVersion = UpdateService.GetCurrentVersionString(),
                OsVersion = Environment.OSVersion.VersionString,
                Diagnostics = _includeDiagnostics ? _diagnosticsSummary : string.Empty,
                ErrorLog = _includeDiagnostics ? BugReportService.ReadRecentErrorLog() : string.Empty,
                ScreenshotBase64 = _screenshotBase64
            };
        }

        private void SetStatus(string text, bool isError = false, bool isSuccess = false)
        {
            StatusText.Text = text;
            StatusText.Visibility = Visibility.Visible;
            if (isError)
            {
                StatusText.Foreground = UiBrushes.Get(255, 102, 102);
            }
            else if (isSuccess)
            {
                StatusText.Foreground = UiBrushes.Get(48, 209, 88);
            }
            else
            {
                StatusText.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextSecondary");
            }
        }

        private void SetAttachedScreenshot(BitmapSource bmp, string sourceLabel)
        {
            try
            {
                _screenshotBase64 = BugReportService.EncodeScreenshotToBase64(bmp);
                ScreenshotStatusText.Text = $"Прикреплено ({sourceLabel}, {bmp.PixelWidth}x{bmp.PixelHeight})";
                ScreenshotStatusText.SetResourceReference(TextBlock.ForegroundProperty, "ThemeAccentText");
                ClearScreenshotBtn.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                SetStatus($"Не удалось обработать скриншот: {ex.Message}", isError: true);
            }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try { DragMove(); } catch { }
            }
        }

        private void CloseBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            Close();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
                return;
            }

            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                try
                {
                    if (Clipboard.ContainsImage())
                    {
                        var img = Clipboard.GetImage();
                        if (img != null)
                        {
                            SetAttachedScreenshot(img, "Ctrl+V");
                            e.Handled = true;
                        }
                    }
                }
                catch { }
            }
        }

        private void TitleBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            TitlePlaceholder.Visibility = string.IsNullOrEmpty(TitleBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void DescriptionBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            DescriptionPlaceholder.Visibility = string.IsNullOrEmpty(DescriptionBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ContactBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ContactPlaceholder.Visibility = string.IsNullOrEmpty(ContactBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void CaptureNiobeScreen_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            Hide();
            try
            {
                await Task.Delay(150);
                var bmp = BugReportService.CaptureMonitorScreenshot(_monitorIndex);
                Show();
                Activate();

                if (bmp != null)
                {
                    SetAttachedScreenshot(bmp, "снимок Niobe");
                    StatusText.Visibility = Visibility.Collapsed;
                }
                else
                {
                    SetStatus("Не удалось сделать снимок экрана.", isError: true);
                }
            }
            catch (Exception ex)
            {
                Show();
                Activate();
                SetStatus($"Ошибка снимка: {ex.Message}", isError: true);
            }
        }

        private void AttachFromClipboard_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            try
            {
                if (!Clipboard.ContainsImage())
                {
                    SetStatus("В буфере обмена нет изображения.", isError: true);
                    return;
                }
                var img = Clipboard.GetImage();
                if (img != null)
                {
                    SetAttachedScreenshot(img, "буфер");
                    StatusText.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                SetStatus($"Ошибка чтения буфера: {ex.Message}", isError: true);
            }
        }

        private void AttachFromFile_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var dlg = new OpenFileDialog
            {
                Title = "Выберите скриншот",
                Filter = "Изображения (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
                Multiselect = false
            };

            if (dlg.ShowDialog(this) != true) return;

            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(dlg.FileName, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                SetAttachedScreenshot(bmp, Path.GetFileName(dlg.FileName));
                StatusText.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                SetStatus($"Не удалось открыть изображение: {ex.Message}", isError: true);
            }
        }

        private void ClearScreenshot_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _screenshotBase64 = string.Empty;
            ScreenshotStatusText.Text = "Скриншот не прикреплён";
            ScreenshotStatusText.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMuted");
            ClearScreenshotBtn.Visibility = Visibility.Collapsed;
        }

        private void DiagToggle_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _includeDiagnostics = !_includeDiagnostics;
            UpdateDiagnosticsCheckboxVisual();
        }

        private void CopyReportBtn_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            try
            {
                string text = BugReportService.FormatPlainTextReport(BuildPayload());
                Clipboard.SetText(text);
                SetStatus("Отчёт скопирован в буфер обмена.", isSuccess: true);
            }
            catch (Exception ex)
            {
                SetStatus($"Не удалось скопировать: {ex.Message}", isError: true);
            }
        }

        private async void SendReportBtn_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_isSending) return;

            string title = TitleBox.Text.Trim();
            string desc = DescriptionBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(desc))
            {
                SetStatus("Заполните заголовок или описание проблемы.", isError: true);
                TitleBox.Focus();
                return;
            }

            _isSending = true;
            SendReportBtn.IsEnabled = false;
            SendReportBtn.Opacity = 0.65;
            SendReportBtnText.Text = "Отправка...";
            SetStatus("Отправляем отчёт...");

            var payload = BuildPayload();
            var result = await BugReportService.SendReportAsync(payload);

            _isSending = false;
            SendReportBtn.IsEnabled = true;
            SendReportBtn.Opacity = 1.0;
            SendReportBtnText.Text = "Отправить";

            if (result.Success)
            {
                SetStatus(result.Message, isSuccess: true);
                await Task.Delay(1300);
                Close();
            }
            else
            {
                SetStatus(result.Message, isError: true);
            }
        }
    }
}
