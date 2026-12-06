using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Niobe.Native;

namespace Niobe.Windows
{
    public partial class ClipboardImagePreviewWindow : Window
    {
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

            int srcW = pixelWidth > 0 ? pixelWidth : image.PixelWidth;
            int srcH = pixelHeight > 0 ? pixelHeight : image.PixelHeight;
            if (srcW <= 0) srcW = 240;
            if (srcH <= 0) srcH = 180;

            double screenW = SystemParameters.PrimaryScreenWidth;
            double screenH = SystemParameters.PrimaryScreenHeight;
            double maxImgW = Math.Max(320, screenW * 0.65);
            double maxImgH = Math.Max(240, screenH * 0.62);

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

            UpdateLayout();

            double winW = ActualWidth > 0 ? ActualWidth : PreviewImage.Width + 62;
            double winH = ActualHeight > 0 ? ActualHeight : PreviewImage.Height + 98;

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

        public void HidePreview()
        {
            PreviewCard.BeginAnimation(OpacityProperty, null);
            PreviewScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            PreviewScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            PreviewImage.Source = null;
            if (IsVisible)
            {
                Hide();
            }
        }
    }
}
