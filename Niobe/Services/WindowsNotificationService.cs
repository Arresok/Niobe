using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.Win32;
using Niobe.Native;
using Niobe.Sync.Protocol;

namespace Niobe.Services
{
    public sealed record LocalWindowsNotification(
        long Order,
        string AppId,
        string AppName,
        string Title,
        string Body,
        string AccentHex,
        string? AppIconPath,
        string? OtpCode);

    public sealed class WindowsNotificationService : IDisposable
    {
        private const int SQLITE_OK = 0;
        private const int SQLITE_ROW = 100;
        private const int SQLITE_OPEN_READONLY = 0x00000001;

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr zVfs);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close(IntPtr db);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_prepare_v2(IntPtr db, byte[] zSql, int nByte, out IntPtr stmt, IntPtr pzTail);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern long sqlite3_column_int64(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_column_bytes(IntPtr stmt, int iCol);

        [ComImport, Guid("F53321FA-34F8-4B7F-B9A3-361877CB94CF")]
        private class QuietHoursSettingsCoClass { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("6BFF4732-81EC-4FFB-AE67-B6C1BC29631F")]
        private interface IQuietHoursSettings
        {
            string UserSelectedProfile
            {
                [return: MarshalAs(UnmanagedType.LPWStr)] get;
                [param: MarshalAs(UnmanagedType.LPWStr)] set;
            }
        }

        private const string ProfileUnrestricted = "Microsoft.QuietHoursProfile.Unrestricted";
        private const string ProfilePriorityOnly = "Microsoft.QuietHoursProfile.PriorityOnly";

        private readonly string _wpnDir;
        private readonly string _wpnDbPath;
        private readonly string _wpnWalPath;
        private readonly string _snapshotDir;
        private readonly DispatcherTimer _debounceTimer;
        private readonly DispatcherTimer _fallbackPollTimer;
        private FileSystemWatcher? _watcher;

        private long _lastSeenOrder = -1;
        private DateTime _lastDbStampUtc = DateTime.MinValue;
        private long _lastWalLength = -1;
        private int _scanInFlight;
        private bool _enabled = true;
        private bool _suppressDefaultWindowsToasts = true;
        private bool _weEnabledQuietHours;
        private string _previousQuietHoursProfileName = ProfileUnrestricted;
        private bool _disposed;

        public event Action<LocalWindowsNotification>? NotificationReceived;

        public WindowsNotificationService()
        {
            _wpnDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Notifications");
            _wpnDbPath = Path.Combine(_wpnDir, "wpndatabase.db");
            _wpnWalPath = Path.Combine(_wpnDir, "wpndatabase.db-wal");
            _snapshotDir = Path.Combine(Path.GetTempPath(), "Niobe", "wpn_snap");

            _debounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(160)
            };
            _debounceTimer.Tick += async (s, e) =>
            {
                _debounceTimer.Stop();
                await CheckForNewNotificationsAsync(baselineOnly: false);
            };

            _fallbackPollTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(2200)
            };
            _fallbackPollTimer.Tick += async (s, e) =>
            {
                if (HasDbChanged())
                {
                    await CheckForNewNotificationsAsync(baselineOnly: false);
                }
            };

            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        }

        private void OnProcessExit(object? sender, EventArgs e)
        {
            RestoreQuietHoursIfNeeded();
        }

        public void SetSuppressDefaultWindowsToasts(bool suppress)
        {
            _suppressDefaultWindowsToasts = suppress;
            SyncWindowsQuietHoursState();
        }

        private void SyncWindowsQuietHoursState()
        {
            object? comObj = null;
            try
            {
                if (_enabled && _suppressDefaultWindowsToasts && !_disposed)
                {
                    if (!_weEnabledQuietHours)
                    {
                        comObj = new QuietHoursSettingsCoClass();
                        var qhs = (IQuietHoursSettings)comObj;
                        string current = qhs.UserSelectedProfile ?? ProfileUnrestricted;
                        if (string.Equals(current, ProfileUnrestricted, StringComparison.OrdinalIgnoreCase))
                        {
                            _previousQuietHoursProfileName = current;
                            qhs.UserSelectedProfile = ProfilePriorityOnly;
                            _weEnabledQuietHours = true;
                        }
                    }
                }
                else
                {
                    RestoreQuietHoursIfNeeded();
                }
            }
            catch { }
            finally
            {
                if (comObj != null)
                {
                    try { Marshal.ReleaseComObject(comObj); } catch { }
                }
            }
        }

        private void RestoreQuietHoursIfNeeded()
        {
            if (!_weEnabledQuietHours) return;
            object? comObj = null;
            try
            {
                comObj = new QuietHoursSettingsCoClass();
                var qhs = (IQuietHoursSettings)comObj;
                qhs.UserSelectedProfile = string.IsNullOrWhiteSpace(_previousQuietHoursProfileName)
                    ? ProfileUnrestricted
                    : _previousQuietHoursProfileName;
                _weEnabledQuietHours = false;
            }
            catch { }
            finally
            {
                if (comObj != null)
                {
                    try { Marshal.ReleaseComObject(comObj); } catch { }
                }
            }
        }

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            SyncWindowsQuietHoursState();
            if (!enabled)
            {
                StopWatching();
                return;
            }

            StartWatching();
        }

        private void StartWatching()
        {
            if (_disposed || !Directory.Exists(_wpnDir)) return;

            if (_lastSeenOrder < 0)
            {
                _ = CheckForNewNotificationsAsync(baselineOnly: true);
            }

            if (_watcher == null)
            {
                try
                {
                    _watcher = new FileSystemWatcher(_wpnDir, "wpndatabase.db*")
                    {
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                        IncludeSubdirectories = false,
                        EnableRaisingEvents = true
                    };
                    _watcher.Changed += OnWpnFileChanged;
                    _watcher.Created += OnWpnFileChanged;
                }
                catch
                {
                    _watcher = null;
                }
            }

            if (!_fallbackPollTimer.IsEnabled)
            {
                _fallbackPollTimer.Start();
            }
        }

        private void StopWatching()
        {
            _debounceTimer.Stop();
            _fallbackPollTimer.Stop();
            if (_watcher != null)
            {
                try
                {
                    _watcher.EnableRaisingEvents = false;
                    _watcher.Dispose();
                }
                catch { }
                _watcher = null;
            }
        }

        private void OnWpnFileChanged(object sender, FileSystemEventArgs e)
        {
            if (_disposed || !_enabled) return;
            _debounceTimer.Dispatcher.BeginInvoke(() =>
            {
                if (_disposed || !_enabled) return;
                _debounceTimer.Stop();
                _debounceTimer.Start();
            });
        }

        private bool HasDbChanged()
        {
            try
            {
                DateTime stamp = DateTime.MinValue;
                long walLen = 0;

                if (File.Exists(_wpnWalPath))
                {
                    var fi = new FileInfo(_wpnWalPath);
                    stamp = fi.LastWriteTimeUtc;
                    walLen = fi.Length;
                }
                else if (File.Exists(_wpnDbPath))
                {
                    var fi = new FileInfo(_wpnDbPath);
                    stamp = fi.LastWriteTimeUtc;
                }

                return stamp != _lastDbStampUtc || walLen != _lastWalLength;
            }
            catch
            {
                return false;
            }
        }

        private void UpdateDbStamp()
        {
            try
            {
                if (File.Exists(_wpnWalPath))
                {
                    var fi = new FileInfo(_wpnWalPath);
                    _lastDbStampUtc = fi.LastWriteTimeUtc;
                    _lastWalLength = fi.Length;
                }
                else if (File.Exists(_wpnDbPath))
                {
                    var fi = new FileInfo(_wpnDbPath);
                    _lastDbStampUtc = fi.LastWriteTimeUtc;
                    _lastWalLength = 0;
                }
            }
            catch { }
        }

        private async Task CheckForNewNotificationsAsync(bool baselineOnly)
        {
            if (_disposed || !_enabled) return;
            if (Interlocked.CompareExchange(ref _scanInFlight, 1, 0) != 0) return;

            try
            {
                long startAfter = _lastSeenOrder;
                var result = await Task.Run(() => QuerySnapshot(startAfter, baselineOnly || startAfter < 0));
                if (_disposed || !_enabled) return;

                UpdateDbStamp();
                if (result.maxOrder > _lastSeenOrder)
                {
                    _lastSeenOrder = result.maxOrder;
                }

                if (!baselineOnly && result.items.Count > 0)
                {
                    foreach (var item in result.items)
                    {
                        NotificationReceived?.Invoke(item);
                    }
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _scanInFlight, 0);
            }
        }

        private (long maxOrder, List<LocalWindowsNotification> items) QuerySnapshot(long afterOrder, bool baselineOnly)
        {
            var items = new List<LocalWindowsNotification>();
            long maxOrder = Math.Max(0, afterOrder);

            if (!File.Exists(_wpnDbPath)) return (maxOrder, items);

            string snapDb = CopyDatabaseSnapshot();
            if (string.IsNullOrEmpty(snapDb)) return (maxOrder, items);

            IntPtr db = IntPtr.Zero;
            IntPtr stmt = IntPtr.Zero;
            try
            {
                byte[] pathBytes = Encoding.UTF8.GetBytes(snapDb + "\0");
                if (sqlite3_open_v2(pathBytes, out db, SQLITE_OPEN_READONLY, IntPtr.Zero) != SQLITE_OK || db == IntPtr.Zero)
                    return (maxOrder, items);

                if (baselineOnly)
                {
                    string maxSql = "SELECT COALESCE(MAX([Order]), 0) FROM Notification WHERE Type = 'toast';";
                    if (sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes(maxSql + "\0"), -1, out stmt, IntPtr.Zero) == SQLITE_OK && stmt != IntPtr.Zero)
                    {
                        if (sqlite3_step(stmt) == SQLITE_ROW)
                        {
                            maxOrder = Math.Max(0, sqlite3_column_int64(stmt, 0));
                        }
                    }
                    return (maxOrder, items);
                }

                string sql =
                    "SELECT n.[Order], COALESCE(h.PrimaryId, ''), n.Payload " +
                    "FROM Notification n " +
                    "LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId " +
                    $"WHERE n.Type = 'toast' AND n.[Order] > {afterOrder} " +
                    "ORDER BY n.[Order] ASC LIMIT 6;";

                if (sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes(sql + "\0"), -1, out stmt, IntPtr.Zero) != SQLITE_OK || stmt == IntPtr.Zero)
                    return (maxOrder, items);

                while (sqlite3_step(stmt) == SQLITE_ROW)
                {
                    long order = sqlite3_column_int64(stmt, 0);
                    if (order > maxOrder) maxOrder = order;

                    IntPtr appIdPtr = sqlite3_column_text(stmt, 1);
                    string appId = appIdPtr != IntPtr.Zero ? (Marshal.PtrToStringUTF8(appIdPtr) ?? "") : "";

                    if (appId.Contains("Niobe", StringComparison.OrdinalIgnoreCase))
                        continue;

                    IntPtr blobPtr = sqlite3_column_blob(stmt, 2);
                    int blobLen = sqlite3_column_bytes(stmt, 2);
                    if (blobPtr == IntPtr.Zero || blobLen <= 0)
                        continue;

                    byte[] rawBytes = new byte[blobLen];
                    Marshal.Copy(blobPtr, rawBytes, 0, blobLen);
                    string xml = Encoding.UTF8.GetString(rawBytes).TrimEnd('\0', ' ', '\r', '\n');

                    var parsed = ParseToastXml(order, appId, xml);
                    if (parsed != null)
                    {
                        items.Add(parsed);
                    }
                }
            }
            catch { }
            finally
            {
                if (stmt != IntPtr.Zero) try { sqlite3_finalize(stmt); } catch { }
                if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { }
            }

            return (maxOrder, items);
        }

        private string CopyDatabaseSnapshot()
        {
            try
            {
                Directory.CreateDirectory(_snapshotDir);
                string dstDb = Path.Combine(_snapshotDir, "wpndatabase.db");
                CopyFileShared(_wpnDbPath, dstDb);

                foreach (string suffix in new[] { "-wal", "-shm" })
                {
                    string srcSide = _wpnDbPath + suffix;
                    string dstSide = dstDb + suffix;
                    if (File.Exists(srcSide))
                    {
                        CopyFileShared(srcSide, dstSide);
                    }
                    else if (File.Exists(dstSide))
                    {
                        try { File.Delete(dstSide); } catch { }
                    }
                }
                return dstDb;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void CopyFileShared(string src, string dst)
        {
            using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }

        private static LocalWindowsNotification? ParseToastXml(long order, string appId, string xml)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(xml) || !xml.Contains("<toast", StringComparison.OrdinalIgnoreCase))
                    return null;

                var doc = XDocument.Parse(xml, LoadOptions.None);
                var textLines = new List<string>();
                foreach (var el in doc.Descendants("text"))
                {
                    string val = (el.Value ?? "").Trim();
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        textLines.Add(val);
                    }
                }

                if (textLines.Count == 0) return null;

                (string appName, string accentHex) = MapAppMetadata(appId);
                string title;
                string body;
                if (textLines.Count == 1)
                {
                    title = appName;
                    body = textLines[0];
                }
                else
                {
                    title = textLines[0];
                    body = string.Join(" · ", textLines.GetRange(1, textLines.Count - 1));
                }

                string? iconPath = null;
                foreach (var img in doc.Descendants("image"))
                {
                    string? src = img.Attribute("src")?.Value;
                    if (string.IsNullOrWhiteSpace(src)) continue;

                    if (src.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
                    {
                        src = Uri.UnescapeDataString(src.Substring(8)).Replace('/', '\\');
                    }
                    if (File.Exists(src))
                    {
                        iconPath = src;
                        if (string.Equals(img.Attribute("placement")?.Value, "appLogoOverride", StringComparison.OrdinalIgnoreCase))
                            break;
                    }
                }

                string? otp = SyncCryptoHelper.ExtractOtpCode(title, body);
                return new LocalWindowsNotification(order, appId, appName, title, body, accentHex, iconPath, otp);
            }
            catch
            {
                return null;
            }
        }

        public static (string DisplayName, string AccentHex, string AppKey) NormalizeAppInfo(string? appIdOrPackage, string? rawAppName = null)
        {
            string id = (appIdOrPackage ?? string.Empty).Trim();
            string raw = (rawAppName ?? string.Empty).Trim();
            string combined = $"{id} {raw}".ToLowerInvariant();

            if (!string.IsNullOrWhiteSpace(combined))
            {
                if (combined.Contains("telegram") || combined.Contains("ayugram") || combined.Contains("kotatogram") ||
                    combined.Contains("unigram") || combined.Contains("thunderdog") || combined.Contains("telegra"))
                    return ("Telegram", "#2AABEE", "telegram");
                if (combined.Contains("discord") || combined.Contains("vesktop") || combined.Contains("equibop") ||
                    combined.Contains("armcord") || combined.Contains("vencord"))
                    return ("Discord", "#5865F2", "discord");
                if (combined.Contains("whatsapp"))
                    return ("WhatsApp", "#25D366", "whatsapp");
                if (combined.Contains("vkontakte") || combined.Contains("com.vk.") || combined.Contains("vkmessenger") || combined.Contains("vk.com"))
                    return ("ВКонтакте", "#0077FF", "vk");
                if (combined.Contains("steam") || combined.Contains("valvesoftware"))
                    return ("Steam", "#66C0F4", "steam");
                if (combined.Contains("operagx"))
                    return ("Opera GX", "#FA1E4E", "opera");
                if (combined.Contains("opera"))
                    return ("Opera", "#FA1E4E", "opera");
                if (combined.Contains("yandex.browser") || combined.Contains("yandexbrowser") || combined.Contains("yandex"))
                    return ("Яндекс Браузер", "#FFCC00", "yandex");
                if (combined.Contains("chrome"))
                    return ("Chrome", "#4285F4", "chrome");
                if (combined.Contains("msedge") || combined.Contains("microsoftedge") || combined.Contains("edge"))
                    return ("Edge", "#0078D7", "edge");
                if (combined.Contains("firefox") || combined.Contains("mozilla"))
                    return ("Firefox", "#FF7139", "firefox");
                if (combined.Contains("spotify"))
                    return ("Spotify", "#1DB954", "spotify");
                if (combined.Contains("youtube"))
                    return ("YouTube", "#FF0000", "youtube");
                if (combined.Contains("twitch"))
                    return ("Twitch", "#9146FF", "twitch");
                if (combined.Contains("instagram"))
                    return ("Instagram", "#E1306C", "instagram");
                if (combined.Contains("tiktok") || combined.Contains("musically") || combined.Contains("ugc.trill"))
                    return ("TikTok", "#FE2C55", "tiktok");
                if (combined.Contains("outlook") || combined.Contains("windowscommunicationsapps") ||
                    combined.Contains("android.gm") || combined.Contains("gmail") || combined.Contains("thunderbird") || combined.Contains("mail"))
                    return ("Почта", "#0078D4", "mail");
                if (combined.Contains("viber"))
                    return ("Viber", "#7360F2", "viber");
                if (combined.Contains("skype"))
                    return ("Skype", "#00AFF0", "skype");
                if (combined.Contains("teams"))
                    return ("Teams", "#6264A7", "teams");
                if (combined.Contains("slack"))
                    return ("Slack", "#4A154B", "slack");
                if (combined.Contains("vscode") || combined.Contains("visual studio code"))
                    return ("VS Code", "#007ACC", "vscode");
                if (combined.Contains("defender") || combined.Contains("sechealth") || combined.Contains("security"))
                    return ("Безопасность Windows", "#5AC8FA", "windows");
                if (combined.Contains("windowsupdate"))
                    return ("Обновление Windows", "#5AC8FA", "windows");
                if (combined.Contains("explorer") || combined.Contains("autoplay") || combined.Contains("device"))
                    return ("Проводник", "#5AC8FA", "explorer");
                if (combined.Contains("bluetooth") || combined.Contains("bth"))
                    return ("Bluetooth", "#0A84FF", "bluetooth");
                if (combined.Contains("screensketch") || combined.Contains("snipping"))
                    return ("Ножницы", "#5AC8FA", "windows");
                if (combined.Contains("systemtoast") || combined.Contains("shellexperiencehost"))
                    return ("Windows", "#5AC8FA", "windows");
            }

            if (!string.IsNullOrWhiteSpace(raw))
            {
                string stripped = raw;
                if (stripped.StartsWith("Android · ", StringComparison.OrdinalIgnoreCase))
                    stripped = stripped.Substring("Android · ".Length).Trim();
                else if (stripped.StartsWith("iPhone · ", StringComparison.OrdinalIgnoreCase))
                    stripped = stripped.Substring("iPhone · ".Length).Trim();

                bool looksMessy =
                    stripped.Contains('{') || stripped.Contains('}') ||
                    stripped.Contains('\\') || stripped.Contains('!') ||
                    Regex.IsMatch(stripped, @"_[a-z0-9]{10,}$", RegexOptions.IgnoreCase) ||
                    Regex.IsMatch(stripped, @"^(com|org|net|ru|io)\.[a-z0-9_]+\.[a-z0-9_.]+$", RegexOptions.IgnoreCase);

                if (!looksMessy && !string.IsNullOrWhiteSpace(stripped))
                {
                    return (stripped, "#8EA2FF", stripped.ToLowerInvariant());
                }
            }

            if (!string.IsNullOrWhiteSpace(id))
            {
                string? regName = TryReadAppDisplayNameFromRegistry(id);
                if (!string.IsNullOrWhiteSpace(regName))
                {
                    return (regName, "#8EA2FF", regName.ToLowerInvariant());
                }
            }

            string clean = id;
            int bang = clean.IndexOf('!');
            if (bang > 0) clean = clean.Substring(0, bang);
            clean = Regex.Replace(clean, @"^\{[0-9A-Fa-f-]+\}\\", "");
            int slash = Math.Max(clean.LastIndexOf('\\'), clean.LastIndexOf('/'));
            if (slash >= 0 && slash < clean.Length - 1) clean = clean.Substring(slash + 1);
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(0, clean.Length - 4);
            clean = Regex.Replace(clean, @"_[a-z0-9]{10,15}$", "", RegexOptions.IgnoreCase);
            foreach (var prefix in new[] { "com.squirrel.", "Microsoft.", "Windows.", "com.", "org.", "net." })
            {
                if (clean.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    clean = clean.Substring(prefix.Length);
            }
            if (clean.Contains('.'))
            {
                string last = clean.Substring(clean.LastIndexOf('.') + 1);
                if (last.Length >= 2) clean = last;
            }
            clean = clean.Replace('_', ' ').Trim();
            if (string.IsNullOrWhiteSpace(clean)) return ("Windows", "#5AC8FA", "windows");
            if (char.IsLower(clean[0])) clean = char.ToUpper(clean[0]) + clean.Substring(1);
            return (clean, "#8EA2FF", clean.ToLowerInvariant());
        }

        private static string? TryReadAppDisplayNameFromRegistry(string appId)
        {
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using var key = root.OpenSubKey($@"Software\Classes\AppUserModelId\{appId}");
                    if (key == null) continue;
                    string? disp = key.GetValue("DisplayName") as string;
                    if (!string.IsNullOrWhiteSpace(disp) && !disp.StartsWith('@'))
                    {
                        return disp.Trim();
                    }
                }
                catch { }
            }
            return null;
        }

        private static (string appName, string accentHex) MapAppMetadata(string appId)
        {
            var (displayName, accentHex, _) = NormalizeAppInfo(appId);
            return (displayName, accentHex);
        }

        public bool TryFocusAppWindow(string appId, string appName) =>
            TryOpenOrFocusApp(appId, appName);

        public static bool TryOpenOrFocusApp(string? appId, string? appName)
        {
            try
            {
                var (displayName, _, appKey) = NormalizeAppInfo(appId, appName);
                string[] keywords = appKey switch
                {
                    "telegram" => new[] { "Telegram", "AyuGram", "Kotatogram", "Unigram" },
                    "discord" => new[] { "Discord", "Vesktop", "Equibop" },
                    "whatsapp" => new[] { "WhatsApp" },
                    "steam" => new[] { "steam", "steamwebhelper" },
                    "opera" => new[] { "opera" },
                    "chrome" => new[] { "chrome" },
                    "yandex" => new[] { "browser" },
                    "edge" => new[] { "msedge" },
                    "firefox" => new[] { "firefox" },
                    "spotify" => new[] { "Spotify" },
                    "vk" => new[] { "VKMessenger", "vk" },
                    "vscode" => new[] { "Code" },
                    _ => string.IsNullOrWhiteSpace(displayName) ? Array.Empty<string>() : new[] { displayName }
                };

                var matchedPids = new HashSet<uint>();
                string? matchedExePath = null;
                string idLower = (appId ?? string.Empty).ToLowerInvariant();

                var procs = Process.GetProcesses();
                try
                {
                    foreach (var p in procs)
                    {
                        try
                        {
                            string pName = p.ProcessName;
                            bool match = false;
                            foreach (string kw in keywords)
                            {
                                if (!string.IsNullOrWhiteSpace(kw) &&
                                    (pName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                                     (!string.IsNullOrEmpty(idLower) && pName.Length >= 4 && idLower.Contains(pName, StringComparison.OrdinalIgnoreCase))))
                                {
                                    match = true;
                                    break;
                                }
                            }
                            if (match)
                            {
                                matchedPids.Add((uint)p.Id);
                                if (matchedExePath == null)
                                {
                                    try
                                    {
                                        string? mod = p.MainModule?.FileName;
                                        if (!string.IsNullOrWhiteSpace(mod) && File.Exists(mod))
                                            matchedExePath = mod;
                                    }
                                    catch { }
                                }
                            }
                        }
                        catch { }
                    }
                }
                finally
                {
                    foreach (var p in procs) p.Dispose();
                }

                // Step 1: Active or minimized top-level window belonging to a matched PID
                if (matchedPids.Count > 0)
                {
                    IntPtr bestHwnd = IntPtr.Zero;
                    Win32.EnumWindows((hWnd, lParam) =>
                    {
                        Win32.GetWindowThreadProcessId(hWnd, out uint wPid);
                        if (!matchedPids.Contains(wPid)) return true;
                        bool visible = Win32.IsWindowVisible(hWnd);
                        bool iconic = Win32.IsIconic(hWnd);
                        if ((!visible && !iconic) || Win32.IsWindowCloaked(hWnd)) return true;

                        if (Win32.GetWindowRect(hWnd, out var rect) && (iconic || (rect.Width > 120 && rect.Height > 80)))
                        {
                            bestHwnd = hWnd;
                            return false;
                        }
                        return true;
                    }, IntPtr.Zero);

                    if (bestHwnd != IntPtr.Zero)
                    {
                        Win32.ShowWindow(bestHwnd, Win32.SW_RESTORE);
                        Win32.ShowWindow(bestHwnd, Win32.SW_SHOW);
                        Win32.SetForegroundWindow(bestHwnd);
                        return true;
                    }
                }

                // Step 2: App is running in system tray — re-launch its exe so single-instance restores the window
                if (!string.IsNullOrWhiteSpace(matchedExePath) && File.Exists(matchedExePath))
                {
                    Process.Start(new ProcessStartInfo(matchedExePath) { UseShellExecute = true });
                    return true;
                }

                // Step 3: UWP / Microsoft Store AppUserModelId
                if (!string.IsNullOrWhiteSpace(appId) && appId.Contains('!'))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{appId}") { UseShellExecute = true });
                    return true;
                }

                // Step 4: Registered desktop protocol URI (e.g. clicking a mobile Telegram/Discord notification)
                (string scheme, string uri)? proto = appKey switch
                {
                    "telegram" => ("tg", "tg://"),
                    "discord" => ("discord", "discord://"),
                    "whatsapp" => ("whatsapp", "whatsapp://"),
                    "steam" => ("steam", "steam://open/main"),
                    "spotify" => ("spotify", "spotify:"),
                    _ => null
                };
                if (proto != null)
                {
                    using var key = Registry.ClassesRoot.OpenSubKey(proto.Value.scheme);
                    if (key != null)
                    {
                        Process.Start(new ProcessStartInfo(proto.Value.uri) { UseShellExecute = true });
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public void Dispose()
        {
            _disposed = true;
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            RestoreQuietHoursIfNeeded();
            StopWatching();
        }
    }
}
