using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Niobe.Helpers;
using Niobe.Native;

namespace Niobe.Windows
{
    public partial class ClipboardImagePreviewWindow : Window
    {
        private const int MaxPreviewChars = 12000;
        private static readonly CubicEase PreviewEase = CreateFrozenEase();

        private static CubicEase CreateFrozenEase()
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            ease.Freeze();
            return ease;
        }

        public ClipboardImagePreviewWindow()
        {
            InitializeComponent();
            SourceInitialized += (s, e) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                Win32.SetNoActivateClickThrough(hwnd);
            };
        }

        public void ShowPreview(BitmapSource image, int pixelWidth, int pixelHeight)
        {
            if (image == null) return;

            ImagePreviewContainer.Visibility = Visibility.Visible;
            TextPreviewContainer.Visibility = Visibility.Collapsed;
            PreviewTextBlock.Text = string.Empty;
            PreviewTextScrollViewer.ScrollToVerticalOffset(0);

            FooterIconText.Text = "\uEB9F";
            FooterIconText.Foreground = UiBrushes.Get(255, 159, 10);
            HintText.Text = "Отпустите ПКМ, чтобы закрыть";

            int srcW = pixelWidth > 0 ? pixelWidth : image.PixelWidth;
            int srcH = pixelHeight > 0 ? pixelHeight : image.PixelHeight;
            if (srcW <= 0) srcW = 240;
            if (srcH <= 0) srcH = 180;

            double screenW = SystemParameters.PrimaryScreenWidth;
            double screenH = SystemParameters.PrimaryScreenHeight;
            double maxImgW = Math.Max(320, screenW * 0.84);
            double maxImgH = Math.Max(240, screenH * 0.82);

            double targetW = srcW;
            double targetH = srcH;

            double maxSide = Math.Max(targetW, targetH);
            if (maxSide < 180)
            {
                double up = Math.Min(2.0, 360.0 / Math.Max(1.0, maxSide));
                targetW *= up;
                targetH *= up;
            }

            double scaleDown = Math.Min(1.0, Math.Min(maxImgW / targetW, maxImgH / targetH));
            targetW = Math.Round(targetW * scaleDown);
            targetH = Math.Round(targetH * scaleDown);

            PreviewImage.Width = Math.Max(120, targetW);
            PreviewImage.Height = Math.Max(80, targetH);
            PreviewImage.Source = image;
            DimensionsText.Text = $"{srcW} × {srcH}";

            PositionAndShowAnimated(PreviewImage.Width + 62, PreviewImage.Height + 98);
        }

        public void ShowTextPreview(string text, string glyph, Color glyphColor)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            ImagePreviewContainer.Visibility = Visibility.Collapsed;
            PreviewImage.Source = null;
            TextPreviewContainer.Visibility = Visibility.Visible;

            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            int lineCount = normalized.Split('\n').Length;
            int charCount = text.Length;

            string displayText = text.Length > MaxPreviewChars
                ? text.Substring(0, MaxPreviewChars) + "\n\n… (текст сокращён в предпросмотре)"
                : text;

            FooterIconText.Text = glyph;
            FooterIconText.Foreground = UiBrushes.Get(glyphColor);
            DimensionsText.Text = lineCount > 1
                ? $"{charCount} симв. · {lineCount} {FormatLinesLabel(lineCount)}"
                : $"{charCount} симв.";
            HintText.Text = "Отпустите ПКМ, чтобы закрыть";

            double screenW = SystemParameters.PrimaryScreenWidth;
            double screenH = SystemParameters.PrimaryScreenHeight;
            double maxTextW = Math.Clamp(screenW * 0.44, 420, 680);

            TextPreviewContainer.MinWidth = 360;
            TextPreviewContainer.MaxWidth = maxTextW;
            PreviewTextScrollViewer.MaxHeight = Math.Max(220, screenH * 0.54);
            PreviewTextBlock.Text = displayText;
            PreviewTextScrollViewer.ScrollToVerticalOffset(0);

            PrepareHiddenLayout();
            UpdateLayout();

            if (PreviewTextScrollViewer.ScrollableHeight > 1.0)
            {
                HintText.Text = "Колесо — прокрутка · Отпустите ПКМ";
                UpdateLayout();
            }

            PositionAndShowAnimated(maxTextW + 62, 320);
        }

        public void ScrollTextPreview(int wheelDelta)
        {
            if (TextPreviewContainer.Visibility != Visibility.Visible || PreviewTextScrollViewer.ScrollableHeight <= 0)
                return;

            double nextOffset = Math.Clamp(
                PreviewTextScrollViewer.VerticalOffset - wheelDelta * 0.5,
                0.0,
                PreviewTextScrollViewer.ScrollableHeight);
            PreviewTextScrollViewer.ScrollToVerticalOffset(nextOffset);
        }

        public void HidePreview()
        {
            PreviewCard.BeginAnimation(OpacityProperty, null);
            PreviewScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            PreviewScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            PreviewImage.Source = null;
            PreviewTextBlock.Text = string.Empty;
            PreviewTextScrollViewer.ScrollToVerticalOffset(0);
            if (IsVisible)
            {
                Hide();
            }
        }

        private void PrepareHiddenLayout()
        {
            PreviewCard.BeginAnimation(OpacityProperty, null);
            PreviewScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            PreviewScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

            PreviewCard.Opacity = 0.0;
            PreviewScale.ScaleX = 0.95;
            PreviewScale.ScaleY = 0.95;

            if (!IsVisible)
            {
                Show();
            }
        }

        private void PositionAndShowAnimated(double fallbackW, double fallbackH)
        {
            PrepareHiddenLayout();
            UpdateLayout();

            double screenW = SystemParameters.PrimaryScreenWidth;
            double screenH = SystemParameters.PrimaryScreenHeight;
            double winW = ActualWidth > 0 ? ActualWidth : fallbackW;
            double winH = ActualHeight > 0 ? ActualHeight : fallbackH;

            Left = Math.Round((screenW - winW) / 2.0);
            double topBelowNiobe = 414.0;
            if (topBelowNiobe + winH <= screenH - 24.0)
            {
                Top = topBelowNiobe;
            }
            else
            {
                Top = Math.Max(16.0, Math.Round((screenH - winH) / 2.0));
            }

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0,
                    Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
            }

            var dur = TimeSpan.FromMilliseconds(120);
            PreviewCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = PreviewEase });
            PreviewScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.0, dur) { EasingFunction = PreviewEase });
            PreviewScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.0, dur) { EasingFunction = PreviewEase });
        }

        public void ClearContent()
        {
            PreviewImage.Source = null;
            PreviewTextBlock.Text = string.Empty;
        }

        private static string FormatLinesLabel(int count)
        {
            int mod100 = count % 100;
            if (mod100 >= 11 && mod100 <= 14) return "строк";
            return (count % 10) switch
            {
                1 => "строка",
                2 or 3 or 4 => "строки",
                _ => "строк"
            };
        }
    }
}
