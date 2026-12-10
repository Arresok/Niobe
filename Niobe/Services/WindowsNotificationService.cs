using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Xml.Linq;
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
        }

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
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

        private static (string appName, string accentHex) MapAppMetadata(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId)) return ("Windows", "#5AC8FA");

            if (appId.Contains("Telegram", StringComparison.OrdinalIgnoreCase)) return ("Telegram", "#2AABEE");
            if (appId.Contains("Discord", StringComparison.OrdinalIgnoreCase) || appId.Contains("Vesktop", StringComparison.OrdinalIgnoreCase))
                return ("Discord", "#5865F2");
            if (appId.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase)) return ("WhatsApp", "#25D366");
            if (appId.Contains("Steam", StringComparison.OrdinalIgnoreCase)) return ("Steam", "#66C0F4");
            if (appId.Contains("Opera", StringComparison.OrdinalIgnoreCase)) return ("Opera", "#FA1E4E");
            if (appId.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return ("Chrome", "#4285F4");
            if (appId.Contains("MSEdge", StringComparison.OrdinalIgnoreCase) || appId.Contains("Edge", StringComparison.OrdinalIgnoreCase))
                return ("Edge", "#0078D7");
            if (appId.Contains("Firefox", StringComparison.OrdinalIgnoreCase)) return ("Firefox", "#FF7139");
            if (appId.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return ("Spotify", "#1DB954");
            if (appId.Contains("Outlook", StringComparison.OrdinalIgnoreCase) || appId.Contains("Mail", StringComparison.OrdinalIgnoreCase))
                return ("Почта", "#0078D4");
            if (appId.Contains("SystemToast", StringComparison.OrdinalIgnoreCase) || appId.Contains("Security", StringComparison.OrdinalIgnoreCase))
                return ("Windows", "#5AC8FA");

            string clean = appId;
            int bang = clean.IndexOf('!');
            if (bang > 0) clean = clean.Substring(0, bang);
            int slash = Math.Max(clean.LastIndexOf('\\'), clean.LastIndexOf('/'));
            if (slash >= 0 && slash < clean.Length - 1) clean = clean.Substring(slash + 1);
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(0, clean.Length - 4);
            int dot = clean.IndexOf('.');
            if (dot > 0 && clean.Length > 18) clean = clean.Substring(clean.LastIndexOf('.') + 1);
            if (string.IsNullOrWhiteSpace(clean)) clean = "Windows";
            return (clean, "#8EA2FF");
        }

        public bool TryFocusAppWindow(string appId, string appName)
        {
            try
            {
                string[] keywords = appName switch
                {
                    "Telegram" => new[] { "Telegram" },
                    "Discord" => new[] { "Discord", "Vesktop", "Equibop" },
                    "WhatsApp" => new[] { "WhatsApp" },
                    "Steam" => new[] { "steam", "steamwebhelper" },
                    "Opera" => new[] { "opera" },
                    "Chrome" => new[] { "chrome" },
                    "Edge" => new[] { "msedge" },
                    "Firefox" => new[] { "firefox" },
                    "Spotify" => new[] { "Spotify" },
                    _ => new[] { appName }
                };

                var procs = Process.GetProcesses();
                try
                {
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (p.MainWindowHandle == IntPtr.Zero) continue;
                            bool match = false;
                            foreach (string kw in keywords)
                            {
                                if (!string.IsNullOrWhiteSpace(kw) &&
                                    (p.ProcessName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                                     appId.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                                {
                                    match = true;
                                    break;
                                }
                            }
                            if (match)
                            {
                                Win32.ShowWindow(p.MainWindowHandle, Win32.SW_RESTORE);
                                Win32.SetForegroundWindow(p.MainWindowHandle);
                                return true;
                            }
                        }
                        catch { }
                    }
                }
                finally
                {
                    foreach (var p in procs) p.Dispose();
                }
            }
            catch { }
            return false;
        }

        public void Dispose()
        {
            _disposed = true;
            StopWatching();
        }
    }
}
