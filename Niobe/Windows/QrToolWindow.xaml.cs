using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Niobe.Helpers;
using QRCoder;
using ZXing;
using ZXing.Windows.Compatibility;
using Brushes = System.Windows.Media.Brushes;

namespace Niobe.Windows
{
    public partial class QrToolWindow : Window
    {
        private byte[]? _currentQrBytes;
        private readonly System.Windows.Threading.DispatcherTimer _genDebounceTimer;

        public QrToolWindow()
        {
            InitializeComponent();

            _genDebounceTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(200)
            };
            _genDebounceTimer.Tick += (s, e) =>
            {
                _genDebounceTimer.Stop();
                GenerateCurrentQr();
            };

            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) Close();
            };

            Closed += (s, e) => _genDebounceTimer.Stop();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    string clip = Clipboard.GetText().Trim();
                    if (!string.IsNullOrEmpty(clip) && clip.Length < 1000)
                    {
                        QrInputTextBox.Text = clip;
                    }
                }
            }
            catch { }

            GenerateCurrentQr();
        }

        private void Header_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        #region Tab Navigation

        private void TabGenerator_Click(object sender, RoutedEventArgs e)
        {
            GeneratorPanel.Visibility = Visibility.Visible;
            ScannerPanel.Visibility = Visibility.Collapsed;

            TabGeneratorBtn.Background = UiBrushes.Get(37, 37, 48);
            TabGeneratorBtn.Foreground = Brushes.White;

            TabScannerBtn.Background = Brushes.Transparent;
            TabScannerBtn.Foreground = UiBrushes.Get(138, 138, 150);
        }

        private void TabScanner_Click(object sender, RoutedEventArgs e)
        {
            GeneratorPanel.Visibility = Visibility.Collapsed;
            ScannerPanel.Visibility = Visibility.Visible;

            TabScannerBtn.Background = UiBrushes.Get(37, 37, 48);
            TabScannerBtn.Foreground = Brushes.White;

            TabGeneratorBtn.Background = Brushes.Transparent;
            TabGeneratorBtn.Foreground = UiBrushes.Get(138, 138, 150);
        }

        #endregion

        #region Generator

        private void QrInputTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _genDebounceTimer.Stop();
            _genDebounceTimer.Start();
        }

        private void PasteClipboard_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    QrInputTextBox.Text = Clipboard.GetText().Trim();
                    QrStatusText.Text = "Текст вставлен из буфера";
                }
            }
            catch { }
        }

        private void GenerateCurrentQr()
        {
            string payload = QrInputTextBox.Text.Trim();
            if (string.IsNullOrEmpty(payload))
            {
                _currentQrBytes = null;
                QrPreviewImage.Source = null;
                QrStatusText.Text = "Введите текст или ссылку для генерации QR-кода";
                return;
            }

            try
            {
                using var qrGenerator = new QRCodeGenerator();
                using var qrCodeData = qrGenerator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
                var pngByteCode = new PngByteQRCode(qrCodeData);
                _currentQrBytes = pngByteCode.GetGraphic(20);

                var bitmapImage = new BitmapImage();
                using (var ms = new MemoryStream(_currentQrBytes))
                {
                    bitmapImage.BeginInit();
                    bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                    bitmapImage.StreamSource = ms;
                    bitmapImage.EndInit();
                    bitmapImage.Freeze();
                }

                QrPreviewImage.Source = bitmapImage;
                QrStatusText.Text = $"QR-код сгенерирован ({payload.Length} символов)";
            }
            catch (Exception ex)
            {
                QrStatusText.Text = $"Ошибка генерации: {ex.Message}";
            }
        }

        private void CopyQrImage_Click(object sender, RoutedEventArgs e)
        {
            if (QrPreviewImage.Source is BitmapSource bmpSource)
            {
                try
                {
                    Clipboard.SetImage(bmpSource);
                    QrStatusText.Text = "QR-код скопирован в буфер как изображение!";
                }
                catch
                {
                    QrStatusText.Text = "Не удалось скопировать QR-код";
                }
            }
        }

        private void SaveQrImage_Click(object sender, RoutedEventArgs e)
        {
            if (_currentQrBytes == null || _currentQrBytes.Length == 0) return;

            try
            {
                string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                string folder = Path.Combine(pictures, "QR_Codes");
                if (!Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                }

                string fileName = $"QR_{DateTime.Now:yyyy-MM-dd_HHmmss}.png";
                string fullPath = Path.Combine(folder, fileName);
                File.WriteAllBytes(fullPath, _currentQrBytes);

                QrStatusText.Text = $"Сохранено: {fileName}";
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                QrStatusText.Text = $"Ошибка сохранения: {ex.Message}";
            }
        }

        #endregion

        #region Scanner

        private async void ScanFromScreen_Click(object sender, RoutedEventArgs e)
        {
            QrStatusText.Text = "Сканирование экрана...";
            ScanStatusLabel.Text = "Сканирование всех мониторов...";
            ScanStatusDot.Background = UiBrushes.Get(255, 179, 64);

            var mainOwner = Owner as MainWindow;
            mainOwner?.BeginHideForScreenCapture();
            Hide();
            await Task.Delay(180);

            string? decoded = null;
            try
            {
                int virtLeft = (int)SystemParameters.VirtualScreenLeft;
                int virtTop = (int)SystemParameters.VirtualScreenTop;
                int virtWidth = (int)SystemParameters.VirtualScreenWidth;
                int virtHeight = (int)SystemParameters.VirtualScreenHeight;

                using var screenBmp = new Bitmap(virtWidth, virtHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(screenBmp))
                {
                    g.CopyFromScreen(virtLeft, virtTop, 0, 0, new System.Drawing.Size(virtWidth, virtHeight), CopyPixelOperation.SourceCopy);
                }

                decoded = DecodeBitmap(screenBmp);
            }
            catch (Exception ex)
            {
                QrStatusText.Text = $"Ошибка снимка экрана: {ex.Message}";
            }
            finally
            {
                mainOwner?.EndHideForScreenCapture(collapseIfUnpinned: false);
                Show();
                Activate();
            }

            HandleDecodedResult(decoded, "с экрана");
        }

        private void ScanFromClipboard_Click(object sender, RoutedEventArgs e)
        {
            QrStatusText.Text = "Чтение из буфера обмена...";

            try
            {
                if (Clipboard.ContainsImage())
                {
                    var bmpSource = Clipboard.GetImage();
                    if (bmpSource != null)
                    {
                        using var ms = new MemoryStream();
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bmpSource));
                        encoder.Save(ms);
                        ms.Position = 0;

                        using var bmp = new Bitmap(ms);
                        string? decoded = DecodeBitmap(bmp);
                        HandleDecodedResult(decoded, "из буфера");
                        return;
                    }
                }

                var red = UiBrushes.Get(255, 69, 58);
                ScanStatusDot.Background = red;
                ScanStatusLabel.Text = "В буфере нет изображения";
                ScanStatusLabel.Foreground = red;
                QrStatusText.Text = "Скопируйте изображение QR-кода и повторите попытку";
            }
            catch (Exception ex)
            {
                QrStatusText.Text = $"Ошибка чтения буфера: {ex.Message}";
            }
        }

        private static string? DecodeBitmap(Bitmap bmp)
        {
            try
            {
                var reader = new BarcodeReader
                {
                    AutoRotate = true,
                    Options = new ZXing.Common.DecodingOptions
                    {
                        TryHarder = true,
                        PossibleFormats = new[] { BarcodeFormat.QR_CODE }
                    }
                };

                var result = reader.Decode(bmp);
                return result?.Text;
            }
            catch
            {
                return null;
            }
        }

        private void HandleDecodedResult(string? result, string source)
        {
            if (!string.IsNullOrEmpty(result))
            {
                ScanResultTextBox.Text = result;
                var green = UiBrushes.Get(48, 209, 88);
                ScanStatusDot.Background = green;
                ScanStatusLabel.Text = $"✓ QR-код найден ({source})";
                ScanStatusLabel.Foreground = green;
                QrStatusText.Text = "QR-код успешно декодирован!";

                CopyResultBtn.IsEnabled = true;

                bool isUrl = Uri.TryCreate(result, UriKind.Absolute, out var uriResult)
                             && (uriResult.Scheme == Uri.UriSchemeHttp || uriResult.Scheme == Uri.UriSchemeHttps);
                OpenBrowserBtn.IsEnabled = isUrl;

                try
                {
                    Clipboard.SetText(result);
                }
                catch { }
            }
            else
            {
                ScanResultTextBox.Text = "";
                var amber = UiBrushes.Get(255, 159, 10);
                ScanStatusDot.Background = amber;
                ScanStatusLabel.Text = $"QR-код не обнаружен ({source})";
                ScanStatusLabel.Foreground = amber;
                QrStatusText.Text = "Убедитесь, что QR-код отчётливо виден";
                CopyResultBtn.IsEnabled = false;
                OpenBrowserBtn.IsEnabled = false;
            }
        }

        private void CopyResult_Click(object sender, RoutedEventArgs e)
        {
            string text = ScanResultTextBox.Text;
            if (!string.IsNullOrEmpty(text))
            {
                try
                {
                    Clipboard.SetText(text);
                    QrStatusText.Text = "Текст QR скопирован в буфер обмена!";
                }
                catch { }
            }
        }

        private void OpenBrowser_Click(object sender, RoutedEventArgs e)
        {
            string url = ScanResultTextBox.Text.Trim();
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                    QrStatusText.Text = "Ссылка открыта в браузере";
                }
                catch (Exception ex)
                {
                    QrStatusText.Text = $"Не удалось открыть: {ex.Message}";
                }
            }
        }

        #endregion
    }
}
