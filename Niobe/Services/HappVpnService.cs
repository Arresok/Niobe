using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Niobe.Helpers;

namespace Niobe.Services
{
    public class HappServerProfile
    {
        public int Index { get; set; }
        public string Name { get; set; } = "";
        public string Flag { get; set; } = "";
        public string Host { get; set; } = "";
        public int Port { get; set; } = 443;
        public int PingMs { get; set; } = 0;
        public bool IsSelected { get; set; } = false;
    }

    public class HappVpnService : IDisposable
    {
        public const string OfficialDownloadUrl = "https://www.happ.su/";

        private static HappVpnService? _instance;
        public static HappVpnService Instance => _instance ??= new HappVpnService();

        private static readonly HttpClient SharedHttpClient = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            return new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(12)
            };
        }

        private readonly System.Threading.Timer _statusTimer;
        private bool _isDisposed;
        private bool _isChecking;
        private string _customExePath = "";
        private string _subscriptionUrl = "";

        public event Action<bool, HappServerProfile?>? VpnStateChanged;
        public event Action<List<HappServerProfile>>? ServersUpdated;
        public event Action<string>? ErrorOccurred;
        public event Action<bool>? RefreshCompleted;
        public event Action<bool>? InstallationStateChanged;

        public bool IsConnected { get; private set; }
        public bool IsConnecting { get; private set; }
        public HappServerProfile? SelectedServer { get; private set; }
        public List<HappServerProfile> Servers { get; private set; } = new();

        public string? ResolvedHappPath => ResolveHappExePath();
        public bool IsHappInstalled => !string.IsNullOrEmpty(ResolveHappExePath());

        private DateTime _lastErrorCheckTime = DateTime.MinValue;
        private string? _lastReportedError;

        private static readonly (string Keyword, string Code)[] CountryKeywords = new[]
        {
            ("латви", "LV"), ("latvia", "LV"), ("riga", "LV"), ("рига", "LV"),
            ("нидерланд", "NL"), ("голлан", "NL"), ("netherland", "NL"), ("amsterdam", "NL"), ("амстердам", "NL"), ("holland", "NL"),
            ("швец", "SE"), ("sweden", "SE"), ("stockholm", "SE"), ("стокгольм", "SE"),
            ("герман", "DE"), ("фрг", "DE"), ("german", "DE"), ("frankfurt", "DE"), ("франкфурт", "DE"), ("berlin", "DE"), ("берлин", "DE"), ("munich", "DE"),
            ("финлянд", "FI"), ("finland", "FI"), ("helsinki", "FI"), ("хельсинки", "FI"),
            ("польш", "PL"), ("poland", "PL"), ("warsaw", "PL"), ("варшав", "PL"),
            ("турц", "TR"), ("turkey", "TR"), ("türkiye", "TR"), ("istanbul", "TR"), ("стамбул", "TR"),
            ("великобрит", "GB"), ("англ", "GB"), ("британ", "GB"), ("united kingdom", "GB"), ("britain", "GB"), ("london", "GB"), ("лондон", "GB"), ("uk ", "GB"),
            ("франц", "FR"), ("france", "FR"), ("paris", "FR"), ("париж", "FR"),
            ("сша", "US"), ("америк", "US"), ("штат", "US"), ("united states", "US"), ("usa", "US"), ("new york", "US"), ("los angeles", "US"), ("miami", "US"), ("dallas", "US"), ("chicago", "US"), ("ashburn", "US"),
            ("япон", "JP"), ("japan", "JP"), ("tokyo", "JP"), ("токио", "JP"),
            ("сингапур", "SG"), ("singapore", "SG"),
            ("швейцар", "CH"), ("switzerland", "CH"), ("zurich", "CH"), ("цюрих", "CH"),
            ("канад", "CA"), ("canada", "CA"), ("toronto", "CA"), ("торонто", "CA"),
            ("эстон", "EE"), ("estonia", "EE"), ("tallinn", "EE"), ("таллин", "EE"),
            ("литв", "LT"), ("lithuania", "LT"), ("vilnius", "LT"), ("вильнюс", "LT"),
            ("чехи", "CZ"), ("czech", "CZ"), ("prague", "CZ"), ("прага", "CZ"),
            ("австри", "AT"), ("austria", "AT"), ("vienna", "AT"), ("вена", "AT"),
            ("казахст", "KZ"), ("kazakhstan", "KZ"), ("almaty", "KZ"), ("алматы", "KZ"), ("astana", "KZ"),
            ("украин", "UA"), ("ukraine", "UA"), ("kyiv", "UA"), ("киев", "UA"),
            ("росси", "RU"), ("russia", "RU"), ("moscow", "RU"), ("москв", "RU"),
            ("испан", "ES"), ("spain", "ES"), ("madrid", "ES"),
            ("итал", "IT"), ("italy", "IT"), ("milan", "IT"), ("rome", "IT"),
            ("норвег", "NO"), ("norway", "NO"), ("oslo", "NO"),
            ("дан", "DK"), ("denmark", "DK"), ("copenhagen", "DK"),
            ("ирланд", "IE"), ("ireland", "IE"), ("dublin", "IE"),
            ("коре", "KR"), ("korea", "KR"), ("seoul", "KR"),
            ("гонконг", "HK"), ("hong kong", "HK"),
            ("оаэ", "AE"), ("dubai", "AE"), ("дубай", "AE"), ("uae", "AE"),
            ("израил", "IL"), ("israel", "IL"),
            ("молдов", "MD"), ("moldova", "MD"),
            ("белар", "BY"), ("belarus", "BY"),
            ("румын", "RO"), ("romania", "RO"),
            ("венгр", "HU"), ("hungary", "HU"),
            ("болгар", "BG"), ("bulgaria", "BG"),
            ("серб", "RS"), ("serbia", "RS"),
            ("армен", "AM"), ("armenia", "AM"),
            ("груз", "GE"), ("georgia", "GE")
        };

        public HappVpnService()
        {
            _statusTimer = new System.Threading.Timer(CheckStatusTick, null, 1200, 2000);
            _ = EnsureHappHiddenAsync();
        }

        public void Configure(string? exePath, string? subscriptionUrl, List<HappServerConfig>? savedServers)
        {
            _customExePath = (exePath ?? "").Trim();
            _subscriptionUrl = (subscriptionUrl ?? "").Trim();

            var list = new List<HappServerProfile>();
            if (savedServers != null && savedServers.Count > 0)
            {
                for (int i = 0; i < savedServers.Count; i++)
                {
                    var cfg = savedServers[i];
                    if (cfg == null) continue;
                    string cleanName = CleanServerDisplayName(cfg.Name);
                    if (string.IsNullOrEmpty(cleanName)) cleanName = cfg.Host;
                    if (string.IsNullOrEmpty(cleanName)) continue;

                    string flag = DetectCountryCode(cfg.Name, cfg.Flag);
                    list.Add(new HappServerProfile
                    {
                        Index = list.Count,
                        Name = cleanName,
                        Flag = flag,
                        Host = (cfg.Host ?? "").Trim(),
                        Port = (cfg.Port >= 1 && cfg.Port <= 65535) ? cfg.Port : 443,
                        PingMs = 0,
                        IsSelected = false
                    });
                }
            }

            if (list.Count == 0)
            {
                var regServer = ReadFallbackServerFromRegistry();
                if (regServer != null)
                {
                    list.Add(regServer);
                }
            }

            Servers = list;
            ReadSelectedServerFromRegistry();

            if (Servers.Count > 0 && SelectedServer == null)
            {
                Servers[0].IsSelected = true;
                SelectedServer = Servers[0];
            }

            InstallationStateChanged?.Invoke(IsHappInstalled);
            ServersUpdated?.Invoke(Servers);
            VpnStateChanged?.Invoke(IsConnected, SelectedServer);
            _ = UpdatePingsAsync();
        }

        public string? ResolveHappExePath()
        {
            if (!string.IsNullOrWhiteSpace(_customExePath) && File.Exists(_customExePath))
                return _customExePath;

            // 1. Currently running Happ process
            Process[] procs = Process.GetProcessesByName("Happ");
            try
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    try
                    {
                        string? modPath = procs[i].MainModule?.FileName;
                        if (!string.IsNullOrEmpty(modPath) && File.Exists(modPath))
                            return modPath;
                    }
                    catch { }
                }
            }
            finally
            {
                for (int i = 0; i < procs.Length; i++)
                    procs[i].Dispose();
            }

            // 2. URI handler HKCR\happ\shell\open\command
            try
            {
                using var cmdKey = Registry.ClassesRoot.OpenSubKey(@"happ\shell\open\command");
                string? cmd = cmdKey?.GetValue(null) as string;
                string? parsed = ExtractExeFromCommand(cmd);
                if (!string.IsNullOrEmpty(parsed) && File.Exists(parsed))
                    return parsed;
            }
            catch { }

            // 3. Registry Uninstall keys
            string[] uninstallRoots =
            {
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
                @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            foreach (var rootHive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (var rootPath in uninstallRoots)
                {
                    try
                    {
                        using var rootKey = rootHive.OpenSubKey(rootPath);
                        if (rootKey == null) continue;
                        foreach (string subName in rootKey.GetSubKeyNames())
                        {
                            try
                            {
                                using var sub = rootKey.OpenSubKey(subName);
                                string? dispName = sub?.GetValue("DisplayName") as string;
                                if (string.IsNullOrEmpty(dispName) ||
                                    !dispName.Contains("Happ", StringComparison.OrdinalIgnoreCase))
                                {
                                    continue;
                                }

                                string? installLoc = sub?.GetValue("InstallLocation") as string;
                                if (!string.IsNullOrWhiteSpace(installLoc))
                                {
                                    string candidate = Path.Combine(installLoc.Trim().Trim('"'), "Happ.exe");
                                    if (File.Exists(candidate)) return candidate;
                                }

                                string? icon = ExtractExeFromCommand(sub?.GetValue("DisplayIcon") as string);
                                if (!string.IsNullOrEmpty(icon) && File.Exists(icon))
                                    return icon;
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }

            // 4. Fallback standard directories
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            string[] fallbacks =
            {
                Path.Combine(programFiles, "FlyFrogLLC", "Happ", "Happ.exe"),
                Path.Combine(programFilesX86, "FlyFrogLLC", "Happ", "Happ.exe"),
                Path.Combine(localAppData, "Programs", "Happ", "Happ.exe"),
                Path.Combine(localAppData, "Happ", "Happ.exe")
            };

            foreach (string path in fallbacks)
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    return path;
            }

            return null;
        }

        private static string? ExtractExeFromCommand(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = raw.Trim();
            if (s.StartsWith('"'))
            {
                int endQuote = s.IndexOf('"', 1);
                if (endQuote > 1)
                    return s.Substring(1, endQuote - 1);
            }
            int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx >= 0)
            {
                return s.Substring(0, exeIdx + 4).Trim('"');
            }
            return null;
        }

        private async Task EnsureHappHiddenAsync()
        {
            await Task.Run(() =>
            {
                try
                {
                    var (_, mainHwnd) = FindHappWindows();
                    if (mainHwnd != IntPtr.Zero)
                    {
                        PrepareHappMainWindow(mainHwnd);
                    }
                }
                catch { }
            });
        }

        public static void PrepareHappMainWindow(IntPtr mainHwnd)
        {
            if (mainHwnd == IntPtr.Zero) return;
            try
            {
                // Dismiss conflict dialog if any
                Niobe.Native.Win32.PostMessage(mainHwnd, Niobe.Native.Win32.WM_KEYDOWN, (IntPtr)Niobe.Native.Win32.VK_ESCAPE, IntPtr.Zero);
                Niobe.Native.Win32.PostMessage(mainHwnd, Niobe.Native.Win32.WM_KEYDOWN + 1, (IntPtr)Niobe.Native.Win32.VK_ESCAPE, IntPtr.Zero);

                // Set WS_EX_LAYERED | WS_EX_TOOLWINDOW with alpha = 1 (100% invisible, no taskbar button)
                int exStyle = Niobe.Native.Win32.GetWindowLong(mainHwnd, Niobe.Native.Win32.GWL_EXSTYLE);
                Niobe.Native.Win32.SetWindowLong(mainHwnd, Niobe.Native.Win32.GWL_EXSTYLE, exStyle | Niobe.Native.Win32.WS_EX_LAYERED | Niobe.Native.Win32.WS_EX_TOOLWINDOW);
                Niobe.Native.Win32.SetLayeredWindowAttributes(mainHwnd, 0, 1, Niobe.Native.Win32.LWA_ALPHA);

                if (Niobe.Native.Win32.IsWindowVisible(mainHwnd))
                {
                    Niobe.Native.Win32.ShowWindow(mainHwnd, Niobe.Native.Win32.SW_HIDE);
                }
            }
            catch { }
        }

        public async Task<bool> OpenHappWindowAsync()
        {
            string? happPath = ResolveHappExePath();
            if (string.IsNullOrEmpty(happPath)) return false;

            var (_, existingMain) = FindHappWindows();
            if (existingMain == IntPtr.Zero)
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = happPath,
                        WorkingDirectory = Path.GetDirectoryName(happPath) ?? "",
                        UseShellExecute = true
                    });
                }
                catch
                {
                    return false;
                }

                for (int i = 0; i < 30; i++)
                {
                    await Task.Delay(200);
                    (_, existingMain) = FindHappWindows();
                    if (existingMain != IntPtr.Zero) break;
                }
            }

            if (existingMain != IntPtr.Zero)
            {
                try
                {
                    int exStyle = Niobe.Native.Win32.GetWindowLong(existingMain, Niobe.Native.Win32.GWL_EXSTYLE);
                    exStyle &= ~Niobe.Native.Win32.WS_EX_TOOLWINDOW;
                    Niobe.Native.Win32.SetWindowLong(existingMain, Niobe.Native.Win32.GWL_EXSTYLE, exStyle | Niobe.Native.Win32.WS_EX_LAYERED);
                    Niobe.Native.Win32.SetLayeredWindowAttributes(existingMain, 0, 255, Niobe.Native.Win32.LWA_ALPHA);
                    Niobe.Native.Win32.ShowWindow(existingMain, Niobe.Native.Win32.SW_RESTORE);
                    Niobe.Native.Win32.SetForegroundWindow(existingMain);
                    return true;
                }
                catch { }
            }

            return false;
        }

        public static bool OpenSubscriptionInHapp(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            try
            {
                string deepLink = $"happ://add/{url.Trim()}";
                Process.Start(new ProcessStartInfo
                {
                    FileName = deepLink,
                    UseShellExecute = true
                });
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static async Task<(List<HappServerConfig> Servers, string? Error)> ImportSubscriptionAsync(string url)
        {
            var empty = new List<HappServerConfig>();
            if (string.IsNullOrWhiteSpace(url))
                return (empty, "Введите URL подписки");

            url = url.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? subUri) ||
                (subUri.Scheme != Uri.UriSchemeHttp && subUri.Scheme != Uri.UriSchemeHttps))
            {
                return (empty, "Некорректная ссылка (нужен http:// или https://)");
            }

            string[] userAgents = { "Happ/4.6.1", "HiddifyNext/2.0.5", "v2rayNG/1.8.23" };
            string? lastError = null;
            bool gotAnyBody = false;

            foreach (string ua in userAgents)
            {
                var (body, fetchErr) = await FetchSubscriptionBodyAsync(subUri, ua);
                if (!string.IsNullOrEmpty(fetchErr))
                {
                    lastError ??= fetchErr;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(body))
                    continue;

                gotAnyBody = true;
                var parsed = ParseSubscriptionPayload(body);
                if (parsed.Count > 0)
                {
                    return (parsed, null);
                }
            }

            if (!gotAnyBody && !string.IsNullOrEmpty(lastError))
                return (empty, lastError);

            return (empty, gotAnyBody
                ? "Не найдено поддерживаемых серверов в подписке"
                : "Подписка вернула пустой ответ");
        }

        private static async Task<(string? Body, string? Error)> FetchSubscriptionBodyAsync(Uri subUri, string userAgent)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, subUri);
                req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                using var response = await SharedHttpClient.SendAsync(req);
                if (!response.IsSuccessStatusCode)
                    return (null, $"Ошибка сервера: {(int)response.StatusCode}");

                string body = await response.Content.ReadAsStringAsync();
                return (body, null);
            }
            catch (TaskCanceledException)
            {
                return (null, "Превышено время ожидания ответа");
            }
            catch (Exception ex)
            {
                return (null, $"Ошибка загрузки: {ex.Message}");
            }
        }

        public static List<HappServerConfig> ParseSubscriptionPayload(string body)
        {
            var result = new List<HappServerConfig>();
            if (string.IsNullOrWhiteSpace(body)) return result;

            string trimmed = body.Trim();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddUnique(HappServerConfig? cfg)
            {
                if (cfg == null) return;
                string cleanName = CleanServerDisplayName(cfg.Name);
                if (string.IsNullOrEmpty(cleanName)) cleanName = cfg.Host;
                if (string.IsNullOrEmpty(cleanName)) return;

                cfg.Flag = DetectCountryCode(cfg.Name, cfg.Flag);
                cfg.Name = cleanName;
                cfg.Host = (cfg.Host ?? "").Trim();
                cfg.Port = (cfg.Port >= 1 && cfg.Port <= 65535) ? cfg.Port : 443;

                string key = $"{cfg.Name}|{cfg.Host}|{cfg.Port}";
                if (seen.Add(key))
                    result.Add(cfg);
            }

            // Format A: Xray JSON array / Xray single config / Sing-Box JSON
            if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    ParseJsonSubscriptionElement(doc.RootElement, AddUnique);
                    if (result.Count > 0) return result;
                }
                catch { }
            }

            // Format B: Plain URI list or Base64-encoded URI list
            string decoded = trimmed;
            if (!ContainsProxyScheme(decoded))
            {
                string? b64 = TryDecodeBase64Utf8(decoded);
                if (!string.IsNullOrEmpty(b64) && ContainsProxyScheme(b64))
                {
                    decoded = b64;
                }
            }

            string[] lines = decoded.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                AddUnique(TryParseProxyLine(line));
            }

            return result;
        }

        private static void ParseJsonSubscriptionElement(JsonElement root, Action<HappServerConfig?> addServer)
        {
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var parsed = TryExtractServerFromXrayProfile(item);
                    if (parsed != null)
                    {
                        addServer(parsed);
                    }
                    else
                    {
                        ParseJsonSubscriptionElement(item, addServer);
                    }
                }
                return;
            }

            if (root.ValueKind != JsonValueKind.Object) return;

            var singleProfile = TryExtractServerFromXrayProfile(root);
            if (singleProfile != null)
            {
                addServer(singleProfile);
                return;
            }

            // Sing-Box JSON style ("outbounds": [{ "type": "vless", "tag": "...", "server": "...", "server_port": 443 }, ...])
            if (root.TryGetProperty("outbounds", out var outbounds) && outbounds.ValueKind == JsonValueKind.Array)
            {
                foreach (var ob in outbounds.EnumerateArray())
                {
                    if (ob.ValueKind != JsonValueKind.Object) continue;
                    string obType = GetJsonString(ob, "type") ?? GetJsonString(ob, "protocol") ?? "";
                    if (IsNonProxyOutboundType(obType)) continue;

                    string? tag = GetJsonString(ob, "tag");
                    if (TryExtractEndpointFromOutbound(ob, out string host, out int port))
                    {
                        string display = !string.IsNullOrWhiteSpace(tag) ? tag : host;
                        addServer(new HappServerConfig
                        {
                            Name = display,
                            Flag = DetectCountryCode(display, null),
                            Host = host,
                            Port = port
                        });
                    }
                }
            }
        }

        private static HappServerConfig? TryExtractServerFromXrayProfile(JsonElement profile)
        {
            string? remarks = GetJsonString(profile, "remarks")
                ?? GetJsonString(profile, "name")
                ?? GetJsonString(profile, "ps");

            if (!profile.TryGetProperty("outbounds", out var outbounds) || outbounds.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var ob in outbounds.EnumerateArray())
            {
                if (ob.ValueKind != JsonValueKind.Object) continue;
                string proto = GetJsonString(ob, "protocol") ?? GetJsonString(ob, "type") ?? "";
                if (IsNonProxyOutboundType(proto)) continue;

                if (TryExtractEndpointFromOutbound(ob, out string host, out int port))
                {
                    string? rawName = !string.IsNullOrWhiteSpace(remarks) ? remarks : GetJsonString(ob, "tag");
                    if (string.IsNullOrWhiteSpace(rawName)) rawName = host;
                    return new HappServerConfig
                    {
                        Name = rawName,
                        Flag = DetectCountryCode(rawName, null),
                        Host = host,
                        Port = port
                    };
                }
            }

            if (!string.IsNullOrWhiteSpace(remarks))
            {
                return new HappServerConfig
                {
                    Name = remarks,
                    Flag = DetectCountryCode(remarks, null),
                    Host = "",
                    Port = 443
                };
            }

            return null;
        }

        private static bool IsNonProxyOutboundType(string proto)
        {
            return string.IsNullOrEmpty(proto) ||
                   proto.Equals("freedom", StringComparison.OrdinalIgnoreCase) ||
                   proto.Equals("blackhole", StringComparison.OrdinalIgnoreCase) ||
                   proto.Equals("dns", StringComparison.OrdinalIgnoreCase) ||
                   proto.Equals("direct", StringComparison.OrdinalIgnoreCase) ||
                   proto.Equals("block", StringComparison.OrdinalIgnoreCase) ||
                   proto.Equals("selector", StringComparison.OrdinalIgnoreCase) ||
                   proto.Equals("urltest", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryExtractEndpointFromOutbound(JsonElement ob, out string host, out int port)
        {
            host = "";
            port = 443;

            // Sing-Box outbound format
            string? directServer = GetJsonString(ob, "server");
            if (!string.IsNullOrWhiteSpace(directServer))
            {
                host = directServer.Trim();
                int directPort = GetJsonPort(ob, "server_port");
                if (directPort > 0) port = directPort;
                return true;
            }

            if (!ob.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Object)
                return false;

            // Xray vnext[] (vless, vmess)
            if (settings.TryGetProperty("vnext", out var vnext) && vnext.ValueKind == JsonValueKind.Array && vnext.GetArrayLength() > 0)
            {
                var first = vnext[0];
                string? addr = GetJsonString(first, "address");
                if (!string.IsNullOrWhiteSpace(addr))
                {
                    host = addr.Trim();
                    int p = GetJsonPort(first, "port");
                    if (p > 0) port = p;
                    return true;
                }
            }

            // Xray servers[] (trojan, shadowsocks, socks, http)
            if (settings.TryGetProperty("servers", out var servers) && servers.ValueKind == JsonValueKind.Array && servers.GetArrayLength() > 0)
            {
                var first = servers[0];
                string? addr = GetJsonString(first, "address");
                if (!string.IsNullOrWhiteSpace(addr))
                {
                    host = addr.Trim();
                    int p = GetJsonPort(first, "port");
                    if (p > 0) port = p;
                    return true;
                }
            }

            // WireGuard peers[]
            if (settings.TryGetProperty("peers", out var peers) && peers.ValueKind == JsonValueKind.Array && peers.GetArrayLength() > 0)
            {
                string? ep = GetJsonString(peers[0], "endpoint");
                if (!string.IsNullOrWhiteSpace(ep) && Uri.TryCreate("wg://" + ep.Trim(), UriKind.Absolute, out var wgUri))
                {
                    host = wgUri.Host;
                    if (wgUri.Port > 0) port = wgUri.Port;
                    return !string.IsNullOrEmpty(host);
                }
            }

            return false;
        }

        private static string? GetJsonString(JsonElement obj, string propName)
        {
            if (obj.ValueKind == JsonValueKind.Object &&
                obj.TryGetProperty(propName, out var prop) &&
                prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }
            return null;
        }

        private static int GetJsonPort(JsonElement obj, string propName)
        {
            if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(propName, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int pNum) && pNum >= 1 && pNum <= 65535)
                    return pNum;
                if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out int pStr) && pStr >= 1 && pStr <= 65535)
                    return pStr;
            }
            return 0;
        }

        private static bool ContainsProxyScheme(string text)
        {
            return text.Contains("vless://", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("vmess://", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("trojan://", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("ss://", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("hysteria2://", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("hy2://", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("tuic://", StringComparison.OrdinalIgnoreCase);
        }

        private static string? TryDecodeBase64Utf8(string input)
        {
            try
            {
                var sb = new StringBuilder(input.Length);
                foreach (char ch in input)
                {
                    if (!char.IsWhiteSpace(ch)) sb.Append(ch);
                }
                string norm = sb.ToString().Replace('-', '+').Replace('_', '/');
                int rem = norm.Length % 4;
                if (rem > 0) norm = norm.PadRight(norm.Length + (4 - rem), '=');
                byte[] bytes = Convert.FromBase64String(norm);
                return Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                return null;
            }
        }

        private static HappServerConfig? TryParseProxyLine(string line)
        {
            if (line.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase))
            {
                string payload = line.Substring("vmess://".Length).Trim();
                string? json = TryDecodeBase64Utf8(payload);
                if (string.IsNullOrEmpty(json)) return null;

                try
                {
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    string host = root.TryGetProperty("add", out var addProp) ? (addProp.GetString() ?? "").Trim() : "";
                    string rawName = root.TryGetProperty("ps", out var psProp) ? (psProp.GetString() ?? "").Trim() : "";
                    int port = 443;
                    if (root.TryGetProperty("port", out var portProp))
                    {
                        if (portProp.ValueKind == JsonValueKind.Number && portProp.TryGetInt32(out int pNum))
                            port = pNum;
                        else if (portProp.ValueKind == JsonValueKind.String && int.TryParse(portProp.GetString(), out int pStr))
                            port = pStr;
                    }

                    if (string.IsNullOrEmpty(host) && string.IsNullOrEmpty(rawName)) return null;
                    string cleanName = CleanServerDisplayName(rawName);
                    if (string.IsNullOrEmpty(cleanName)) cleanName = host;

                    return new HappServerConfig
                    {
                        Name = cleanName,
                        Flag = DetectCountryCode(rawName, null),
                        Host = host,
                        Port = (port >= 1 && port <= 65535) ? port : 443
                    };
                }
                catch
                {
                    return null;
                }
            }

            if (line.StartsWith("ss://", StringComparison.OrdinalIgnoreCase))
            {
                return TryParseShadowsocksLine(line);
            }

            if (line.StartsWith("vless://", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("hysteria2://", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("tuic://", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var uri = new Uri(line);
                    string host = uri.Host.Trim();
                    int port = uri.Port > 0 ? uri.Port : 443;
                    string rawFrag = string.IsNullOrEmpty(uri.Fragment) ? "" : Uri.UnescapeDataString(uri.Fragment.TrimStart('#'));
                    string cleanName = CleanServerDisplayName(rawFrag);
                    if (string.IsNullOrEmpty(cleanName)) cleanName = host;
                    if (string.IsNullOrEmpty(cleanName)) return null;

                    return new HappServerConfig
                    {
                        Name = cleanName,
                        Flag = DetectCountryCode(rawFrag, null),
                        Host = host,
                        Port = (port >= 1 && port <= 65535) ? port : 443
                    };
                }
                catch
                {
                    return null;
                }
            }

            return null;
        }

        private static HappServerConfig? TryParseShadowsocksLine(string line)
        {
            try
            {
                int hashIdx = line.IndexOf('#');
                string rawFrag = hashIdx >= 0 ? Uri.UnescapeDataString(line.Substring(hashIdx + 1)) : "";
                string body = hashIdx >= 0 ? line.Substring(5, hashIdx - 5) : line.Substring(5);

                string host = "";
                int port = 443;

                if (body.Contains('@'))
                {
                    if (Uri.TryCreate("ss://" + body, UriKind.Absolute, out var uri))
                    {
                        host = uri.Host.Trim();
                        if (uri.Port > 0) port = uri.Port;
                    }
                }
                else
                {
                    int qIdx = body.IndexOf('?');
                    string b64Part = qIdx >= 0 ? body.Substring(0, qIdx) : body;
                    string? decoded = TryDecodeBase64Utf8(b64Part);
                    if (!string.IsNullOrEmpty(decoded) && Uri.TryCreate("ss://" + decoded, UriKind.Absolute, out var uri))
                    {
                        host = uri.Host.Trim();
                        if (uri.Port > 0) port = uri.Port;
                    }
                }

                string cleanName = CleanServerDisplayName(rawFrag);
                if (string.IsNullOrEmpty(cleanName)) cleanName = host;
                if (string.IsNullOrEmpty(cleanName)) return null;

                return new HappServerConfig
                {
                    Name = cleanName,
                    Flag = DetectCountryCode(rawFrag, null),
                    Host = host,
                    Port = (port >= 1 && port <= 65535) ? port : 443
                };
            }
            catch
            {
                return null;
            }
        }

        public static string CleanServerDisplayName(string? rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return "";
            var sb = new StringBuilder(rawName.Length);
            foreach (Rune rune in rawName.EnumerateRunes())
            {
                int cp = rune.Value;
                // Strip Regional Indicator Symbols (flags), variation selectors, ZWJ
                if ((cp >= 0x1F1E6 && cp <= 0x1F1FF) || cp == 0xFE0F || cp == 0x200D)
                    continue;
                sb.Append(rune.ToString());
            }
            return sb.ToString().Trim();
        }

        public static string DetectCountryCode(string? rawName, string? existingFlag)
        {
            if (!string.IsNullOrWhiteSpace(existingFlag))
            {
                string trimmed = existingFlag.Trim();
                if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && char.IsAsciiLetter(trimmed[1]))
                    return trimmed.ToUpperInvariant();

                string fromExisting = ExtractFlagEmojiCode(trimmed);
                if (!string.IsNullOrEmpty(fromExisting))
                    return fromExisting;
            }

            if (!string.IsNullOrWhiteSpace(rawName))
            {
                string fromEmoji = ExtractFlagEmojiCode(rawName);
                if (!string.IsNullOrEmpty(fromEmoji))
                    return fromEmoji;

                string lower = rawName.ToLowerInvariant();
                foreach (var (keyword, code) in CountryKeywords)
                {
                    if (lower.Contains(keyword, StringComparison.Ordinal))
                        return code;
                }
            }

            return "GL";
        }

        private static string ExtractFlagEmojiCode(string text)
        {
            int first = -1;
            foreach (Rune rune in text.EnumerateRunes())
            {
                int cp = rune.Value;
                if (cp >= 0x1F1E6 && cp <= 0x1F1FF)
                {
                    if (first < 0)
                    {
                        first = cp - 0x1F1E6;
                    }
                    else
                    {
                        int second = cp - 0x1F1E6;
                        char c1 = (char)('A' + first);
                        char c2 = (char)('A' + second);
                        return new string(new[] { c1, c2 });
                    }
                }
                else
                {
                    first = -1;
                }
            }
            return "";
        }

        public async Task<bool> EnsureHappRunningAsync()
        {
            return await Task.Run(async () =>
            {
                try
                {
                    var (trayHwnd, mainHwnd) = FindHappWindows();
                    if (trayHwnd != IntPtr.Zero && mainHwnd != IntPtr.Zero)
                    {
                        PrepareHappMainWindow(mainHwnd);
                        return true;
                    }

                    string? happPath = ResolveHappExePath();
                    if (string.IsNullOrEmpty(happPath) || !File.Exists(happPath))
                    {
                        InstallationStateChanged?.Invoke(false);
                        return false;
                    }

                    var psi = new ProcessStartInfo
                    {
                        FileName = happPath,
                        Arguments = "--autostart",
                        WorkingDirectory = Path.GetDirectoryName(happPath) ?? "",
                        UseShellExecute = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    Process.Start(psi);

                    // Wait for Happ to initialize its windows
                    bool windowsReady = false;
                    for (int i = 0; i < 35; i++)
                    {
                        await Task.Delay(200);
                        var (tH, mH) = FindHappWindows();
                        if (tH != IntPtr.Zero && mH != IntPtr.Zero)
                        {
                            PrepareHappMainWindow(mH);
                            windowsReady = true;
                            break;
                        }
                    }

                    if (!windowsReady) return false;

                    // On cold start, wait until happd-* pipe appears (up to 4.0s) and let Qt finish binding tray menu actions
                    for (int j = 0; j < 20; j++)
                    {
                        try
                        {
                            string[] pipes = Directory.GetFiles(@"\\.\pipe\", "happd-*");
                            if (pipes.Length > 0) break;
                        }
                        catch { }
                        await Task.Delay(200);
                    }
                    await Task.Delay(1000);
                    return true;
                }
                catch
                {
                    return false;
                }
            });
        }

        private static HappServerProfile? ReadFallbackServerFromRegistry()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Happ\OrganizationDefaults\Preferences");
                if (key == null) return null;

                string? savedName = key.GetValue("lastServerName") as string;
                string? savedHost = key.GetValue("lastServerHost") as string;
                int savedPort = key.GetValue("lastServerPort") is int p && p > 0 ? p : 443;

                string display = CleanServerDisplayName(savedName);
                if (string.IsNullOrEmpty(display)) display = (savedHost ?? "").Trim();
                if (string.IsNullOrEmpty(display)) return null;

                return new HappServerProfile
                {
                    Index = 0,
                    Name = display,
                    Flag = DetectCountryCode(savedName, null),
                    Host = (savedHost ?? "").Trim(),
                    Port = savedPort,
                    PingMs = 0,
                    IsSelected = true
                };
            }
            catch
            {
                return null;
            }
        }

        public async Task UpdatePingsAsync()
        {
            var snapshot = Servers.ToList();
            if (snapshot.Count == 0)
            {
                ServersUpdated?.Invoke(Servers);
                return;
            }

            await Task.WhenAll(snapshot.Select(async server =>
            {
                if (string.IsNullOrWhiteSpace(server.Host)) return;
                try
                {
                    using var ping = new Ping();
                    var reply = await ping.SendPingAsync(server.Host, 500);
                    if (reply.Status == IPStatus.Success && reply.RoundtripTime > 0)
                    {
                        server.PingMs = (int)reply.RoundtripTime;
                    }
                }
                catch { }
            }));

            ServersUpdated?.Invoke(Servers);
        }

        public async Task<bool> ClickHappUiAsync(int logicalX, int logicalY)
        {
            bool running = await EnsureHappRunningAsync();
            if (!running) return false;

            return await Task.Run(async () =>
            {
                try
                {
                    IntPtr hDesk = Niobe.Native.Win32.OpenInputDesktop(0, false, 0x01FF);
                    if (hDesk != IntPtr.Zero) Niobe.Native.Win32.SetThreadDesktop(hDesk);

                    var (_, mainHwnd) = FindHappWindows();
                    if (mainHwnd == IntPtr.Zero) return false;

                    uint dpi = Niobe.Native.Win32.GetDpiForWindow(mainHwnd);
                    double scale = dpi >= 96 ? dpi / 96.0 : 1.0;
                    int winW = (int)Math.Round(1016 * scale);
                    int winH = (int)Math.Round(640 * scale);
                    int targetX = (int)Math.Round(logicalX * scale);
                    int targetY = (int)Math.Round(logicalY * scale);

                    // Dismiss any modal dialog
                    Niobe.Native.Win32.PostMessage(mainHwnd, Niobe.Native.Win32.WM_KEYDOWN, (IntPtr)Niobe.Native.Win32.VK_ESCAPE, IntPtr.Zero);
                    Niobe.Native.Win32.PostMessage(mainHwnd, Niobe.Native.Win32.WM_KEYDOWN + 1, (IntPtr)Niobe.Native.Win32.VK_ESCAPE, IntPtr.Zero);

                    Niobe.Native.Win32.GetCursorPos(out var origCursor);

                    // Set WS_EX_LAYERED | WS_EX_TOOLWINDOW with alpha = 1 permanently (no flash, no taskbar item)
                    int exStyle = Niobe.Native.Win32.GetWindowLong(mainHwnd, Niobe.Native.Win32.GWL_EXSTYLE);
                    Niobe.Native.Win32.SetWindowLong(mainHwnd, Niobe.Native.Win32.GWL_EXSTYLE, exStyle | Niobe.Native.Win32.WS_EX_LAYERED | Niobe.Native.Win32.WS_EX_TOOLWINDOW);
                    Niobe.Native.Win32.SetLayeredWindowAttributes(mainHwnd, 0, 1, Niobe.Native.Win32.LWA_ALPHA);

                    // Show as HWND_TOPMOST without activating (0.39% opacity = completely invisible)
                    Niobe.Native.Win32.ShowWindow(mainHwnd, Niobe.Native.Win32.SW_RESTORE);
                    Niobe.Native.Win32.SetWindowPos(mainHwnd, Niobe.Native.Win32.HWND_TOPMOST, 0, 0, winW, winH,
                        Niobe.Native.Win32.SWP_SHOWWINDOW | Niobe.Native.Win32.SWP_NOACTIVATE);
                    await Task.Delay(60);

                    // Move cursor to target and click
                    Niobe.Native.Win32.SetCursorPos(targetX, targetY);
                    await Task.Delay(25);
                    Niobe.Native.Win32.mouse_event(Niobe.Native.Win32.MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                    await Task.Delay(40);
                    Niobe.Native.Win32.mouse_event(Niobe.Native.Win32.MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                    await Task.Delay(25);

                    // Restore cursor position immediately
                    Niobe.Native.Win32.SetCursorPos(origCursor.X, origCursor.Y);

                    // Re-hide window completely
                    Niobe.Native.Win32.ShowWindow(mainHwnd, Niobe.Native.Win32.SW_HIDE);
                    return true;
                }
                catch
                {
                    return false;
                }
            });
        }

        public void SelectServer(int index)
        {
            if (index < 0 || index >= Servers.Count) return;

            foreach (var s in Servers) s.IsSelected = false;
            Servers[index].IsSelected = true;
            SelectedServer = Servers[index];

            // Immediately write to registry for cold start sync
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Happ\OrganizationDefaults\Preferences", true);
                if (key != null)
                {
                    key.SetValue("lastServerName", Servers[index].Name);
                    if (!string.IsNullOrEmpty(Servers[index].Host))
                        key.SetValue("lastServerHost", Servers[index].Host);
                }
            }
            catch { }

            ServersUpdated?.Invoke(Servers);
            VpnStateChanged?.Invoke(IsConnected, SelectedServer);

            if (!IsHappInstalled) return;

            _ = Task.Run(async () =>
            {
                int logicalY = Math.Clamp(290 + (index * 47), 290, 595);

                await ClickHappUiAsync(250, logicalY);
                await Task.Delay(400);

                // Re-confirm from registry if Happ updated it
                ReadSelectedServerFromRegistry();
                ServersUpdated?.Invoke(Servers);
                VpnStateChanged?.Invoke(IsConnected, SelectedServer);
            });
        }

        private void ReadSelectedServerFromRegistry()
        {
            if (Servers.Count == 0)
            {
                SelectedServer = null;
                return;
            }

            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Happ\OrganizationDefaults\Preferences");
                if (key != null)
                {
                    string? savedName = key.GetValue("lastServerName") as string;
                    string? savedHost = key.GetValue("lastServerHost") as string;

                    HappServerProfile? match = null;
                    if (!string.IsNullOrEmpty(savedName))
                    {
                        string cleanSaved = CleanServerDisplayName(savedName);
                        match = Servers.FirstOrDefault(s =>
                            s.Name.Equals(savedName, StringComparison.OrdinalIgnoreCase) ||
                            s.Name.Equals(cleanSaved, StringComparison.OrdinalIgnoreCase));
                    }

                    if (match == null && !string.IsNullOrEmpty(savedHost))
                    {
                        match = Servers.FirstOrDefault(s =>
                            !string.IsNullOrEmpty(s.Host) &&
                            s.Host.Equals(savedHost, StringComparison.OrdinalIgnoreCase));
                    }

                    if (match != null)
                    {
                        foreach (var s in Servers) s.IsSelected = false;
                        match.IsSelected = true;
                        if (string.IsNullOrEmpty(match.Host) && !string.IsNullOrEmpty(savedHost))
                            match.Host = savedHost;
                        SelectedServer = match;
                    }
                }
            }
            catch { }
        }

        public async Task<string?> RefreshSubscriptionAsync()
        {
            if (!IsHappInstalled)
            {
                const string msg = "Клиент HAPP не найден — укажите путь в настройках";
                ErrorOccurred?.Invoke(msg);
                return msg;
            }

            DateTime startTime = DateTime.Now;
            await ClickHappUiAsync(432, 173);

            // Poll for error or completion in subscription_log.txt for up to 3.5 seconds
            for (int i = 0; i < 15; i++)
            {
                await Task.Delay(250);
                string? err = CheckRecentSubscriptionError(startTime);
                if (!string.IsNullOrEmpty(err))
                {
                    ErrorOccurred?.Invoke(err);
                    return err;
                }
            }

            await UpdatePingsAsync();
            RefreshCompleted?.Invoke(true);
            return null;
        }

        public static string? CheckRecentSubscriptionError(DateTime since)
        {
            try
            {
                string path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Happ", "logs", "subscription_log.txt");

                if (!File.Exists(path)) return null;

                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                long readLen = Math.Min(16384, fs.Length);
                if (fs.Length > readLen)
                {
                    fs.Seek(-readLen, SeekOrigin.End);
                }
                using var reader = new StreamReader(fs, Encoding.UTF8);

                string? line;
                string? lastError = null;

                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Contains("Failed to download subscription:"))
                    {
                        int closeBrk = line.IndexOf(']');
                        if (closeBrk > 1)
                        {
                            string timeStr = line.Substring(1, closeBrk - 1);
                            if (DateTime.TryParseExact(timeStr, "dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime lineTime) ||
                                DateTime.TryParse(timeStr, out lineTime))
                            {
                                if (lineTime >= since.AddSeconds(-5))
                                {
                                    int idx = line.IndexOf("Failed to download subscription:");
                                    lastError = line.Substring(idx + "Failed to download subscription:".Length).Trim();
                                }
                            }
                        }
                    }
                }

                return lastError;
            }
            catch
            {
                return null;
            }
        }

        private void CheckStatusTick(object? state)
        {
            if (_isDisposed || _isChecking) return;
            _isChecking = true;

            try
            {
                bool connected = CheckIsVpnConnected();
                if (connected != IsConnected)
                {
                    IsConnected = connected;
                    IsConnecting = false;
                    VpnStateChanged?.Invoke(IsConnected, SelectedServer);
                }

                // Check for recent background errors in subscription_log.txt
                if (!connected && (DateTime.Now - _lastErrorCheckTime).TotalSeconds >= 3)
                {
                    _lastErrorCheckTime = DateTime.Now;
                    string? err = CheckRecentSubscriptionError(DateTime.Now.AddSeconds(-15));
                    if (!string.IsNullOrEmpty(err) && err != _lastReportedError)
                    {
                        _lastReportedError = err;
                        ErrorOccurred?.Invoke(err);
                    }
                }
            }
            catch { }
            finally
            {
                _isChecking = false;
            }
        }

        public bool CheckIsVpnConnected()
        {
            if (ProcessHelper.HasProcess("xray") ||
                ProcessHelper.HasProcess("xray-core") ||
                ProcessHelper.HasProcess("sing-box"))
            {
                return true;
            }

            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus == OperationalStatus.Up)
                    {
                        string name = nic.Name.ToLowerInvariant();
                        string desc = nic.Description.ToLowerInvariant();
                        if (name.Contains("happ") || name.Contains("tun") || desc.Contains("wintun"))
                        {
                            return true;
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        public Task<bool> CheckIsVpnConnectedAsync() => Task.FromResult(CheckIsVpnConnected());

        public async Task ToggleAsync()
        {
            if (IsConnecting) return;

            if (IsConnected)
            {
                await DisconnectAsync();
            }
            else
            {
                await ConnectAsync();
            }
        }

        public static (IntPtr trayHwnd, IntPtr mainHwnd) FindHappWindows()
        {
            IntPtr trayHwnd = IntPtr.Zero;
            IntPtr mainHwnd = IntPtr.Zero;

            if (!ProcessHelper.TryGetFirstProcessId("Happ", out uint pid))
                return (IntPtr.Zero, IntPtr.Zero);

            Thread t = new Thread(() =>
            {
                try
                {
                    IntPtr hDesk = Niobe.Native.Win32.OpenInputDesktop(0, false, 0x01FF);
                    if (hDesk != IntPtr.Zero) Niobe.Native.Win32.SetThreadDesktop(hDesk);
                }
                catch { }

                Niobe.Native.Win32.EnumWindows((hWnd, lParam) =>
                {
                    Niobe.Native.Win32.GetWindowThreadProcessId(hWnd, out uint wPid);
                    if (wPid == pid)
                    {
                        var sb = new StringBuilder(256);
                        Niobe.Native.Win32.GetClassName(hWnd, sb, 256);
                        string cls = sb.ToString();
                        if (cls == "HappTrayMessageWindow")
                        {
                            trayHwnd = hWnd;
                        }
                        else if (cls.Contains("QWindowIcon") || (cls.StartsWith("Qt", StringComparison.OrdinalIgnoreCase) && !cls.Contains("Observer") && !cls.Contains("Popup") && !cls.Contains("titlebar")))
                        {
                            mainHwnd = hWnd;
                        }
                    }
                    return true;
                }, IntPtr.Zero);
            });
            t.Start();
            t.Join();

            return (trayHwnd, mainHwnd);
        }

        private static bool HasVpnCoreProcess() =>
            ProcessHelper.HasProcess("xray") ||
            ProcessHelper.HasProcess("xray-core") ||
            ProcessHelper.HasProcess("sing-box");

        private async Task<bool> TriggerTrayActionAsync()
        {
            bool running = await EnsureHappRunningAsync();
            if (!running) return false;

            return await Task.Run(async () =>
            {
                try
                {
                    IntPtr hDesk = Niobe.Native.Win32.OpenInputDesktop(0, false, 0x01FF);
                    if (hDesk != IntPtr.Zero) Niobe.Native.Win32.SetThreadDesktop(hDesk);

                    var (trayHwnd, mainHwnd) = FindHappWindows();
                    if (trayHwnd == IntPtr.Zero) return false;

                    if (mainHwnd != IntPtr.Zero)
                    {
                        PrepareHappMainWindow(mainHwnd);
                    }

                    Niobe.Native.Win32.GetCursorPos(out var origCursor);

                    // Park cursor in bottom-right corner of active virtual screen (works on any monitor/DPI setup)
                    int vx = Niobe.Native.Win32.GetSystemMetrics(Niobe.Native.Win32.SM_XVIRTUALSCREEN);
                    int vy = Niobe.Native.Win32.GetSystemMetrics(Niobe.Native.Win32.SM_YVIRTUALSCREEN);
                    int vw = Niobe.Native.Win32.GetSystemMetrics(Niobe.Native.Win32.SM_CXVIRTUALSCREEN);
                    int vh = Niobe.Native.Win32.GetSystemMetrics(Niobe.Native.Win32.SM_CYVIRTUALSCREEN);
                    int parkX = vw > 0 ? vx + vw - 8 : 1910;
                    int parkY = vh > 0 ? vy + vh - 60 : 1020;
                    Niobe.Native.Win32.SetCursorPos(parkX, parkY);
                    await Task.Delay(20);

                    // Focus tray window and open tray context menu
                    Niobe.Native.Win32.SetForegroundWindow(trayHwnd);
                    await Task.Delay(25);
                    Niobe.Native.Win32.PostMessage(trayHwnd, 0x0464, (IntPtr)1, (IntPtr)0x7B);

                    // Find popup menu window (Qt...Popup...)
                    IntPtr menuHwnd = IntPtr.Zero;
                    ProcessHelper.TryGetFirstProcessId("Happ", out uint pid);

                    for (int i = 0; i < 25; i++)
                    {
                        await Task.Delay(20);
                        Niobe.Native.Win32.EnumWindows((hWnd, lParam) =>
                        {
                            Niobe.Native.Win32.GetWindowThreadProcessId(hWnd, out uint wPid);
                            if (wPid == pid && Niobe.Native.Win32.IsWindowVisible(hWnd))
                            {
                                var cls = new StringBuilder(256);
                                Niobe.Native.Win32.GetClassName(hWnd, cls, 256);
                                if (cls.ToString().Contains("Popup"))
                                {
                                    menuHwnd = hWnd;
                                    return false;
                                }
                            }
                            return true;
                        }, IntPtr.Zero);

                        if (menuHwnd != IntPtr.Zero) break;
                    }

                    if (menuHwnd != IntPtr.Zero)
                    {
                        int ex = Niobe.Native.Win32.GetWindowLong(menuHwnd, Niobe.Native.Win32.GWL_EXSTYLE);
                        Niobe.Native.Win32.SetWindowLong(menuHwnd, Niobe.Native.Win32.GWL_EXSTYLE, ex | Niobe.Native.Win32.WS_EX_LAYERED);
                        Niobe.Native.Win32.SetLayeredWindowAttributes(menuHwnd, 0, 1, Niobe.Native.Win32.LWA_ALPHA);

                        Niobe.Native.Win32.SetForegroundWindow(menuHwnd);
                        await Task.Delay(35);

                        const uint WM_KEYDOWN = 0x0100;
                        const uint WM_KEYUP = 0x0101;
                        const uint WM_MOUSEMOVE = 0x0200;
                        const uint WM_LBUTTONDOWN = 0x0201;
                        const uint WM_LBUTTONUP = 0x0202;
                        const int VK_DOWN = 0x28;
                        const int VK_RETURN = 0x0D;
                        const int VK_ESCAPE = 0x1B;

                        Niobe.Native.Win32.PostMessage(menuHwnd, WM_KEYDOWN, (IntPtr)VK_DOWN, IntPtr.Zero);
                        await Task.Delay(25);
                        Niobe.Native.Win32.PostMessage(menuHwnd, WM_KEYUP, (IntPtr)VK_DOWN, IntPtr.Zero);
                        await Task.Delay(30);
                        Niobe.Native.Win32.PostMessage(menuHwnd, WM_KEYDOWN, (IntPtr)VK_RETURN, IntPtr.Zero);
                        await Task.Delay(25);
                        Niobe.Native.Win32.PostMessage(menuHwnd, WM_KEYUP, (IntPtr)VK_RETURN, IntPtr.Zero);
                        await Task.Delay(60);

                        // Fallback: if Qt ignored keystrokes on first popup open, click the first menu item directly
                        if (Niobe.Native.Win32.IsWindowVisible(menuHwnd))
                        {
                            IntPtr itemPos = (IntPtr)((16 << 16) | 28);
                            Niobe.Native.Win32.PostMessage(menuHwnd, WM_MOUSEMOVE, IntPtr.Zero, itemPos);
                            await Task.Delay(20);
                            Niobe.Native.Win32.PostMessage(menuHwnd, WM_LBUTTONDOWN, (IntPtr)1, itemPos);
                            await Task.Delay(25);
                            Niobe.Native.Win32.PostMessage(menuHwnd, WM_LBUTTONUP, IntPtr.Zero, itemPos);
                            await Task.Delay(60);
                        }

                        if (Niobe.Native.Win32.IsWindowVisible(menuHwnd))
                        {
                            Niobe.Native.Win32.PostMessage(menuHwnd, WM_KEYDOWN, (IntPtr)VK_ESCAPE, IntPtr.Zero);
                            Niobe.Native.Win32.PostMessage(menuHwnd, WM_KEYUP, (IntPtr)VK_ESCAPE, IntPtr.Zero);
                        }
                    }

                    Niobe.Native.Win32.SetCursorPos(origCursor.X, origCursor.Y);

                    if (mainHwnd != IntPtr.Zero && Niobe.Native.Win32.IsWindowVisible(mainHwnd))
                    {
                        Niobe.Native.Win32.ShowWindow(mainHwnd, Niobe.Native.Win32.SW_HIDE);
                    }

                    return menuHwnd != IntPtr.Zero;
                }
                catch
                {
                    return false;
                }
            });
        }

        public async Task ConnectAsync()
        {
            if (IsConnecting) return;

            if (!IsHappInstalled)
            {
                ErrorOccurred?.Invoke("Клиент HAPP не найден");
                VpnStateChanged?.Invoke(IsConnected, SelectedServer);
                return;
            }

            if (await CheckIsVpnConnectedAsync())
            {
                IsConnected = true;
                IsConnecting = false;
                VpnStateChanged?.Invoke(true, SelectedServer);
                return;
            }

            bool coldStarted = !ProcessHelper.HasProcess("Happ");

            IsConnecting = true;
            VpnStateChanged?.Invoke(false, SelectedServer);

            await EnsureHappRunningAsync();
            bool triggered = await TriggerTrayActionAsync();

            for (int i = 0; i < 18; i++)
            {
                await Task.Delay(450);
                if (await CheckIsVpnConnectedAsync())
                {
                    IsConnected = true;
                    IsConnecting = false;
                    VpnStateChanged?.Invoke(true, SelectedServer);
                    return;
                }

                bool shouldRetry = !HasVpnCoreProcess() &&
                    ((!triggered && i == 1) || i == 5 || (coldStarted && i == 10));
                if (shouldRetry)
                {
                    triggered = await TriggerTrayActionAsync();
                }
            }

            IsConnecting = false;
            VpnStateChanged?.Invoke(IsConnected, SelectedServer);
        }

        private static string ResolveHappDaemonPipeName()
        {
            try
            {
                string[] pipes = Directory.GetFiles(@"\\.\pipe\", "happd-*");
                if (pipes.Length > 0)
                {
                    string name = Path.GetFileName(pipes[0]);
                    if (!string.IsNullOrEmpty(name)) return name;
                }
            }
            catch { }
            return "happd-1";
        }

        public async Task DisconnectAsync()
        {
            IsConnecting = false;

            await TriggerTrayActionAsync();

            try
            {
                string pipeName = ResolveHappDaemonPipeName();
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(250);
                byte[] lenBuf = new byte[4];
                await pipe.ReadExactlyAsync(lenBuf, 0, 4);
                int gLen = (lenBuf[0] << 24) | (lenBuf[1] << 16) | (lenBuf[2] << 8) | lenBuf[3];
                byte[] gData = new byte[gLen];
                await pipe.ReadExactlyAsync(gData, 0, gLen);

                string stopTun = "{\"action\":\"stop-tun\",\"request-id\":\"stop\"}";
                byte[] p = Encoding.UTF8.GetBytes(stopTun);
                byte[] hdr = new byte[] { (byte)((p.Length >> 24) & 0xFF), (byte)((p.Length >> 16) & 0xFF), (byte)((p.Length >> 8) & 0xFF), (byte)(p.Length & 0xFF) };
                await pipe.WriteAsync(hdr, 0, 4);
                await pipe.WriteAsync(p, 0, p.Length);

                string killProc = "{\"action\":\"kill-external-processes\",\"process-names\":[\"xray.exe\",\"xray-core.exe\",\"sing-box.exe\"],\"request-id\":\"kill\"}";
                byte[] p2 = Encoding.UTF8.GetBytes(killProc);
                byte[] hdr2 = new byte[] { (byte)((p2.Length >> 24) & 0xFF), (byte)((p2.Length >> 16) & 0xFF), (byte)((p2.Length >> 8) & 0xFF), (byte)(p2.Length & 0xFF) };
                await pipe.WriteAsync(hdr2, 0, 4);
                await pipe.WriteAsync(p2, 0, p2.Length);
                await pipe.FlushAsync();
            }
            catch { }

            ProcessHelper.KillAll("xray");
            ProcessHelper.KillAll("xray-core");
            ProcessHelper.KillAll("sing-box");

            IsConnected = false;
            VpnStateChanged?.Invoke(false, SelectedServer);
        }

        public void Dispose()
        {
            _isDisposed = true;
            _statusTimer?.Dispose();
        }
    }
}
