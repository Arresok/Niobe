using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Niobe.Services
{
    public static class PaletteExtractor
    {
        public static Color ExtractVibrantColor(byte[]? imageBytes, bool isYandexMusic)
        {
            Color fallback = isYandexMusic ? Color.FromRgb(255, 195, 0) : Color.FromRgb(233, 91, 120);
            return ExtractVibrantColor(imageBytes, fallback);
        }

        public static Color ExtractVibrantColor(byte[]? imageBytes, Color fallbackColor)
        {
            if (imageBytes == null || imageBytes.Length == 0)
            {
                return fallbackColor;
            }

            try
            {
                using var ms = new MemoryStream(imageBytes);
                var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count == 0)
                    return fallbackColor;

                var frame = decoder.Frames[0];
                // Downsample to 28x28 for lightning-fast analysis (< 1ms)
                double scaleX = 28.0 / Math.Max(1, frame.PixelWidth);
                double scaleY = 28.0 / Math.Max(1, frame.PixelHeight);
                var target = new TransformedBitmap(frame, new ScaleTransform(scaleX, scaleY));
                var formatted = new FormatConvertedBitmap(target, PixelFormats.Bgra32, null, 0);

                int width = formatted.PixelWidth;
                int height = formatted.PixelHeight;
                int stride = width * 4;
                byte[] pixels = new byte[stride * height];
                formatted.CopyPixels(pixels, stride, 0);

                double totalR = 0, totalG = 0, totalB = 0, totalWeight = 0;

                for (int i = 0; i < pixels.Length; i += 4)
                {
                    byte b = pixels[i];
                    byte g = pixels[i + 1];
                    byte r = pixels[i + 2];

                    float rf = r / 255f, gf = g / 255f, bf = b / 255f;
                    float max = Math.Max(rf, Math.Max(gf, bf));
                    float min = Math.Min(rf, Math.Min(gf, bf));
                    float delta = max - min;
                    float sat = max == 0 ? 0 : delta / max;
                    float val = max;

                    // Exclude near-black, near-white, and dull grays
                    if (val > 0.15f && val < 0.95f && sat > 0.18f)
                    {
                        // Weight heavily by saturation and vibrancy
                        double weight = sat * sat * (0.35 + 0.65 * val);
                        totalR += r * weight;
                        totalG += g * weight;
                        totalB += b * weight;
                        totalWeight += weight;
                    }
                }

                if (totalWeight > 0.05)
                {
                    byte avgR = (byte)Math.Clamp(totalR / totalWeight, 0, 255);
                    byte avgG = (byte)Math.Clamp(totalG / totalWeight, 0, 255);
                    byte avgB = (byte)Math.Clamp(totalB / totalWeight, 0, 255);
                    return Color.FromRgb(avgR, avgG, avgB);
                }
            }
            catch { }

            return fallbackColor;
        }
    }
}
