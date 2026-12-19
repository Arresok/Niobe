using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Niobe.Services
{
    public sealed record TranslateLanguage(string Code, string Name, string ShortLabel);

    public sealed record TranslationResult(
        bool Success,
        string TranslatedText,
        string DetectedSourceCode,
        string EffectiveTargetCode,
        string Provider,
        string? Error = null);

    public sealed record QuickConversionItem(string Label, string Value, string CopyValue);

    public sealed record SmartCalcResult(
        bool HasResult,
        string PrimaryResult,
        string CopyValue,
        string Subtitle,
        string CategoryTag,
        List<QuickConversionItem> SecondaryItems);

    public static class QuickToolsService
    {
        private static readonly HttpClient Http = CreateHttpClient();
        private static readonly object CacheLock = new();
        private static readonly Dictionary<string, TranslationResult> TranslationCache = new(StringComparer.Ordinal);
        private static readonly Queue<string> TranslationCacheOrder = new();
        private const int MaxTranslationCacheEntries = 50;

        private static readonly object RatesLock = new();
        private static DateTime _ratesFetchedUtc = DateTime.MinValue;
        private static readonly TimeSpan RatesCacheTtl = TimeSpan.FromMinutes(30);

        // Fallback approximate USD-base rates so currency conversion works instantly even offline.
        private static Dictionary<string, double> _usdRates = new(StringComparer.OrdinalIgnoreCase)
        {
            ["USD"] = 1.0,
            ["RUB"] = 92.0,
            ["EUR"] = 0.92,
            ["GBP"] = 0.79,
            ["CNY"] = 7.24,
            ["JPY"] = 154.0,
            ["KZT"] = 495.0,
            ["UAH"] = 41.2,
            ["BYN"] = 3.27,
            ["TRY"] = 34.5,
            ["PLN"] = 4.02,
            ["AED"] = 3.6725,
            ["CHF"] = 0.88,
            ["CAD"] = 1.39,
            ["AUD"] = 1.52,
            ["KRW"] = 1380.0
        };

        public static string RatesSourceLabel { get; private set; } = "Офлайн";
        public static DateTime? RatesUpdatedLocal { get; private set; }

        public static readonly IReadOnlyList<TranslateLanguage> SourceLanguages = new[]
        {
            new TranslateLanguage("auto", "Авто", "АВТО"),
            new TranslateLanguage("ru", "Русский", "RU"),
            new TranslateLanguage("en", "English", "EN"),
            new TranslateLanguage("de", "Deutsch", "DE"),
            new TranslateLanguage("fr", "Français", "FR"),
            new TranslateLanguage("es", "Español", "ES"),
            new TranslateLanguage("uk", "Українська", "UK"),
            new TranslateLanguage("kk", "Қазақша", "KK"),
            new TranslateLanguage("zh-CN", "中文", "ZH"),
            new TranslateLanguage("ja", "日本語", "JA"),
            new TranslateLanguage("ko", "한국어", "KO"),
            new TranslateLanguage("tr", "Türkçe", "TR"),
            new TranslateLanguage("pl", "Polski", "PL"),
            new TranslateLanguage("it", "Italiano", "IT")
        };

        public static readonly IReadOnlyList<TranslateLanguage> TargetLanguages = BuildTargetLanguages();

        private static IReadOnlyList<TranslateLanguage> BuildTargetLanguages()
        {
            var list = new List<TranslateLanguage>
            {
                new TranslateLanguage("smart", "Авто (RU ⇄ EN)", "RU⇄EN")
            };
            foreach (var lang in SourceLanguages)
            {
                if (lang.Code != "auto")
                    list.Add(lang);
            }
            return list;
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            return client;
        }

        public static string GetLanguageName(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return "—";
            var match = TargetLanguages.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase))
                        ?? SourceLanguages.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match.Name;

            // Prefix match e.g. "zh" -> "zh-CN"
            string prefix = code.Split('-')[0];
            match = SourceLanguages.FirstOrDefault(l => l.Code.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            return match != null ? match.Name : code.ToUpperInvariant();
        }

        public static string GetLanguageShort(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return "?";
            var match = TargetLanguages.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase))
                        ?? SourceLanguages.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match.ShortLabel;
            return code.Split('-')[0].ToUpperInvariant();
        }

        public static string ResolveTargetLanguage(string text, string sourceCode, string targetCode)
        {
            if (!string.Equals(targetCode, "smart", StringComparison.OrdinalIgnoreCase))
                return string.IsNullOrWhiteSpace(targetCode) ? "ru" : targetCode;

            if (string.Equals(sourceCode, "ru", StringComparison.OrdinalIgnoreCase))
                return "en";
            if (!string.Equals(sourceCode, "auto", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(sourceCode))
                return "ru";

            int cyr = 0, lat = 0;
            foreach (char ch in text)
            {
                if ((ch >= '\u0400' && ch <= '\u04FF') || ch == 'ё' || ch == 'Ё') cyr++;
                else if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')) lat++;
            }
            return (cyr >= lat && cyr > 0) ? "en" : "ru";
        }

        public static async Task<TranslationResult> TranslateAsync(
            string text,
            string sourceCode,
            string targetCode,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(text))
                return new TranslationResult(false, "", "", "", "", "Введите текст для перевода");

            string normalized = text.Trim();
            if (normalized.Length > 2500) normalized = normalized.Substring(0, 2500);

            string sl = string.IsNullOrWhiteSpace(sourceCode) ? "auto" : sourceCode;
            string tl = ResolveTargetLanguage(normalized, sl, targetCode);
            string cacheKey = $"{sl}|{tl}|{normalized}";

            lock (CacheLock)
            {
                if (TranslationCache.TryGetValue(cacheKey, out var cached))
                    return cached;
            }

            // 1. Primary: Google Translate clients5 POST (no API key, supports long text cleanly)
            try
            {
                var chunks = SplitTextIntoChunks(normalized, 1800);
                var outSb = new StringBuilder();
                string detected = sl == "auto" ? "" : sl;
                bool allOk = true;

                foreach (var chunk in chunks)
                {
                    if (chunk.IsSeparator)
                    {
                        outSb.Append(chunk.Text);
                        continue;
                    }
                    var (ok, translatedChunk, chunkDetected) = await TryTranslateClients5Async(chunk.Text, sl, tl, ct).ConfigureAwait(false);
                    if (!ok) { allOk = false; break; }
                    outSb.Append(translatedChunk);
                    if (string.IsNullOrWhiteSpace(detected) && !string.IsNullOrWhiteSpace(chunkDetected))
                        detected = chunkDetected;
                }

                string combined = outSb.ToString().Trim();
                if (allOk && !string.IsNullOrEmpty(combined))
                {
                    var okRes = new TranslationResult(true, combined, string.IsNullOrWhiteSpace(detected) ? sl : detected, tl, "Google Translate");
                    CacheTranslation(cacheKey, okRes);
                    return okRes;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }

            // 2. Fallback 1: Google Translate gtx POST
            try
            {
                var chunks = SplitTextIntoChunks(normalized, 1500);
                var outSb = new StringBuilder();
                string detected = sl == "auto" ? "" : sl;
                bool allOk = true;

                foreach (var chunk in chunks)
                {
                    if (chunk.IsSeparator)
                    {
                        outSb.Append(chunk.Text);
                        continue;
                    }
                    var (ok, translatedChunk, chunkDetected) = await TryTranslateGtxPostAsync(chunk.Text, sl, tl, ct).ConfigureAwait(false);
                    if (!ok) { allOk = false; break; }
                    outSb.Append(translatedChunk);
                    if (string.IsNullOrWhiteSpace(detected) && !string.IsNullOrWhiteSpace(chunkDetected))
                        detected = chunkDetected;
                }

                string combined = outSb.ToString().Trim();
                if (allOk && !string.IsNullOrEmpty(combined))
                {
                    var okRes = new TranslationResult(true, combined, string.IsNullOrWhiteSpace(detected) ? sl : detected, tl, "Google Translate");
                    CacheTranslation(cacheKey, okRes);
                    return okRes;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }

            // 3. Fallback 2: MyMemory free endpoint (chunked <= 450 chars, reject API warning messages)
            try
            {
                string explicitSl = sl;
                if (string.Equals(explicitSl, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    explicitSl = string.Equals(tl, "en", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
                }

                var chunks = SplitTextIntoChunks(normalized, 450);
                var outSb = new StringBuilder();
                bool allOk = true;
                string? lastError = null;

                foreach (var chunk in chunks)
                {
                    if (chunk.IsSeparator)
                    {
                        outSb.Append(chunk.Text);
                        continue;
                    }
                    var (ok, translatedChunk, err) = await TryTranslateMyMemoryChunkAsync(chunk.Text, explicitSl, tl, ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        allOk = false;
                        lastError = err;
                        break;
                    }
                    outSb.Append(translatedChunk);
                }

                string combined = outSb.ToString().Trim();
                if (allOk && !string.IsNullOrEmpty(combined))
                {
                    var okRes = new TranslationResult(true, combined, explicitSl, tl, "MyMemory");
                    CacheTranslation(cacheKey, okRes);
                    return okRes;
                }
                if (!string.IsNullOrWhiteSpace(lastError))
                {
                    return new TranslationResult(false, "", sl, tl, "", lastError);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                return new TranslationResult(false, "", sl, tl, "", $"Не удалось перевести: {ex.Message}");
            }

            return new TranslationResult(false, "", sl, tl, "", "Сервис перевода временно недоступен");
        }

        private readonly record struct TextChunk(string Text, bool IsSeparator);

        private static List<TextChunk> SplitTextIntoChunks(string text, int maxChunkLength)
        {
            var result = new List<TextChunk>();
            if (text.Length <= maxChunkLength)
            {
                result.Add(new TextChunk(text, false));
                return result;
            }

            // Split by paragraph breaks preserving exact separators
            var parts = Regex.Split(text, @"(\r?\n\s*\r?\n|\r?\n)");
            var current = new StringBuilder();

            void FlushCurrent()
            {
                if (current.Length > 0)
                {
                    result.Add(new TextChunk(current.ToString(), false));
                    current.Clear();
                }
            }

            foreach (var part in parts)
            {
                if (string.IsNullOrEmpty(part)) continue;

                bool isNewlineSep = part.All(c => c == '\r' || c == '\n' || c == ' ' || c == '\t');
                if (isNewlineSep)
                {
                    if (current.Length > 0 && current.Length + part.Length <= maxChunkLength)
                    {
                        current.Append(part);
                    }
                    else
                    {
                        FlushCurrent();
                        result.Add(new TextChunk(part, true));
                    }
                    continue;
                }

                if (part.Length <= maxChunkLength)
                {
                    if (current.Length + part.Length <= maxChunkLength)
                    {
                        current.Append(part);
                    }
                    else
                    {
                        FlushCurrent();
                        current.Append(part);
                    }
                    continue;
                }

                // Paragraph itself exceeds maxChunkLength: split by sentences, then words, then hard-slice
                FlushCurrent();
                var sentences = Regex.Split(part, @"(?<=[.!?])\s+");
                foreach (var sentence in sentences)
                {
                    if (string.IsNullOrEmpty(sentence)) continue;
                    if (sentence.Length <= maxChunkLength)
                    {
                        if (current.Length == 0)
                            current.Append(sentence);
                        else if (current.Length + 1 + sentence.Length <= maxChunkLength)
                            current.Append(' ').Append(sentence);
                        else
                        {
                            FlushCurrent();
                            current.Append(sentence);
                        }
                    }
                    else
                    {
                        FlushCurrent();
                        var words = sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        foreach (var w in words)
                        {
                            if (w.Length > maxChunkLength)
                            {
                                FlushCurrent();
                                for (int i = 0; i < w.Length; i += maxChunkLength)
                                {
                                    int len = Math.Min(maxChunkLength, w.Length - i);
                                    result.Add(new TextChunk(w.Substring(i, len), false));
                                }
                            }
                            else if (current.Length == 0)
                                current.Append(w);
                            else if (current.Length + 1 + w.Length <= maxChunkLength)
                                current.Append(' ').Append(w);
                            else
                            {
                                FlushCurrent();
                                current.Append(w);
                            }
                        }
                    }
                }
                FlushCurrent();
            }

            FlushCurrent();
            return result;
        }

        private static async Task<(bool Ok, string Text, string Detected)> TryTranslateClients5Async(
            string chunk, string sl, string tl, CancellationToken ct)
        {
            string url = $"https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(tl)}";
            using var form = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("q", chunk) });
            using var resp = await Http.PostAsync(url, form, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (false, "", "");

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
                return (false, "", "");

            var first = root[0];
            if (first.ValueKind == JsonValueKind.Array && first.GetArrayLength() > 0 && first[0].ValueKind == JsonValueKind.String)
            {
                string translated = first[0].GetString() ?? "";
                string detected = first.GetArrayLength() > 1 && first[1].ValueKind == JsonValueKind.String
                    ? first[1].GetString() ?? ""
                    : "";
                return (!string.IsNullOrEmpty(translated), translated, detected);
            }
            if (first.ValueKind == JsonValueKind.String)
            {
                var sb = new StringBuilder();
                foreach (var el in root.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.String) sb.Append(el.GetString());
                }
                string translated = sb.ToString();
                return (!string.IsNullOrEmpty(translated), translated, sl == "auto" ? "" : sl);
            }
            return (false, "", "");
        }

        private static async Task<(bool Ok, string Text, string Detected)> TryTranslateGtxPostAsync(
            string chunk, string sl, string tl, CancellationToken ct)
        {
            string url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(tl)}&dt=t";
            using var form = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("q", chunk) });
            using var resp = await Http.PostAsync(url, form, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (false, "", "");

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root[0].ValueKind == JsonValueKind.Array)
            {
                var sb = new StringBuilder();
                foreach (var seg in root[0].EnumerateArray())
                {
                    if (seg.ValueKind == JsonValueKind.Array && seg.GetArrayLength() > 0 && seg[0].ValueKind == JsonValueKind.String)
                        sb.Append(seg[0].GetString());
                }
                string detected = sl == "auto" ? "" : sl;
                if (root.GetArrayLength() > 2 && root[2].ValueKind == JsonValueKind.String)
                    detected = root[2].GetString() ?? detected;

                string translated = sb.ToString();
                return (!string.IsNullOrEmpty(translated), translated, detected);
            }
            return (false, "", "");
        }

        private static async Task<(bool Ok, string Text, string? Error)> TryTranslateMyMemoryChunkAsync(
            string chunk, string explicitSl, string tl, CancellationToken ct)
        {
            string url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(chunk)}&langpair={Uri.EscapeDataString(explicitSl)}|{Uri.EscapeDataString(tl)}";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (false, "", "Сервис перевода временно недоступен");

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("responseStatus", out var statusEl))
            {
                if (statusEl.ValueKind == JsonValueKind.Number && statusEl.GetInt32() != 200)
                    return (false, "", "Лимит бесплатного перевода исчерпан");
                if (statusEl.ValueKind == JsonValueKind.String && statusEl.GetString() != "200")
                    return (false, "", "Лимит бесплатного перевода исчерпан");
            }
            if (root.TryGetProperty("quotaFinished", out var quotaEl) && quotaEl.ValueKind == JsonValueKind.True)
                return (false, "", "Дневной лимит MyMemory исчерпан");

            if (root.TryGetProperty("responseData", out var data) &&
                data.TryGetProperty("translatedText", out var textProp) &&
                textProp.ValueKind == JsonValueKind.String)
            {
                string translated = textProp.GetString() ?? "";
                if (string.IsNullOrWhiteSpace(translated))
                    return (false, "", "Пустой ответ сервиса перевода");
                if (translated.Contains("QUERY LENGTH LIMIT EXCEEDED", StringComparison.OrdinalIgnoreCase) ||
                    translated.Contains("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase))
                    return (false, "", "Ограничение длины/лимита сервиса перевода");
                return (true, translated, null);
            }
            return (false, "", "Сервис перевода временно недоступен");
        }

        private static void CacheTranslation(string key, TranslationResult result)
        {
            lock (CacheLock)
            {
                if (!TranslationCache.ContainsKey(key))
                {
                    TranslationCacheOrder.Enqueue(key);
                    while (TranslationCacheOrder.Count > MaxTranslationCacheEntries)
                    {
                        string oldest = TranslationCacheOrder.Dequeue();
                        TranslationCache.Remove(oldest);
                    }
                }
                TranslationCache[key] = result;
            }
        }

        public static async Task<bool> RefreshRatesAsync(bool force = false, CancellationToken ct = default)
        {
            lock (RatesLock)
            {
                if (!force && _ratesFetchedUtc != DateTime.MinValue && (DateTime.UtcNow - _ratesFetchedUtc) < RatesCacheTtl)
                    return true;
            }

            // Primary: open.er-api.com (includes RUB, KZT, BYN, UAH, TRY, etc., no key)
            if (await TryFetchRatesAsync("https://open.er-api.com/v6/latest/USD", "rates", "FX Live", ct).ConfigureAwait(false))
                return true;

            // Fallback: Frankfurter (ECB)
            if (await TryFetchRatesAsync("https://api.frankfurter.app/latest?from=USD", "rates", "ЕЦБ", ct).ConfigureAwait(false))
                return true;

            return false;
        }

        private static async Task<bool> TryFetchRatesAsync(string url, string ratesProperty, string sourceLabel, CancellationToken ct)
        {
            try
            {
                using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;
                string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty(ratesProperty, out var ratesEl) || ratesEl.ValueKind != JsonValueKind.Object)
                    return false;

                var updated = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                lock (RatesLock)
                {
                    foreach (var kv in _usdRates) updated[kv.Key] = kv.Value;
                }
                updated["USD"] = 1.0;

                int count = 0;
                foreach (var prop in ratesEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out double rate) && rate > 0)
                    {
                        updated[prop.Name.ToUpperInvariant()] = rate;
                        count++;
                    }
                }
                if (count < 5) return false;

                lock (RatesLock)
                {
                    _usdRates = updated;
                    _ratesFetchedUtc = DateTime.UtcNow;
                    RatesSourceLabel = sourceLabel;
                    RatesUpdatedLocal = DateTime.Now;
                }
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return false;
            }
        }

        // ==================== SMART CALCULATOR & CONVERTER ====================

        private static readonly string[] TopCurrencies = { "RUB", "USD", "EUR", "KZT", "CNY", "GBP", "UAH", "TRY" };

        private static readonly Dictionary<string, (string Code, string Symbol)> CurrencyAliases = BuildCurrencyAliases();

        private static Dictionary<string, (string Code, string Symbol)> BuildCurrencyAliases()
        {
            var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
            void Add(string code, string symbol, params string[] aliases)
            {
                foreach (var a in aliases) map[a] = (code, symbol);
            }
            Add("USD", "$", "$", "usd", "долл", "доллар", "долларов", "доллара", "бакс", "баксов", "бакса", "bucks", "dollar", "dollars");
            Add("RUB", "₽", "₽", "rub", "руб", "рубль", "рубля", "рублей", "р", "р.", "rur");
            Add("EUR", "€", "€", "eur", "евро", "euro", "euros");
            Add("KZT", "₸", "₸", "kzt", "тенге", "тг", "тнг", "tenge");
            Add("UAH", "₴", "₴", "uah", "грн", "гривен", "гривна", "гривны");
            Add("BYN", "Br", "byn", "бел", "бел.руб", "белруб", "br");
            Add("GBP", "£", "£", "gbp", "фунт", "фунта", "фунтов", "pound", "pounds");
            Add("CNY", "¥", "cny", "юань", "юаня", "юаней", "yuan", "rmb");
            Add("JPY", "¥", "¥", "jpy", "иен", "иена", "иены", "йен", "йена", "yen");
            Add("TRY", "₺", "₺", "try", "лир", "лира", "лиры", "lira");
            Add("PLN", "zł", "pln", "злот", "злотый", "злотых", "zloty");
            Add("AED", "AED", "aed", "дирх", "дирхам", "дирхамов", "dirham");
            Add("CHF", "CHF", "chf", "франк", "франка", "франков", "franc");
            Add("CAD", "CA$", "cad");
            Add("AUD", "A$", "aud");
            Add("KRW", "₩", "₩", "krw", "вон", "вона");
            return map;
        }

        private sealed record UnitDef(string Category, string Id, string Display, double ToBase, bool IsTemperature = false);

        private static readonly Dictionary<string, UnitDef> UnitAliases = BuildUnitAliases();
        private static readonly Dictionary<string, UnitDef[]> UnitCategoryDefaults = BuildUnitCategoryDefaults();

        private static Dictionary<string, UnitDef> BuildUnitAliases()
        {
            var map = new Dictionary<string, UnitDef>(StringComparer.OrdinalIgnoreCase);
            void Add(UnitDef def, params string[] aliases)
            {
                foreach (var a in aliases) map[a] = def;
            }

            // Length (base: meter)
            Add(new("length", "mm", "мм", 0.001), "мм", "mm", "миллиметр", "миллиметров");
            Add(new("length", "cm", "см", 0.01), "см", "cm", "сантиметр", "сантиметров");
            Add(new("length", "m", "м", 1.0), "м", "m", "метр", "метра", "метров");
            Add(new("length", "km", "км", 1000.0), "км", "km", "километр", "километра", "километров");
            Add(new("length", "in", "дюйм", 0.0254), "дюйм", "дюйма", "дюймов", "in", "inch", "inches", "\"");
            Add(new("length", "ft", "фут", 0.3048), "фут", "фута", "футов", "ft", "foot", "feet");
            Add(new("length", "yd", "ярд", 0.9144), "ярд", "ярда", "ярдов", "yd", "yard", "yards");
            Add(new("length", "mi", "миля", 1609.344), "миля", "мили", "миль", "mi", "mile", "miles");

            // Mass (base: gram)
            Add(new("mass", "mg", "мг", 0.001), "мг", "mg");
            Add(new("mass", "g", "г", 1.0), "г", "гр", "g", "грам", "грамм", "грамма", "граммов");
            Add(new("mass", "kg", "кг", 1000.0), "кг", "kg", "кило", "килограмм", "килограммов");
            Add(new("mass", "t", "т", 1_000_000.0), "т", "тонн", "тонна", "тонны", "t", "ton", "tons");
            Add(new("mass", "lb", "фунт", 453.59237), "фунт", "фунта", "фунтов", "lb", "lbs");
            Add(new("mass", "oz", "унц", 28.349523125), "унц", "унция", "унции", "унций", "oz");

            // Speed (base: m/s)
            Add(new("speed", "ms", "м/с", 1.0), "м/с", "м\\с", "m/s", "mps");
            Add(new("speed", "kmh", "км/ч", 1.0 / 3.6), "км/ч", "км\\ч", "кмч", "km/h", "kmh", "kph");
            Add(new("speed", "mph", "миль/ч", 0.44704), "миль/ч", "mph", "mi/h");
            Add(new("speed", "kn", "уз", 0.514444), "уз", "узл", "узлов", "узла", "kn", "kt", "knot", "knots");

            // Temperature
            Add(new("temp", "C", "°C", 1.0, true), "c", "°c", "ц", "°ц", "celsius", "цельсий", "цельсия");
            Add(new("temp", "F", "°F", 1.0, true), "f", "°f", "ф", "°ф", "fahrenheit", "фаренгейт", "фаренгейта");
            Add(new("temp", "K", "K", 1.0, true), "k", "°k", "к", "°к", "kelvin", "кельвин", "кельвина");

            // Data (base: byte, decimal/binary standard 1024 for byte sizes)
            Add(new("data", "bit", "бит", 1.0 / 8.0), "бит", "бита", "битов", "bit", "bits");
            Add(new("data", "B", "Б", 1.0), "б", "байт", "байта", "байтов", "b", "byte", "bytes");
            Add(new("data", "KB", "КБ", 1024.0), "кб", "kb", "kib", "килобайт", "кбайт");
            Add(new("data", "MB", "МБ", 1024.0 * 1024.0), "мб", "mb", "mib", "мегабайт", "мбайт");
            Add(new("data", "GB", "ГБ", 1024.0 * 1024.0 * 1024.0), "гб", "gb", "gib", "гигабайт", "гбайт");
            Add(new("data", "TB", "ТБ", 1024.0 * 1024.0 * 1024.0 * 1024.0), "тб", "tb", "tib", "терабайт", "тбайт");
            Add(new("data", "Mbps", "Мбит/с", 1_000_000.0 / 8.0), "мбит", "мбит/с", "mbps", "mbit");
            Add(new("data", "Gbps", "Гбит/с", 1_000_000_000.0 / 8.0), "гбит", "гбит/с", "gbps", "gbit");

            // Time (base: seconds)
            Add(new("time", "ms", "мс", 0.001), "мс", "ms", "миллисек");
            Add(new("time", "s", "сек", 1.0), "с", "сек", "секунд", "секунды", "секунда", "s", "sec", "second", "seconds");
            Add(new("time", "min", "мин", 60.0), "мин", "минут", "минуты", "минута", "min", "mins", "minute", "minutes");
            Add(new("time", "h", "ч", 3600.0), "ч", "час", "часа", "часов", "h", "hr", "hrs", "hour", "hours");
            Add(new("time", "d", "дн", 86400.0), "дн", "д", "день", "дня", "дней", "d", "day", "days");
            Add(new("time", "w", "нед", 604800.0), "нед", "неделя", "недели", "недель", "w", "week", "weeks");

            // Area (base: m²)
            Add(new("area", "cm2", "см²", 0.0001), "см2", "см²", "cm2", "cm²");
            Add(new("area", "m2", "м²", 1.0), "м2", "м²", "m2", "m²", "кв.м", "квм");
            Add(new("area", "km2", "км²", 1_000_000.0), "км2", "км²", "km2", "km²");
            Add(new("area", "ha", "га", 10_000.0), "га", "гектар", "гектара", "гектаров", "ha");

            // Volume (base: liter)
            Add(new("volume", "ml", "мл", 0.001), "мл", "ml", "миллилитр", "миллилитров");
            Add(new("volume", "l", "л", 1.0), "л", "литр", "литра", "литров", "l", "liter", "liters");
            Add(new("volume", "gal", "гал", 3.785411784), "гал", "галлон", "галлона", "галлонов", "gal", "gallon");

            return map;
        }

        private static Dictionary<string, UnitDef[]> BuildUnitCategoryDefaults()
        {
            var dict = new Dictionary<string, UnitDef[]>(StringComparer.OrdinalIgnoreCase);
            void Set(string cat, params string[] keys)
            {
                dict[cat] = keys.Select(k => UnitAliases[k]).ToArray();
            }
            Set("length", "mm", "cm", "m", "km", "in", "ft", "mi");
            Set("mass", "mg", "g", "kg", "t", "lb", "oz");
            Set("speed", "ms", "kmh", "mph", "kn");
            Set("temp", "c", "f", "k");
            Set("data", "b", "kb", "mb", "gb", "tb", "mbps");
            Set("time", "s", "min", "h", "d", "w");
            Set("area", "cm2", "m2", "km2", "ha");
            Set("volume", "ml", "l", "gal");
            return dict;
        }

        private static readonly SmartCalcResult EmptyCalc = new(false, "", "", "", "", new());

        public static SmartCalcResult EvaluateSmart(string? rawInput)
        {
            if (string.IsNullOrWhiteSpace(rawInput)) return EmptyCalc;
            string input = rawInput.Trim();

            // 1. Programmer base conversion: "<expr> в hex|bin|oct|dec"
            if (TryEvaluateBaseConversion(input, out var baseResult))
                return baseResult;

            // 2. Aspect ratio helper: "16:9 для 1440", "21:9 for 1080p", "16:9 ширина 2560"
            if (TryEvaluateAspectRatio(input, out var aspectResult))
                return aspectResult;

            // 3. Natural-language percentages: "25% от 4800", "15% of 1200"
            if (TryEvaluatePercentOf(input, out var pctResult))
                return pctResult;

            // 4. Currency conversion (explicit "150$ в руб" / "$150 to eur" / standalone "150$" / "5000 руб")
            if (TryEvaluateCurrency(input, out var curResult))
                return curResult;

            // 5. Unit conversion (explicit "100 км/ч в м/с" / "25°C в F" / standalone "256 ГБ")
            if (TryEvaluateUnits(input, out var unitResult))
                return unitResult;

            // 6. Standard / programmer math expression
            if (TryEvaluateMathExpression(input, out double val))
            {
                string formatted = FormatNumber(val);
                string copyVal = FormatNumberPlain(val);
                var secondary = new List<QuickConversionItem>();

                double plus20 = val * 1.2;
                double minus20 = val * 0.8;
                double x12 = val * 12.0;
                secondary.Add(new("+20%", FormatNumber(plus20), FormatNumberPlain(plus20)));
                secondary.Add(new("−20%", FormatNumber(minus20), FormatNumberPlain(minus20)));
                secondary.Add(new("× 12", FormatNumber(x12), FormatNumberPlain(x12)));

                if (IsNearInteger(val) && Math.Abs(val) <= 9e15)
                {
                    long iv = (long)Math.Round(val);
                    string hex = "0x" + iv.ToString("X");
                    secondary.Add(new("HEX", hex, hex));
                    if (iv >= 0 && iv <= 0xFFFF_FFFFL)
                    {
                        string bin = "0b" + Convert.ToString(iv, 2);
                        if (bin.Length <= 22)
                            secondary.Add(new("BIN", bin, bin));
                    }
                }

                return new SmartCalcResult(true, formatted, copyVal, input, "ВЫРАЖЕНИЕ", secondary);
            }

            return EmptyCalc;
        }

        private static bool TryEvaluateBaseConversion(string input, out SmartCalcResult result)
        {
            result = EmptyCalc;
            var m = Regex.Match(input, @"^(.+?)\s+(?:в|to|in|->)\s+(hex|bin|oct|dec|16|2|8|10)$", RegexOptions.IgnoreCase);
            if (!m.Success) return false;

            string exprPart = m.Groups[1].Value.Trim();
            string target = m.Groups[2].Value.Trim().ToLowerInvariant();
            if (!TryEvaluateMathExpression(exprPart, out double val) || !IsNearInteger(val) || Math.Abs(val) > 9e15)
                return false;

            long num = (long)Math.Round(val);
            string hex = "0x" + num.ToString("X");
            string dec = num.ToString("N0", CultureInfo.GetCultureInfo("ru-RU"));
            string oct = "0o" + Convert.ToString(num, 8);
            string bin = "0b" + Convert.ToString(num, 2);

            string primary = target switch
            {
                "hex" or "16" => hex,
                "bin" or "2" => bin,
                "oct" or "8" => oct,
                _ => dec
            };
            string copy = target is "dec" or "10" ? num.ToString(CultureInfo.InvariantCulture) : primary;

            var secondary = new List<QuickConversionItem>
            {
                new("DEC", dec, num.ToString(CultureInfo.InvariantCulture)),
                new("HEX", hex, hex),
                new("OCT", oct, oct),
                new("BIN", bin, bin)
            };

            result = new SmartCalcResult(true, primary, copy, $"{exprPart} → {target.ToUpperInvariant()}", "СИСТЕМЫ СЧИСЛЕНИЯ", secondary);
            return true;
        }

        private static bool TryEvaluateAspectRatio(string input, out SmartCalcResult result)
        {
            result = EmptyCalc;
            var m = Regex.Match(input, @"^(\d+(?:[.,]\d+)?)\s*[:/]\s*(\d+(?:[.,]\d+)?)\s+(?:(?:для|for|под|при|at)\s+(ширина|ширины|width|w|высота|высоты|height|h)?|(ширина|ширины|width|w|высота|высоты|height|h))\s*(\d+(?:[.,]\d+)?)\s*[pр]?$", RegexOptions.IgnoreCase);
            if (!m.Success) return false;

            if (!TryParseNumber(m.Groups[1].Value, out double rw) ||
                !TryParseNumber(m.Groups[2].Value, out double rh) ||
                !TryParseNumber(m.Groups[5].Value, out double side) ||
                rw <= 0 || rh <= 0 || side <= 0)
                return false;

            string axis = (m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value).ToLowerInvariant();
            bool isWidth = axis.StartsWith("ш") || axis.StartsWith("w");

            double w = isWidth ? side : Math.Round(side * rw / rh);
            double h = isWidth ? Math.Round(side * rh / rw) : side;
            string primary = $"{w:0} × {h:0}";
            string copy = $"{w:0}x{h:0}";

            var secondary = new List<QuickConversionItem>();
            foreach (var presetH in new[] { 720, 1080, 1440, 2160 })
            {
                double pw = Math.Round(presetH * rw / rh);
                secondary.Add(new($"{presetH}p", $"{pw:0} × {presetH}", $"{pw:0}x{presetH}"));
            }

            result = new SmartCalcResult(true, primary, copy, $"Соотношение {rw:0.##}:{rh:0.##}", "ПРОПОРЦИИ", secondary);
            return true;
        }

        private static bool TryEvaluatePercentOf(string input, out SmartCalcResult result)
        {
            result = EmptyCalc;
            var m = Regex.Match(input, @"^(.+?)\s*%\s+(?:от|of)\s+(.+)$", RegexOptions.IgnoreCase);
            if (!m.Success) return false;

            if (!TryEvaluateMathExpression(m.Groups[1].Value, out double pct) ||
                !TryEvaluateMathExpression(m.Groups[2].Value, out double total))
                return false;

            double ans = total * (pct / 100.0);
            double plus = total + ans;
            double minus = total - ans;
            var secondary = new List<QuickConversionItem>
            {
                new($"{FormatNumber(total)} + {FormatNumber(pct)}%", FormatNumber(plus), FormatNumberPlain(plus)),
                new($"{FormatNumber(total)} − {FormatNumber(pct)}%", FormatNumber(minus), FormatNumberPlain(minus)),
                new("База (100%)", FormatNumber(total), FormatNumberPlain(total))
            };

            result = new SmartCalcResult(true, FormatNumber(ans), FormatNumberPlain(ans), $"{FormatNumber(pct)}% от {FormatNumber(total)}", "ПРОЦЕНТЫ", secondary);
            return true;
        }

        private static bool TryEvaluateCurrency(string input, out SmartCalcResult result)
        {
            result = EmptyCalc;

            // Pattern A: "<curPrefix><expr> (в|to|in|->) <curTarget>" e.g. "$150 в руб"
            var mPrefixTo = Regex.Match(input, @"^([$€₽₴₸£¥₺₩])\s*(.+?)\s+(?:в|to|in|->)\s+([^\s]+)$", RegexOptions.IgnoreCase);
            if (mPrefixTo.Success &&
                CurrencyAliases.TryGetValue(mPrefixTo.Groups[1].Value, out var srcA) &&
                CurrencyAliases.TryGetValue(mPrefixTo.Groups[3].Value.Trim(), out var dstA) &&
                TryEvaluateMathExpression(mPrefixTo.Groups[2].Value.Trim(), out double amountA))
            {
                result = BuildCurrencyResult(amountA, srcA.Code, dstA.Code);
                return result.HasResult;
            }

            // Pattern B: "<expr> <cur1> (в|to|in|->) <cur2>" e.g. "150 usd в rub" or "150$ в руб"
            var mTo = Regex.Match(input, @"^(.+?)\s*([$€₽₴₸£¥₺₩]|[a-zа-яё.]+)\s+(?:в|to|in|->)\s+([$€₽₴₸£¥₺₩]|[a-zа-яё.]+)$", RegexOptions.IgnoreCase);
            if (mTo.Success &&
                CurrencyAliases.TryGetValue(mTo.Groups[2].Value.Trim(), out var srcB) &&
                CurrencyAliases.TryGetValue(mTo.Groups[3].Value.Trim(), out var dstB) &&
                TryEvaluateMathExpression(mTo.Groups[1].Value.Trim(), out double amountB))
            {
                result = BuildCurrencyResult(amountB, srcB.Code, dstB.Code);
                return result.HasResult;
            }

            // Pattern C: standalone "$150"
            var mPrefixOnly = Regex.Match(input, @"^([$€₽₴₸£¥₺₩])\s*(.+)$");
            if (mPrefixOnly.Success &&
                CurrencyAliases.TryGetValue(mPrefixOnly.Groups[1].Value, out var srcC) &&
                TryEvaluateMathExpression(mPrefixOnly.Groups[2].Value.Trim(), out double amountC))
            {
                string targetC = srcC.Code == "RUB" ? "USD" : "RUB";
                result = BuildCurrencyResult(amountC, srcC.Code, targetC);
                return result.HasResult;
            }

            // Pattern D: standalone "150$" or "5000 руб"
            var mSuffixOnly = Regex.Match(input, @"^(.+?)\s*([$€₽₴₸£¥₺₩]|[a-zа-яё.]+)$", RegexOptions.IgnoreCase);
            if (mSuffixOnly.Success &&
                CurrencyAliases.TryGetValue(mSuffixOnly.Groups[2].Value.Trim(), out var srcD) &&
                TryEvaluateMathExpression(mSuffixOnly.Groups[1].Value.Trim(), out double amountD))
            {
                // Disambiguate single-letter "р" / "e" if it's obviously constant e
                if (string.Equals(mSuffixOnly.Groups[2].Value.Trim(), "e", StringComparison.OrdinalIgnoreCase))
                    return false;
                string targetD = srcD.Code == "RUB" ? "USD" : "RUB";
                result = BuildCurrencyResult(amountD, srcD.Code, targetD);
                return result.HasResult;
            }

            return false;
        }

        private static SmartCalcResult BuildCurrencyResult(double amount, string fromCode, string toCode)
        {
            double fromRate, toRate;
            string sourceLabel;
            lock (RatesLock)
            {
                if (!_usdRates.TryGetValue(fromCode, out fromRate) || !_usdRates.TryGetValue(toCode, out toRate))
                    return EmptyCalc;
                sourceLabel = RatesSourceLabel;
            }

            double inUsd = amount / fromRate;
            double converted = inUsd * toRate;
            string dstSym = GetCurrencySymbol(toCode);
            string srcSym = GetCurrencySymbol(fromCode);
            string primary = $"{FormatNumber(converted, 2)} {dstSym}";
            string subtitle = $"{FormatNumber(amount, 2)} {srcSym} ({fromCode}) → {toCode} · {sourceLabel}";

            var secondary = new List<QuickConversionItem>();
            lock (RatesLock)
            {
                foreach (var cur in TopCurrencies)
                {
                    if (string.Equals(cur, fromCode, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!_usdRates.TryGetValue(cur, out double r)) continue;
                    double v = inUsd * r;
                    secondary.Add(new(cur, $"{FormatNumber(v, 2)} {GetCurrencySymbol(cur)}", FormatNumberPlain(v, 2)));
                    if (secondary.Count >= 6) break;
                }
            }

            return new SmartCalcResult(true, primary, FormatNumberPlain(converted, 2), subtitle, "ВАЛЮТА", secondary);
        }

        private static string GetCurrencySymbol(string code) => code.ToUpperInvariant() switch
        {
            "USD" => "$",
            "RUB" => "₽",
            "EUR" => "€",
            "GBP" => "£",
            "UAH" => "₴",
            "KZT" => "₸",
            "CNY" => "¥",
            "JPY" => "¥",
            "TRY" => "₺",
            "PLN" => "zł",
            "BYN" => "Br",
            "KRW" => "₩",
            _ => code.ToUpperInvariant()
        };

        private static bool TryEvaluateUnits(string input, out SmartCalcResult result)
        {
            result = EmptyCalc;

            // Explicit: "<expr> <u1> (в|to|in|->) <u2>"
            var mTo = Regex.Match(input, @"^(.+?)\s*(°?[a-zа-яё/\\²2""]+)\s+(?:в|to|in|->)\s+(°?[a-zа-яё/\\²2""]+)$", RegexOptions.IgnoreCase);
            if (mTo.Success &&
                UnitAliases.TryGetValue(mTo.Groups[2].Value.Trim(), out var u1) &&
                UnitAliases.TryGetValue(mTo.Groups[3].Value.Trim(), out var u2) &&
                string.Equals(u1.Category, u2.Category, StringComparison.OrdinalIgnoreCase) &&
                TryEvaluateMathExpression(mTo.Groups[1].Value.Trim(), out double val1))
            {
                result = BuildUnitResult(val1, u1, u2);
                return result.HasResult;
            }

            // Standalone: "<expr> <u1>" (avoid swallowing math constant "e")
            var mOnly = Regex.Match(input, @"^(.+?)\s*(°?[a-zа-яё/\\²2""]+)$", RegexOptions.IgnoreCase);
            if (mOnly.Success)
            {
                string unitToken = mOnly.Groups[2].Value.Trim();
                if (unitToken.Length == 1 && (unitToken.Equals("e", StringComparison.OrdinalIgnoreCase) || unitToken.Equals("c", StringComparison.OrdinalIgnoreCase)))
                    return false;

                if (UnitAliases.TryGetValue(unitToken, out var uOnly) &&
                    TryEvaluateMathExpression(mOnly.Groups[1].Value.Trim(), out double valOnly))
                {
                    var target = PickDefaultTargetUnit(uOnly);
                    result = BuildUnitResult(valOnly, uOnly, target);
                    return result.HasResult;
                }
            }

            return false;
        }

        private static UnitDef PickDefaultTargetUnit(UnitDef src)
        {
            return src.Id switch
            {
                "km" => UnitAliases["m"],
                "m" => UnitAliases["cm"],
                "cm" => UnitAliases["in"],
                "mm" => UnitAliases["cm"],
                "in" => UnitAliases["cm"],
                "ft" => UnitAliases["m"],
                "mi" => UnitAliases["km"],
                "yd" => UnitAliases["m"],
                "kg" => UnitAliases["lb"],
                "g" => UnitAliases["kg"],
                "mg" => UnitAliases["g"],
                "t" => UnitAliases["kg"],
                "lb" => UnitAliases["kg"],
                "oz" => UnitAliases["g"],
                "kmh" => UnitAliases["ms"],
                "ms" => UnitAliases["kmh"],
                "mph" => UnitAliases["kmh"],
                "kn" => UnitAliases["kmh"],
                "C" => UnitAliases["f"],
                "F" => UnitAliases["c"],
                "K" => UnitAliases["c"],
                "GB" => UnitAliases["mb"],
                "TB" => UnitAliases["gb"],
                "MB" => UnitAliases["kb"],
                "KB" => UnitAliases["b"],
                "B" => UnitAliases["kb"],
                "bit" => UnitAliases["b"],
                "Mbps" => UnitAliases["gbps"],
                "Gbps" => UnitAliases["mbps"],
                "h" => UnitAliases["min"],
                "min" => UnitAliases["s"],
                "s" => UnitAliases["ms"],
                "d" => UnitAliases["h"],
                "w" => UnitAliases["d"],
                "m2" => UnitAliases["cm2"],
                "km2" => UnitAliases["ha"],
                "ha" => UnitAliases["m2"],
                "cm2" => UnitAliases["m2"],
                "l" => UnitAliases["ml"],
                "ml" => UnitAliases["l"],
                "gal" => UnitAliases["l"],
                _ => src
            };
        }

        private static double ConvertUnitValue(double value, UnitDef from, UnitDef to)
        {
            if (from.IsTemperature && to.IsTemperature)
            {
                double celsius = from.Id switch
                {
                    "C" => value,
                    "F" => (value - 32.0) * 5.0 / 9.0,
                    "K" => value - 273.15,
                    _ => value
                };
                return to.Id switch
                {
                    "C" => celsius,
                    "F" => celsius * 9.0 / 5.0 + 32.0,
                    "K" => celsius + 273.15,
                    _ => celsius
                };
            }

            double inBase = value * from.ToBase;
            return inBase / to.ToBase;
        }

        private static SmartCalcResult BuildUnitResult(double value, UnitDef from, UnitDef to)
        {
            double ans = ConvertUnitValue(value, from, to);
            string primary = $"{FormatNumber(ans)} {to.Display}";
            string subtitle = $"{FormatNumber(value)} {from.Display} → {to.Display}";

            var secondary = new List<QuickConversionItem>();
            if (UnitCategoryDefaults.TryGetValue(from.Category, out var defs))
            {
                foreach (var d in defs)
                {
                    if (string.Equals(d.Id, from.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    double cv = ConvertUnitValue(value, from, d);
                    secondary.Add(new(d.Display, $"{FormatNumber(cv)} {d.Display}", FormatNumberPlain(cv)));
                }
            }

            string catLabel = from.Category switch
            {
                "length" => "ДЛИНА",
                "mass" => "МАССА",
                "speed" => "СКОРОСТЬ",
                "temp" => "ТЕМПЕРАТУРА",
                "data" => "ДАННЫЕ",
                "time" => "ВРЕМЯ",
                "area" => "ПЛОЩАДЬ",
                "volume" => "ОБЪЁМ",
                _ => "КОНВЕРТЕР"
            };

            return new SmartCalcResult(true, primary, FormatNumberPlain(ans), subtitle, catLabel, secondary);
        }

        // ==================== MATH EXPRESSION PARSER ====================

        private static bool TryEvaluateMathExpression(string expr, out double result)
        {
            result = 0;
            if (string.IsNullOrWhiteSpace(expr)) return false;

            string cleaned = expr.Trim()
                .Replace('×', '*')
                .Replace('÷', '/')
                .Replace('−', '-')
                .Replace('–', '-')
                .Replace("π", "pi")
                .Replace("**", "^");

            // Strip spaces inside numbers (e.g., "10 000" -> "10000")
            cleaned = Regex.Replace(cleaned, @"(?<=\d)\s+(?=\d)", "");

            try
            {
                var parser = new MathParser(cleaned);
                double v = parser.Parse();
                if (double.IsNaN(v) || double.IsInfinity(v)) return false;
                result = v;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private sealed class MathParser
        {
            private readonly string _s;
            private int _pos;

            public MathParser(string s) => _s = s;

            public double Parse()
            {
                double val = ParseAddSub();
                SkipWhitespace();
                if (_pos < _s.Length) throw new FormatException("Unexpected trailing token");
                return val;
            }

            private void SkipWhitespace()
            {
                while (_pos < _s.Length && char.IsWhiteSpace(_s[_pos])) _pos++;
            }

            private double ParseAddSub()
            {
                double left = ParseMulDiv();
                while (true)
                {
                    SkipWhitespace();
                    if (_pos >= _s.Length) break;
                    char op = _s[_pos];
                    if (op != '+' && op != '-') break;
                    _pos++;
                    bool rightIsPercent;
                    double right = ParseMulDiv(out rightIsPercent);
                    if (rightIsPercent)
                    {
                        left = op == '+' ? left + (left * right) : left - (left * right);
                    }
                    else
                    {
                        left = op == '+' ? left + right : left - right;
                    }
                }
                return left;
            }

            private double ParseMulDiv() => ParseMulDiv(out _);

            private double ParseMulDiv(out bool isSinglePercent)
            {
                double left = ParseUnary(out isSinglePercent);
                while (true)
                {
                    SkipWhitespace();
                    if (_pos >= _s.Length) break;
                    char op = _s[_pos];
                    if (op == '*' || op == '/')
                    {
                        _pos++;
                        double right = ParseUnary(out _);
                        left = op == '*' ? left * right : left / right;
                        isSinglePercent = false;
                    }
                    else if (op == '(' || char.IsLetter(_s[_pos]))
                    {
                        // Implicit multiplication: 2(3+4) or 2pi
                        double right = ParseUnary(out _);
                        left *= right;
                        isSinglePercent = false;
                    }
                    else
                    {
                        break;
                    }
                }
                return left;
            }

            private double ParseUnary(out bool isPercent)
            {
                SkipWhitespace();
                if (_pos < _s.Length && _s[_pos] == '+')
                {
                    _pos++;
                    return ParseUnary(out isPercent);
                }
                if (_pos < _s.Length && _s[_pos] == '-')
                {
                    _pos++;
                    return -ParseUnary(out isPercent);
                }
                return ParsePower(out isPercent);
            }

            private double ParsePower(out bool isPercent)
            {
                double baseVal = ParsePrimary(out isPercent);
                SkipWhitespace();
                if (_pos < _s.Length && _s[_pos] == '^')
                {
                    _pos++;
                    double exp = ParseUnary(out _);
                    isPercent = false;
                    return Math.Pow(baseVal, exp);
                }
                return baseVal;
            }

            private double ParsePrimary(out bool isPercent)
            {
                isPercent = false;
                SkipWhitespace();
                if (_pos >= _s.Length) throw new FormatException("Unexpected end of expression");

                double value;
                char ch = _s[_pos];

                if (ch == '(')
                {
                    _pos++;
                    value = ParseAddSub();
                    SkipWhitespace();
                    if (_pos >= _s.Length || _s[_pos] != ')') throw new FormatException("Missing ')'");
                    _pos++;
                }
                else if (ch == '0' && _pos + 1 < _s.Length && (_s[_pos + 1] == 'x' || _s[_pos + 1] == 'X'))
                {
                    _pos += 2;
                    int start = _pos;
                    while (_pos < _s.Length && Uri.IsHexDigit(_s[_pos])) _pos++;
                    if (_pos == start) throw new FormatException("Invalid hex literal");
                    value = Convert.ToInt64(_s.Substring(start, _pos - start), 16);
                }
                else if (ch == '0' && _pos + 1 < _s.Length && (_s[_pos + 1] == 'b' || _s[_pos + 1] == 'B'))
                {
                    _pos += 2;
                    int start = _pos;
                    while (_pos < _s.Length && (_s[_pos] == '0' || _s[_pos] == '1')) _pos++;
                    if (_pos == start) throw new FormatException("Invalid bin literal");
                    value = Convert.ToInt64(_s.Substring(start, _pos - start), 2);
                }
                else if (char.IsDigit(ch) || ch == '.' || ch == ',')
                {
                    int start = _pos;
                    bool hasDot = false;
                    while (_pos < _s.Length)
                    {
                        char c = _s[_pos];
                        if (char.IsDigit(c)) _pos++;
                        else if ((c == '.' || c == ',') && !hasDot) { hasDot = true; _pos++; }
                        else break;
                    }
                    string numStr = _s.Substring(start, _pos - start).Replace(',', '.');
                    if (!double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                        throw new FormatException("Invalid number");
                }
                else if (char.IsLetter(ch))
                {
                    int start = _pos;
                    while (_pos < _s.Length && (char.IsLetterOrDigit(_s[_pos]) || _s[_pos] == '_')) _pos++;
                    string ident = _s.Substring(start, _pos - start).ToLowerInvariant();
                    SkipWhitespace();

                    if (_pos < _s.Length && _s[_pos] == '(')
                    {
                        _pos++;
                        var args = new List<double>();
                        SkipWhitespace();
                        if (_pos < _s.Length && _s[_pos] != ')')
                        {
                            while (true)
                            {
                                args.Add(ParseAddSub());
                                SkipWhitespace();
                                if (_pos < _s.Length && (_s[_pos] == ';' || _s[_pos] == ','))
                                {
                                    _pos++;
                                    continue;
                                }
                                break;
                            }
                        }
                        if (_pos >= _s.Length || _s[_pos] != ')') throw new FormatException("Missing ')' after function");
                        _pos++;
                        value = EvalFunction(ident, args);
                    }
                    else
                    {
                        value = ident switch
                        {
                            "pi" => Math.PI,
                            "e" => Math.E,
                            _ => throw new FormatException($"Unknown identifier: {ident}")
                        };
                    }
                }
                else
                {
                    throw new FormatException($"Unexpected char: {ch}");
                }

                SkipWhitespace();
                if (_pos < _s.Length && _s[_pos] == '%')
                {
                    _pos++;
                    value /= 100.0;
                    isPercent = true;
                }
                return value;
            }

            private static double EvalFunction(string name, List<double> args) => name switch
            {
                "sqrt" when args.Count == 1 => Math.Sqrt(args[0]),
                "sin" when args.Count == 1 => Math.Sin(args[0]),
                "cos" when args.Count == 1 => Math.Cos(args[0]),
                "tan" when args.Count == 1 => Math.Tan(args[0]),
                "abs" when args.Count == 1 => Math.Abs(args[0]),
                "round" when args.Count == 1 => Math.Round(args[0]),
                "round" when args.Count == 2 => Math.Round(args[0], (int)args[1]),
                "floor" when args.Count == 1 => Math.Floor(args[0]),
                "ceil" when args.Count == 1 => Math.Ceiling(args[0]),
                "ln" when args.Count == 1 => Math.Log(args[0]),
                "log" when args.Count == 1 => Math.Log10(args[0]),
                "log" when args.Count == 2 => Math.Log(args[0], args[1]),
                "log10" when args.Count == 1 => Math.Log10(args[0]),
                "pow" when args.Count == 2 => Math.Pow(args[0], args[1]),
                "min" when args.Count >= 1 => args.Min(),
                "max" when args.Count >= 1 => args.Max(),
                _ => throw new FormatException($"Unsupported function: {name}")
            };
        }

        private static bool TryParseNumber(string s, out double value) =>
            double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        private static bool IsNearInteger(double value) =>
            Math.Abs(value - Math.Round(value)) < 1e-9;

        public static string FormatNumber(double value, int maxDecimals = 6)
        {
            if (Math.Abs(value) < 1e-12) return "0";
            if (Math.Abs(value) >= 1e12 || (Math.Abs(value) < 1e-6 && Math.Abs(value) > 0))
                return value.ToString("0.####E+0", CultureInfo.InvariantCulture);

            double rounded = Math.Round(value, maxDecimals);
            var ru = CultureInfo.GetCultureInfo("ru-RU");
            if (IsNearInteger(rounded) && Math.Abs(rounded) < 1e15)
                return ((long)Math.Round(rounded)).ToString("#,##0", ru);

            string fmt = maxDecimals <= 2 ? "#,##0.00" : "#,##0.######";
            return rounded.ToString(fmt, ru);
        }

        public static string FormatNumberPlain(double value, int maxDecimals = 6)
        {
            if (Math.Abs(value) < 1e-12) return "0";
            double rounded = Math.Round(value, maxDecimals);
            if (IsNearInteger(rounded) && Math.Abs(rounded) < 1e15)
                return ((long)Math.Round(rounded)).ToString(CultureInfo.InvariantCulture);

            string fmt = maxDecimals <= 2 ? "0.##" : "0.######";
            return rounded.ToString(fmt, CultureInfo.InvariantCulture);
        }
    }
}
