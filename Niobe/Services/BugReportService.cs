using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Niobe.Native;

namespace Niobe.Services
{
    public sealed class BugReportPayload
    {
        [JsonPropertyName("category")]
        public string Category { get; set; } = "Баг";

        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;

        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("contact")]
        public string Contact { get; set; } = string.Empty;

        [JsonPropertyName("appVersion")]
        public string AppVersion { get; set; } = string.Empty;

        [JsonPropertyName("osVersion")]
        public string OsVersion { get; set; } = string.Empty;

        [JsonPropertyName("diagnostics")]
        public string Diagnostics { get; set; } = string.Empty;

        [JsonPropertyName("errorLog")]
        public string ErrorLog { get; set; } = string.Empty;

        [JsonPropertyName("screenshotBase64")]
        public string ScreenshotBase64 { get; set; } = string.Empty;
    }

    public sealed record BugReportResult(bool Success, string Message);

    public static class BugReportService
    {
        // Вставьте сюда URL развёрнутого Cloudflare Worker (см. bug-report-worker/README.md),
        // например: "https://niobe-bug-report.yourname.workers.dev"
        public const string DefaultEndpointUrl = "https://niobe-bug-report.arres.workers.dev";

        private static readonly HttpClient Http = new()
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        public static string GetEndpointUrl()
        {
            string? envUrl = Environment.GetEnvironmentVariable("NIOBE_BUG_REPORT_URL");
            if (!string.IsNullOrWhiteSpace(envUrl))
            {
                return envUrl.Trim();
            }
            return DefaultEndpointUrl.Trim();
        }

        public static string BuildDiagnosticsSummary(NiobeSettings settings, bool syncConnected, bool vpnConnected)
        {
            var sb = new StringBuilder();
            string ver = UpdateService.GetCurrentVersionString();
            sb.AppendLine($"App: Niobe v{ver}");
            sb.AppendLine($"OS: {Environment.OSVersion.VersionString} (x64={Environment.Is64BitOperatingSystem})");
            sb.AppendLine($"Theme: {settings.ThemePreset} | Opacity: {Math.Round(settings.PanelOpacity * 100)}%");
            sb.AppendLine($"PillMode: DesktopOnly={settings.DesktopOnlyPillMode}, Fullscreen={settings.FullscreenMode}, Monitor={settings.MonitorIndex}");
            sb.AppendLine($"Modules: Sync={(syncConnected ? "Online" : "Offline")}, VPN={(vpnConnected ? "Connected" : "Off")}");

            try
            {
                var monitors = Win32.GetMonitors();
                if (monitors.Count > 0)
                {
                    sb.Append($"Monitors ({monitors.Count}): ");
                    for (int i = 0; i < monitors.Count; i++)
                    {
                        var m = monitors[i];
                        if (i > 0) sb.Append(", ");
                        sb.Append($"{m.Bounds.Width}x{m.Bounds.Height}{(m.IsPrimary ? "*" : "")}");
                    }
                    sb.AppendLine();
                }
            }
            catch { }

            return sb.ToString().TrimEnd();
        }

        public static string ReadRecentErrorLog(int maxChars = 12000)
        {
            try
            {
                string logPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Niobe",
                    "error.log");

                if (!File.Exists(logPath)) return string.Empty;

                using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs, Encoding.UTF8);
                string full = reader.ReadToEnd();
                if (string.IsNullOrWhiteSpace(full)) return string.Empty;

                if (full.Length > maxChars)
                    full = "... [truncated] ...\r\n" + full.Substring(full.Length - maxChars);

                // Sanitize local Windows username from stack trace paths before sending
                return System.Text.RegularExpressions.Regex.Replace(
                    full,
                    @"[A-Za-z]:\\Users\\[^\\\r\n""]+",
                    @"C:\Users\<user>",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }
            catch
            {
                return string.Empty;
            }
        }

        public static BitmapSource? CaptureMonitorScreenshot(int monitorIndex)
        {
            try
            {
                var monitors = Win32.GetMonitors();
                if (monitors.Count == 0) return null;

                Win32.MonitorDisplayInfo? target = null;
                if (monitorIndex > 0 && monitorIndex <= monitors.Count)
                {
                    target = monitors[monitorIndex - 1];
                }
                target ??= monitors.Find(m => m.IsPrimary) ?? monitors[0];

                int left = target.Bounds.Left;
                int top = target.Bounds.Top;
                int width = target.Bounds.Width;
                int height = target.Bounds.Height;
                if (width <= 0 || height <= 0) return null;

                using var screenBmp = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = System.Drawing.Graphics.FromImage(screenBmp))
                {
                    g.CopyFromScreen(left, top, 0, 0, new System.Drawing.Size(width, height), System.Drawing.CopyPixelOperation.SourceCopy);
                }

                IntPtr hBitmap = screenBmp.GetHbitmap();
                try
                {
                    var bmp = Imaging.CreateBitmapSourceFromHBitmap(
                        hBitmap,
                        IntPtr.Zero,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();
                    return bmp;
                }
                finally
                {
                    Win32.DeleteObject(hBitmap);
                }
            }
            catch
            {
                return null;
            }
        }

        public static string EncodeScreenshotToBase64(BitmapSource source)
        {
            BitmapSource prepared = source;
            if (prepared.PixelWidth > 1600)
            {
                double scale = 1600.0 / prepared.PixelWidth;
                var scaled = new TransformedBitmap(prepared, new ScaleTransform(scale, scale));
                scaled.Freeze();
                prepared = scaled;
            }

            var encoder = new JpegBitmapEncoder { QualityLevel = 82 };
            encoder.Frames.Add(BitmapFrame.Create(prepared));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return Convert.ToBase64String(ms.ToArray());
        }

        public static string FormatPlainTextReport(BugReportPayload payload)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[Niobe Bug Report] Категория: {payload.Category}");
            if (!string.IsNullOrWhiteSpace(payload.Title))
                sb.AppendLine($"Заголовок: {payload.Title}");
            if (!string.IsNullOrWhiteSpace(payload.Description))
            {
                sb.AppendLine("Описание:");
                sb.AppendLine(payload.Description);
            }
            if (!string.IsNullOrWhiteSpace(payload.Contact))
                sb.AppendLine($"Контакт: {payload.Contact}");
            if (!string.IsNullOrWhiteSpace(payload.Diagnostics))
            {
                sb.AppendLine();
                sb.AppendLine("--- Диагностика ---");
                sb.AppendLine(payload.Diagnostics);
            }
            if (!string.IsNullOrWhiteSpace(payload.ErrorLog))
            {
                sb.AppendLine();
                sb.AppendLine("--- error.log ---");
                sb.AppendLine(payload.ErrorLog);
            }
            return sb.ToString().TrimEnd();
        }

        public static async Task<BugReportResult> SendReportAsync(BugReportPayload payload, CancellationToken ct = default)
        {
            string endpoint = GetEndpointUrl();
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                return new BugReportResult(
                    false,
                    "URL Cloudflare Worker ещё не указан в BugReportService.cs. Вы можете скопировать отчёт или настроить Worker (см. bug-report-worker/README.md).");
            }

            try
            {
                string json = JsonSerializer.Serialize(payload);
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
                req.Headers.Add("X-Niobe-Client", "NiobeDesktop");
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");

                using var res = await Http.SendAsync(req, ct).ConfigureAwait(false);
                string body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                bool? ok = null;
                string? err = null;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("ok", out var okProp) &&
                        (okProp.ValueKind == JsonValueKind.True || okProp.ValueKind == JsonValueKind.False))
                    {
                        ok = okProp.GetBoolean();
                    }
                    if (doc.RootElement.TryGetProperty("error", out var errProp) &&
                        errProp.ValueKind == JsonValueKind.String)
                    {
                        err = errProp.GetString();
                    }
                }
                catch { }

                if (res.IsSuccessStatusCode && ok != false)
                {
                    return new BugReportResult(true, "Отчёт отправлен! Спасибо за помощь в улучшении Niobe.");
                }

                string msg = !string.IsNullOrWhiteSpace(err)
                    ? err!
                    : $"Ошибка сервера ({(int)res.StatusCode})";
                return new BugReportResult(false, msg);
            }
            catch (TaskCanceledException)
            {
                return new BugReportResult(false, "Таймаут отправки отчёта. Проверьте соединение или скопируйте отчёт.");
            }
            catch (Exception ex)
            {
                return new BugReportResult(false, $"Не удалось отправить отчёт: {ex.Message}");
            }
        }
    }
}
