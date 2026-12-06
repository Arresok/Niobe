using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Niobe.Helpers;
using Niobe.Services;

namespace Niobe.Windows
{
    public partial class PinnedScreenshotWindow : Window
    {
        private readonly BitmapSource _sourceImage;
        private readonly Color _accentColor;
        private readonly string _screenshotsFolder;
        private readonly double _baseWidth;
        private readonly double _baseHeight;
        private double _scale = 1.0;
        private bool _isSemiTransparent = false;
        private readonly DispatcherTimer _statusTimer = new();
        private DateTime _lastClickUtc = DateTime.MinValue;

        public PinnedScreenshotWindow(BitmapSource image, Rect initialDipBounds, Color accentColor, string? screenshotsFolder = null)
        {
            InitializeComponent();

            _sourceImage = image;
            _accentColor = accentColor;
            _screenshotsFolder = !string.IsNullOrWhiteSpace(screenshotsFolder)
                ? screenshotsFolder
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
            _baseWidth = Math.Max(48.0, initialDipBounds.Width);
            _baseHeight = Math.Max(48.0, initialDipBounds.Height);

            PinnedImage.Source = image;

            // Margin="10" around the border
            Left = initialDipBounds.Left - 10;
            Top = initialDipBounds.Top - 10;
            Width = _baseWidth + 20;
            Height = _baseHeight + 20;

            PinOuterBorder.BorderBrush = UiBrushes.Get(accentColor);

            _statusTimer.Interval = TimeSpan.FromSeconds(1.5);
            _statusTimer.Tick += (s, e) =>
            {
                _statusTimer.Stop();
                if (StatusPill != null) StatusPill.Visibility = Visibility.Collapsed;
            };

            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    Close();
                }
                else if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                {
                    CopyToClipboard();
                }
            };

            Closed += (s, e) => _statusTimer.Stop();
        }

        private void ShowBadge(string text)
        {
            if (StatusPill == null || StatusPillText == null) return;
            StatusPillText.Text = text;
            StatusPill.Visibility = Visibility.Visible;
            _statusTimer.Stop();
            _statusTimer.Start();
        }

        private void Window_MouseEnter(object sender, MouseEventArgs e)
        {
            PinOuterBorder.BorderBrush = UiBrushes.Get(_accentColor);
            HoverToolbar.Visibility = Visibility.Visible;
            HoverToolbar.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
        }

        private void Window_MouseLeave(object sender, MouseEventArgs e)
        {
            PinOuterBorder.BorderBrush = UiBrushes.Get(58, 58, 74);
            var fade = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(120));
            fade.Completed += (s, ev) =>
            {
                if (!IsMouseOver) HoverToolbar.Visibility = Visibility.Collapsed;
            };
            HoverToolbar.BeginAnimation(OpacityProperty, fade);
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastClickUtc).TotalMilliseconds < 320)
            {
                Close();
                return;
            }
            _lastClickUtc = now;

            if (e.LeftButton == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void Window_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            Close();
        }

        private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            double delta = e.Delta > 0 ? 1.1 : (1.0 / 1.1);
            double newScale = Math.Clamp(_scale * delta, 0.25, 4.0);
            if (Math.Abs(newScale - _scale) < 0.001) return;

            double oldW = Width;
            double oldH = Height;

            double targetImgW = Math.Max(48.0, _baseWidth * newScale);
            double targetImgH = Math.Max(48.0, _baseHeight * newScale);
            double newW = targetImgW + 20;
            double newH = targetImgH + 20;

            Left -= (newW - oldW) * 0.5;
            Top -= (newH - oldH) * 0.5;
            Width = newW;
            Height = newH;
            _scale = newScale;

            ShowBadge($"{Math.Round(_scale * 100)}%");
            e.Handled = true;
        }

        private void Toolbar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        private void CopyToClipboard()
        {
            try
            {
                Clipboard.SetImage(_sourceImage);
                ShowBadge("Скопировано");
            }
            catch { }
        }

        private void CopyBtn_Click(object sender, RoutedEventArgs e) => CopyToClipboard();

        private void SaveBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(_screenshotsFolder);
                string file = Path.Combine(_screenshotsFolder, $"Снимок {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png");

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(_sourceImage));
                using (var fs = File.Create(file))
                {
                    encoder.Save(fs);
                }
                ShowBadge("Сохранено");
            }
            catch
            {
                ShowBadge("Ошибка");
            }
        }

        private async void OcrBtn_Click(object sender, RoutedEventArgs e)
        {
            ShowBadge("OCR...");
            var res = await OcrService.RecognizeBitmapAsync(_sourceImage);
            if (res.Success && !string.IsNullOrWhiteSpace(res.Text))
            {
                try { Clipboard.SetText(res.Text); } catch { }
                ShowBadge($"Текст ({res.Text.Length})");
            }
            else
            {
                ShowBadge(res.Error ?? "Текст не найден");
            }
        }

        private void OpacityBtn_Click(object sender, RoutedEventArgs e)
        {
            _isSemiTransparent = !_isSemiTransparent;
            Opacity = _isSemiTransparent ? 0.55 : 1.0;
            ShowBadge(_isSemiTransparent ? "55%" : "100%");
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
    }
}
