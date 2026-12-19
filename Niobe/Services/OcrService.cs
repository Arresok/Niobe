using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Niobe.Services
{
    public static class OcrService
    {
        public static async Task<(bool Success, string Text, string? Error)> RecognizeBitmapAsync(
            BitmapSource? source,
            string? preferredLanguageCode = null)
        {
            if (source == null || source.PixelWidth < 4 || source.PixelHeight < 4)
            {
                return (false, string.Empty, "Выделена слишком маленькая область");
            }

            try
            {
                using var softBmp = CreatePreprocessedSoftwareBitmap(source);

                var langs = global::Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages;

                // 1. Explicit language requested (e.g. from Translator source dropdown)
                if (!string.IsNullOrWhiteSpace(preferredLanguageCode) &&
                    !string.Equals(preferredLanguageCode, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    var specificEngine = TryCreateEngineForLanguage(langs, preferredLanguageCode);
                    if (specificEngine != null)
                    {
                        var specText = await RunEngineAsync(specificEngine, softBmp);
                        if (!string.IsNullOrWhiteSpace(specText))
                            return (true, specText, null);
                    }
                }

                // 2. Auto mode: when both RU and EN packs are installed, run both and pick the more coherent script result
                var ruEngine = TryCreateEngineForLanguage(langs, "ru");
                var enEngine = TryCreateEngineForLanguage(langs, "en");
                if (ruEngine != null && enEngine != null)
                {
                    string ruText = await RunEngineAsync(ruEngine, softBmp);
                    string enText = await RunEngineAsync(enEngine, softBmp);

                    if (string.IsNullOrWhiteSpace(ruText) && string.IsNullOrWhiteSpace(enText))
                        return (false, string.Empty, "Текст не обнаружен");
                    if (string.IsNullOrWhiteSpace(ruText))
                        return (true, enText, null);
                    if (string.IsNullOrWhiteSpace(enText))
                        return (true, ruText, null);

                    string best = PickBestOcrCandidate(ruText, enText);
                    return (true, best, null);
                }

                // 3. Single installed engine fallback
                var engine = ruEngine ?? enEngine ?? CreateBestOcrEngine();
                if (engine == null)
                {
                    return (false, string.Empty, "Языковой пакет OCR не установлен в Windows");
                }

                string text = await RunEngineAsync(engine, softBmp);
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

        private static async Task<string> RunEngineAsync(
            global::Windows.Media.Ocr.OcrEngine engine,
            global::Windows.Graphics.Imaging.SoftwareBitmap softBmp)
        {
            var result = await engine.RecognizeAsync(softBmp);
            if (result == null || result.Lines == null || result.Lines.Count == 0)
                return string.Empty;
            return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text)).Trim();
        }

        private static global::Windows.Media.Ocr.OcrEngine? TryCreateEngineForLanguage(
            System.Collections.Generic.IReadOnlyList<global::Windows.Globalization.Language>? langs,
            string languageCode)
        {
            if (langs == null || langs.Count == 0 || string.IsNullOrWhiteSpace(languageCode))
                return null;

            string code = languageCode.Trim();
            string prefix = code.Split('-')[0];

            var match = langs.FirstOrDefault(l => string.Equals(l.LanguageTag, code, StringComparison.OrdinalIgnoreCase))
                        ?? langs.FirstOrDefault(l => l.LanguageTag.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase))
                        ?? langs.FirstOrDefault(l => string.Equals(l.LanguageTag, prefix, StringComparison.OrdinalIgnoreCase))
                        ?? langs.FirstOrDefault(l => l.LanguageTag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

            if (match == null) return null;
            try
            {
                return global::Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(match);
            }
            catch
            {
                return null;
            }
        }

        private static string PickBestOcrCandidate(string ruText, string enText)
        {
            var ruStats = ScoreOcrText(ruText);
            var enStats = ScoreOcrText(enText);

            if (ruStats.CyrChars >= 4 &&
                ruStats.CyrChars >= enStats.LatChars * 0.45 &&
                (ruStats.MixedWords == 0 || ruStats.Score >= enStats.Score))
            {
                return ruText;
            }

            if (enStats.Score > ruStats.Score)
                return enText;

            return ruStats.Score >= enStats.Score ? ruText : enText;
        }

        private static (int Score, int CyrChars, int LatChars, int MixedWords) ScoreOcrText(string text)
        {
            int cyrChars = 0, latChars = 0, cleanWords = 0, mixedWords = 0;
            var words = text.Split(new[] { ' ', '\t', '\r', '\n', ',', '.', '!', '?', ';', ':', '"', '\'', '(', ')', '[', ']' },
                StringSplitOptions.RemoveEmptyEntries);

            foreach (var word in words)
            {
                bool hasCyr = false, hasLat = false;
                foreach (char ch in word)
                {
                    if ((ch >= '\u0400' && ch <= '\u04FF') || ch == 'ё' || ch == 'Ё') { hasCyr = true; cyrChars++; }
                    else if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')) { hasLat = true; latChars++; }
                }
                if (hasCyr && hasLat) mixedWords++;
                else if (hasCyr || hasLat) cleanWords++;
            }

            int score = cleanWords * 6 + cyrChars + latChars - mixedWords * 12;
            return (score, cyrChars, latChars, mixedWords);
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

        /// <summary>
        /// Upscales, normalizes contrast, auto-inverts dark backgrounds, and adds white padding for WinRT OCR.
        /// </summary>
        private static global::Windows.Graphics.Imaging.SoftwareBitmap CreatePreprocessedSoftwareBitmap(BitmapSource source)
        {
            const int whitePad = 28;
            const int maxScaledDim = 3500;
            int maxEngineDim = Math.Max(whitePad * 2 + 16, (int)global::Windows.Media.Ocr.OcrEngine.MaxImageDimension);
            int maxAllowedScaled = Math.Min(maxScaledDim, maxEngineDim - whitePad * 2);

            int srcW = source.PixelWidth;
            int srcH = source.PixelHeight;
            int maxDim = Math.Max(srcW, srcH);
            double scale = maxDim <= 900 ? 2.5
                : maxDim <= 1600 ? 2.0
                : maxDim <= 2400 ? 1.5
                : 1.0;

            if (maxDim * scale > maxAllowedScaled)
            {
                scale = (double)maxAllowedScaled / maxDim;
            }

            int scaledW = Math.Max(4, (int)Math.Round(srcW * scale));
            int scaledH = Math.Max(4, (int)Math.Round(srcH * scale));

            BitmapSource scaledPbgra = RenderHighQualityPbgra(source, scaledW, scaledH);
            int totalPixels = scaledW * scaledH;
            byte[] srcPixels = new byte[totalPixels * 4];
            scaledPbgra.CopyPixels(srcPixels, scaledW * 4, 0);

            byte[] lum = new byte[totalPixels];
            int[] hist = new int[256];
            int darkCount = 0;

            for (int i = 0, p = 0; i < totalPixels; i++, p += 4)
            {
                int alphaFill = 255 - srcPixels[p + 3];
                int b = Math.Min(255, srcPixels[p] + alphaFill);
                int g = Math.Min(255, srcPixels[p + 1] + alphaFill);
                int r = Math.Min(255, srcPixels[p + 2] + alphaFill);
                int y = (77 * r + 150 * g + 29 * b) >> 8;
                lum[i] = (byte)y;
                hist[y]++;
                if (y < 115) darkCount++;
            }

            bool isDarkMode = (double)darkCount / totalPixels > 0.52;
            if (isDarkMode)
            {
                Array.Reverse(hist);
            }

            int lo = Math.Min(FindPercentile(hist, totalPixels, 0.01), 95);
            int hi = Math.Max(FindPercentile(hist, totalPixels, 0.96), 175);
            if (hi - lo < 24)
            {
                lo = 0;
                hi = 255;
            }

            byte[] lut = BuildContrastLut(lo, hi);

            int outW = scaledW + whitePad * 2;
            int outH = scaledH + whitePad * 2;
            byte[] outPixels = new byte[outW * outH * 4];
            Array.Fill(outPixels, (byte)0xFF);

            for (int y = 0; y < scaledH; y++)
            {
                int srcRow = y * scaledW;
                int dstRow = ((y + whitePad) * outW + whitePad) * 4;
                for (int x = 0; x < scaledW; x++)
                {
                    byte rawLum = lum[srcRow + x];
                    byte gray = lut[isDarkMode ? 255 - rawLum : rawLum];
                    int dstIdx = dstRow + x * 4;
                    outPixels[dstIdx] = gray;
                    outPixels[dstIdx + 1] = gray;
                    outPixels[dstIdx + 2] = gray;
                    outPixels[dstIdx + 3] = 255;
                }
            }

            return global::Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(
                outPixels.AsBuffer(),
                global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                outW,
                outH,
                global::Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
        }

        private static BitmapSource RenderHighQualityPbgra(BitmapSource source, int targetW, int targetH)
        {
            if (source.PixelWidth == targetW && source.PixelHeight == targetH)
            {
                return source.Format == PixelFormats.Pbgra32
                    ? source
                    : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            }

            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(source, new Rect(0, 0, targetW, targetH));
            }

            var rtb = new RenderTargetBitmap(targetW, targetH, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            return rtb;
        }

        private static int FindPercentile(int[] hist, int totalPixels, double percentile)
        {
            long threshold = Math.Max(1L, (long)Math.Ceiling(totalPixels * percentile));
            long cumulative = 0;
            for (int i = 0; i < 256; i++)
            {
                cumulative += hist[i];
                if (cumulative >= threshold)
                {
                    return i;
                }
            }
            return 255;
        }

        private static byte[] BuildContrastLut(int lo, int hi)
        {
            var lut = new byte[256];
            double span = Math.Max(1, hi - lo);
            for (int i = 0; i < 256; i++)
            {
                if (i <= lo)
                {
                    lut[i] = 0;
                }
                else if (i >= hi)
                {
                    lut[i] = 255;
                }
                else
                {
                    double normalized = (i - lo) / span;
                    double reinforced = Math.Pow(normalized, 1.2);
                    lut[i] = (byte)Math.Clamp((int)Math.Round(reinforced * 255.0), 0, 255);
                }
            }
            return lut;
        }
    }
}
