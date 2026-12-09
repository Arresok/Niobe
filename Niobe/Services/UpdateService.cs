using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace Niobe.Services
{
    public sealed record UpdateCheckResult(
        bool UpdateAvailable,
        string CurrentVersion,
        string LatestVersion,
        string ReleaseNotes,
        string? DownloadUrl,
        string? AssetName,
        bool IsZipPackage,
        string? ExpectedSha256,
        string? Error);

    public static class UpdateService
    {
        private const string LatestReleaseApi = "https://api.github.com/repos/Arresok/Niobe/releases/latest";

        private static readonly HttpClient Http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Niobe-Updater/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        public static string GetCurrentVersionString()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if (!string.IsNullOrWhiteSpace(info))
                {
                    return NormalizeVersion(info);
                }

                var ver = asm.GetName().Version;
                if (ver != null)
                {
                    return $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
                }
            }
            catch { }

            return "1.5.0";
        }

        public static async Task<UpdateCheckResult> CheckForUpdateAsync()
        {
            string current = GetCurrentVersionString();
            try
            {
                using var resp = await Http.GetAsync(LatestReleaseApi).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.NotFound)
                {
                    return new UpdateCheckResult(false, current, current, "", null, null, false, null, "Опубликованных релизов пока нет");
                }
                if (!resp.IsSuccessStatusCode)
                {
                    return new UpdateCheckResult(false, current, current, "", null, null, false, null, $"GitHub HTTP {(int)resp.StatusCode}");
                }

                string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? "" : "";
                string latest = NormalizeVersion(tagName);
                string notes = root.TryGetProperty("body", out var bodyProp) ? (bodyProp.GetString() ?? "").Trim() : "";

                if (string.IsNullOrEmpty(latest) || CompareSemVer(latest, current) <= 0)
                {
                    return new UpdateCheckResult(false, current, string.IsNullOrEmpty(latest) ? current : latest, notes, null, null, false, null, null);
                }

                bool preferZip = File.Exists(Path.Combine(AppContext.BaseDirectory, "Niobe.dll"));
                string? zipUrl = null;
                string? zipName = null;
                string? exeUrl = null;
                string? exeName = null;
                string? checksumsUrl = null;

                if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assetsProp.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? "" : "";
                        string dlUrl = asset.TryGetProperty("browser_download_url", out var uProp) ? uProp.GetString() ?? "" : "";
                        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dlUrl)) continue;

                        if (name.Equals("checksums.txt", StringComparison.OrdinalIgnoreCase))
                        {
                            checksumsUrl = dlUrl;
                        }
                        else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                                 name.Contains("win", StringComparison.OrdinalIgnoreCase))
                        {
                            zipUrl = dlUrl;
                            zipName = name;
                        }
                        else if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            exeUrl = dlUrl;
                            exeName = name;
                        }
                    }
                }

                string? chosenUrl = preferZip ? (zipUrl ?? exeUrl) : (exeUrl ?? zipUrl);
                string? chosenName = preferZip ? (zipName ?? exeName) : (exeName ?? zipName);
                bool isZip = chosenName != null && chosenName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

                if (string.IsNullOrEmpty(chosenUrl) || string.IsNullOrEmpty(chosenName))
                {
                    return new UpdateCheckResult(false, current, latest, notes, null, null, false, null, $"В релизе v{latest} не найден файл для Windows");
                }

                string? expectedSha = await FetchExpectedSha256Async(checksumsUrl, chosenName).ConfigureAwait(false);
                return new UpdateCheckResult(true, current, latest, notes, chosenUrl, chosenName, isZip, expectedSha, null);
            }
            catch (Exception ex)
            {
                string msg = ex.InnerException?.Message ?? ex.Message;
                return new UpdateCheckResult(false, current, current, "", null, null, false, null, msg.Length > 80 ? msg[..80] + "…" : msg);
            }
        }

        public static async Task<string?> DownloadAndApplyUpdateAsync(
            UpdateCheckResult update,
            Action<double>? onProgress = null,
            Action<string>? onStage = null)
        {
            if (string.IsNullOrWhiteSpace(update.DownloadUrl) || string.IsNullOrWhiteSpace(update.AssetName))
            {
                return "Ссылка на обновление отсутствует";
            }

            string workDir = Path.Combine(Path.GetTempPath(), "NiobeUpdate");
            try
            {
                if (Directory.Exists(workDir))
                {
                    Directory.Delete(workDir, recursive: true);
                }
            }
            catch { }
            Directory.CreateDirectory(workDir);

            string downloadPath = Path.Combine(workDir, update.AssetName);
            string tempDownloadPath = downloadPath + ".part";

            try
            {
                onStage?.Invoke("Скачивание обновления...");
                using var resp = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    return $"Ошибка загрузки: HTTP {(int)resp.StatusCode}";
                }

                long total = resp.Content.Headers.ContentLength ?? -1L;
                long received = 0;
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[64 * 1024];

                await using (var remoteStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                await using (var localFs = new FileStream(tempDownloadPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                {
                    while (true)
                    {
                        int read = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
                        if (read <= 0) break;

                        sha.AppendData(buffer, 0, read);
                        await localFs.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                        received += read;

                        if (total > 0)
                        {
                            onProgress?.Invoke(Math.Clamp((double)received / total, 0.0, 1.0));
                        }
                    }
                }

                string actualSha = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(update.ExpectedSha256) &&
                    !string.Equals(actualSha, update.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(tempDownloadPath); } catch { }
                    return "Контрольная сумма SHA-256 не совпала";
                }

                File.Move(tempDownloadPath, downloadPath, overwrite: true);
                onProgress?.Invoke(1.0);
                onStage?.Invoke("Применение обновления и перезапуск...");

                string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Niobe.exe");
                string installDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
                int pid = Environment.ProcessId;

                string scriptPath = Path.Combine(workDir, "apply_update.ps1");
                string ps = BuildUpdaterScript(pid, downloadPath, exePath, installDir, workDir, update.IsZipPackage);
                await File.WriteAllTextAsync(scriptPath, ps, new UTF8Encoding(false)).ConfigureAwait(false);

                Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });

                await Application.Current.Dispatcher.InvokeAsync(() => Application.Current.Shutdown());
                return null;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tempDownloadPath)) File.Delete(tempDownloadPath); } catch { }
                return ex.InnerException?.Message ?? ex.Message;
            }
        }

        private static string BuildUpdaterScript(
            int pid,
            string downloadPath,
            string exePath,
            string installDir,
            string workDir,
            bool isZipPackage)
        {
            static string Esc(string s) => s.Replace("'", "''");

            var sb = new StringBuilder();
            sb.AppendLine($"$targetPid = {pid}");
            sb.AppendLine($"$downloaded = '{Esc(downloadPath)}'");
            sb.AppendLine($"$exePath = '{Esc(exePath)}'");
            sb.AppendLine($"$installDir = '{Esc(installDir)}'");
            sb.AppendLine($"$workDir = '{Esc(workDir)}'");
            sb.AppendLine("for ($i = 0; $i -lt 75; $i++) {");
            sb.AppendLine("    if (-not (Get-Process -Id $targetPid -ErrorAction SilentlyContinue)) { break }");
            sb.AppendLine("    Start-Sleep -Milliseconds 200");
            sb.AppendLine("}");
            sb.AppendLine("Start-Sleep -Milliseconds 350");
            sb.AppendLine("try {");
            if (isZipPackage)
            {
                sb.AppendLine("    Expand-Archive -LiteralPath $downloaded -DestinationPath $installDir -Force");
            }
            else
            {
                sb.AppendLine("    Copy-Item -LiteralPath $downloaded -Destination $exePath -Force");
            }
            sb.AppendLine("} catch {");
            sb.AppendLine("    Start-Sleep -Milliseconds 800");
            if (isZipPackage)
            {
                sb.AppendLine("    Expand-Archive -LiteralPath $downloaded -DestinationPath $installDir -Force");
            }
            else
            {
                sb.AppendLine("    Copy-Item -LiteralPath $downloaded -Destination $exePath -Force");
            }
            sb.AppendLine("}");
            sb.AppendLine("Start-Process -FilePath $exePath");
            sb.AppendLine("Start-Sleep -Seconds 2");
            sb.AppendLine("Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue");
            return sb.ToString();
        }

        private static async Task<string?> FetchExpectedSha256Async(string? checksumsUrl, string assetName)
        {
            if (string.IsNullOrWhiteSpace(checksumsUrl)) return null;
            try
            {
                string raw = await Http.GetStringAsync(checksumsUrl).ConfigureAwait(false);
                foreach (string line in raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2)
                    {
                        string file = Path.GetFileName(parts[^1]);
                        if (string.Equals(file, assetName, StringComparison.OrdinalIgnoreCase))
                        {
                            return parts[0].Trim();
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        private static string NormalizeVersion(string raw)
        {
            string s = (raw ?? string.Empty).Trim().TrimStart('v', 'V');
            int plusIdx = s.IndexOf('+');
            if (plusIdx >= 0) s = s[..plusIdx];
            int dashIdx = s.IndexOf('-');
            if (dashIdx >= 0) s = s[..dashIdx];
            return s.Trim();
        }

        private static int CompareSemVer(string a, string b)
        {
            int[] pa = a.Split('.').Select(p => int.TryParse(p, out int n) ? n : 0).ToArray();
            int[] pb = b.Split('.').Select(p => int.TryParse(p, out int n) ? n : 0).ToArray();
            int len = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < len; i++)
            {
                int va = i < pa.Length ? pa[i] : 0;
                int vb = i < pb.Length ? pb[i] : 0;
                if (va != vb) return va.CompareTo(vb);
            }
            return 0;
        }
    }
}
