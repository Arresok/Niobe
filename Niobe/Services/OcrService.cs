using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Niobe.Services
{
    public static class OcrService
    {
        public static async Task<(bool Success, string Text, string? Error)> RecognizeBitmapAsync(BitmapSource? source)
        {
            if (source == null || source.PixelWidth < 4 || source.PixelHeight < 4)
            {
                return (false, string.Empty, "Выделена слишком маленькая область");
            }

            try
            {
                BitmapSource target = source;
                if (source.PixelWidth < 300 || source.PixelHeight < 100)
                {
                    var scaled = new TransformedBitmap(source, new ScaleTransform(2.0, 2.0));
                    scaled.Freeze();
                    target = scaled;
                }

                byte[] pngBytes;
                using (var ms = new MemoryStream())
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(target));
                    encoder.Save(ms);
                    pngBytes = ms.ToArray();
                }

                using var ras = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
                using (var writeStream = WindowsRuntimeStreamExtensions.AsStreamForWrite(ras))
                {
                    await writeStream.WriteAsync(pngBytes, 0, pngBytes.Length);
                    await writeStream.FlushAsync();
                }
                ras.Seek(0);

                var decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras);
                using var softBmp = await decoder.GetSoftwareBitmapAsync(
                    global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                    global::Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);

                var engine = CreateBestOcrEngine();
                if (engine == null)
                {
                    return (false, string.Empty, "Языковой пакет OCR не установлен в Windows");
                }

                var result = await engine.RecognizeAsync(softBmp);
                if (result == null || result.Lines == null || result.Lines.Count == 0)
                {
                    return (false, string.Empty, "Текст не обнаружен");
                }

                string text = string.Join(Environment.NewLine, result.Lines.Select(l => l.Text)).Trim();
                if (string.IsNullOrWhiteSpace(text))
                {
                    return (false, string.Empty, "Текст не обнаружен");
                }

                return (true, text, null);
            }
            catch (Exception ex)
            {
                return (false, string.Empty, $"Ошибка OCR: {ex.Message}");
            }
        }

        private static global::Windows.Media.Ocr.OcrEngine? CreateBestOcrEngine()
        {
            try
            {
                var langs = global::Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages;
                if (langs != null && langs.Count > 0)
                {
                    var ruLang = langs.FirstOrDefault(l =>
                        l.LanguageTag.StartsWith("ru", StringComparison.OrdinalIgnoreCase));
                    if (ruLang != null)
                    {
                        var ruEngine = global::Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(ruLang);
                        if (ruEngine != null) return ruEngine;
                    }
                }

                var userEngine = global::Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
                if (userEngine != null) return userEngine;

                if (langs != null && langs.Count > 0)
                {
                    var enLang = langs.FirstOrDefault(l =>
                        l.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase));
                    var picked = enLang ?? langs[0];
                    return global::Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(picked);
                }
            }
            catch { }
            return null;
        }
    }
}
