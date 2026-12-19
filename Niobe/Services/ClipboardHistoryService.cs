using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Niobe.Native;
using Niobe.Sync.Protocol;
using Windows.ApplicationModel.DataTransfer;
using WinRtClipboard = Windows.ApplicationModel.DataTransfer.Clipboard;
using WpfClipboard = System.Windows.Clipboard;

namespace Niobe.Services
{
    public sealed class ClipboardEntry
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public bool IsImage { get; set; }
        public string Text { get; set; } = "";
        public string? ImageCachePath { get; set; }
        public string? ImageHash { get; set; }
        public long ImageByteSize { get; set; }
        public int ImageWidth { get; set; }
        public int ImageHeight { get; set; }
        public bool HasImage => IsImage && !string.IsNullOrEmpty(ImageCachePath) && File.Exists(ImageCachePath);

        public byte[]? LoadImageBytes()
        {
            if (string.IsNullOrEmpty(ImageCachePath) || !File.Exists(ImageCachePath)) return null;
            try { return File.ReadAllBytes(ImageCachePath); }
            catch { return null; }
        }

        public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
        public string? SourceDeviceName { get; set; }
        public ClipboardHistoryItem? WinRtItem { get; set; }
    }

    internal sealed class PersistedClipboardItem
    {
        public string Id { get; set; } = "";
        public string Text { get; set; } = "";
        public DateTimeOffset Timestamp { get; set; }
    }

    public sealed class ClipboardHistoryService : IDisposable
    {
        private int _maxEntries = 30;
        private readonly object _sync = new();
        private readonly SemaphoreSlim _refreshGate = new(1, 1);
        private readonly List<ClipboardEntry> _entries = new();
        private readonly string _storagePath;
        private readonly string _imageCacheDir;
        private DateTime _suppressUntilUtc = DateTime.MinValue;
        private string _lastRemoteHash = string.Empty;
        private DateTime _lastRemoteHashUntilUtc = DateTime.MinValue;
        private bool _isSubscribed;
        private bool _disposed;

        public event EventHandler? HistoryUpdated;
        public event Action<ClipboardEntry>? LocalEntryCaptured;

        public ClipboardHistoryService()
        {
            string appDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Niobe");
            Directory.CreateDirectory(appDir);
            _storagePath = Path.Combine(appDir, "clipboard_history.json");
            _imageCacheDir = Path.Combine(appDir, "clip_cache");
            Directory.CreateDirectory(_imageCacheDir);
            CleanupAllCacheFilesSafe();
        }

        public List<ClipboardEntry> GetEntriesSnapshot()
        {
            lock (_sync)
            {
                return _entries.ToList();
            }
        }

        public void SetMaxEntries(int limit)
        {
            int clamped = Math.Clamp(limit, 5, 100);
            bool trimmed = false;
            lock (_sync)
            {
                _maxEntries = clamped;
                if (_entries.Count > _maxEntries)
                {
                    _entries.RemoveRange(_maxEntries, _entries.Count - _maxEntries);
                    CleanupUnusedCacheFilesLocked();
                    SavePersistedHistoryLocked();
                    trimmed = true;
                }
            }
            if (trimmed)
            {
                HistoryUpdated?.Invoke(this, EventArgs.Empty);
            }
        }

        public async Task InitializeAsync()
        {
            LoadPersistedHistory();
            CaptureCurrentClipboard();

            try
            {
                if (!_isSubscribed)
                {
                    WinRtClipboard.HistoryChanged += WinRtClipboard_HistoryChanged;
                    _isSubscribed = true;
                }
            }
            catch { }

            await RefreshAsync();
        }

        private void WinRtClipboard_HistoryChanged(object? sender, ClipboardHistoryChangedEventArgs e)
        {
            if (_disposed) return;
            _ = RefreshAsync();
        }

        public async Task RefreshAsync()
        {
            if (_disposed) return;

            await _refreshGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) return;

                try
                {
                    if (!WinRtClipboard.IsHistoryEnabled())
                    {
                        HistoryUpdated?.Invoke(this, EventArgs.Empty);
                        return;
                    }

                    var result = await WinRtClipboard.GetHistoryItemsAsync();
                    if (result.Status == ClipboardHistoryItemsResultStatus.Success && result.Items != null)
                    {
                        HashSet<string> knownIds;
                        lock (_sync)
                        {
                            knownIds = new HashSet<string>(
                                _entries.Where(e => !string.IsNullOrEmpty(e.Id) && (!e.IsImage || e.HasImage))
                                        .Select(e => e.Id),
                                StringComparer.Ordinal);
                        }

                        var extracted = new List<ClipboardEntry>();
                        int limit = Math.Min(result.Items.Count, 25);

                        for (int i = 0; i < limit; i++)
                        {
                            var item = result.Items[i];
                            if (!string.IsNullOrEmpty(item.Id) && knownIds.Contains(item.Id))
                                continue;

                            try
                            {
                                var content = item.Content;
                                if (content.Contains(StandardDataFormats.Text))
                                {
                                    string text = await content.GetTextAsync();
                                    if (!string.IsNullOrWhiteSpace(text))
                                    {
                                        extracted.Add(new ClipboardEntry
                                        {
                                            Id = item.Id,
                                            IsImage = false,
                                            Text = text,
                                            Timestamp = item.Timestamp,
                                            WinRtItem = item
                                        });
                                    }
                                }
                                else if (content.Contains(StandardDataFormats.Bitmap))
                                {
                                    var streamRef = await content.GetBitmapAsync();
                                    if (streamRef != null)
                                    {
                                        byte[]? bytes = await ReadStreamBytesAsync(streamRef);
                                        if (bytes != null && bytes.Length > 0)
                                        {
                                            (int w, int h) = GetImageDimensions(bytes);
                                            if (w <= 0 || h <= 0) continue;

                                            var (cachePath, hash, byteSize) = SaveImageToDiskCache(bytes);
                                            if (!string.IsNullOrEmpty(cachePath))
                                            {
                                                extracted.Add(new ClipboardEntry
                                                {
                                                    Id = item.Id,
                                                    IsImage = true,
                                                    ImageCachePath = cachePath,
                                                    ImageHash = hash,
                                                    ImageByteSize = byteSize,
                                                    ImageWidth = w,
                                                    ImageHeight = h,
                                                    Timestamp = item.Timestamp,
                                                    WinRtItem = item
                                                });
                                            }
                                        }
                                    }
                                }
                            }
                            catch { }
                        }

                        if (extracted.Count > 0)
                        {
                            lock (_sync)
                            {
                                for (int i = 0; i < extracted.Count; i++)
                                {
                                    UpsertEntryLocked(extracted[i], moveToTop: false);
                                }
                                SortEntriesByTimestampLocked();
                                SavePersistedHistoryLocked();
                            }
                        }
                    }
                }
                catch { }

                HistoryUpdated?.Invoke(this, EventArgs.Empty);
            }
            finally
            {
                _refreshGate.Release();
            }
        }

        public void OnClipboardUpdateMessage()
        {
            if (_disposed) return;
            if (DateTime.UtcNow < _suppressUntilUtc) return;

            if (CaptureCurrentClipboard(raiseLocalEvent: true))
            {
                HistoryUpdated?.Invoke(this, EventArgs.Empty);
            }
        }

        public void ApplyRemoteEntry(ClipboardSyncPayload payload, string fromDeviceName)
        {
            if (_disposed || payload == null) return;

            try
            {
                _suppressUntilUtc = DateTime.UtcNow.AddMilliseconds(900);

                if (string.Equals(payload.Kind, "image", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(payload.ImageBase64))
                {
                    byte[] bytes = Convert.FromBase64String(payload.ImageBase64);
                    var bmp = DecodeBitmapFromBytes(bytes);
                    if (bmp == null) return;

                    string hash = string.IsNullOrWhiteSpace(payload.ContentHash)
                        ? SyncCryptoHelper.ComputeSha256Hex(bytes)
                        : payload.ContentHash;
                    _lastRemoteHash = hash;
                    _lastRemoteHashUntilUtc = DateTime.UtcNow.AddSeconds(3);

                    WpfClipboard.SetImage(bmp);
                    var (cachePath, cachedHash, byteSize) = SaveImageToDiskCache(bytes);

                    var entry = new ClipboardEntry
                    {
                        IsImage = true,
                        ImageCachePath = cachePath,
                        ImageHash = cachedHash,
                        ImageByteSize = byteSize,
                        ImageWidth = payload.ImageWidth > 0 ? payload.ImageWidth : bmp.PixelWidth,
                        ImageHeight = payload.ImageHeight > 0 ? payload.ImageHeight : bmp.PixelHeight,
                        SourceDeviceName = fromDeviceName,
                        Timestamp = DateTimeOffset.Now
                    };

                    lock (_sync)
                    {
                        UpsertEntryLocked(entry, moveToTop: true);
                    }

                    HistoryUpdated?.Invoke(this, EventArgs.Empty);
                }
                else if (!string.IsNullOrWhiteSpace(payload.Text))
                {
                    string hash = string.IsNullOrWhiteSpace(payload.ContentHash)
                        ? SyncCryptoHelper.ComputeSha256Hex(payload.Text)
                        : payload.ContentHash;
                    _lastRemoteHash = hash;
                    _lastRemoteHashUntilUtc = DateTime.UtcNow.AddSeconds(3);

                    WpfClipboard.SetText(payload.Text, System.Windows.TextDataFormat.UnicodeText);

                    var entry = new ClipboardEntry
                    {
                        IsImage = false,
                        Text = payload.Text,
                        SourceDeviceName = fromDeviceName,
                        Timestamp = DateTimeOffset.Now
                    };

                    lock (_sync)
                    {
                        UpsertEntryLocked(entry, moveToTop: true);
                        SavePersistedHistoryLocked();
                    }

                    HistoryUpdated?.Invoke(this, EventArgs.Empty);
                }
            }
            catch { }
        }

        private bool CaptureCurrentClipboard(bool raiseLocalEvent = false)
        {
            ClipboardEntry? captured = null;
            string capturedHash = string.Empty;

            try
            {
                if (WpfClipboard.ContainsText())
                {
                    string text = WpfClipboard.GetText();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        capturedHash = SyncCryptoHelper.ComputeSha256Hex(text);
                        captured = new ClipboardEntry
                        {
                            IsImage = false,
                            Text = text,
                            Timestamp = DateTimeOffset.Now
                        };
                        lock (_sync)
                        {
                            UpsertEntryLocked(captured, moveToTop: true);
                            SavePersistedHistoryLocked();
                        }
                    }
                }
                else if (WpfClipboard.ContainsImage())
                {
                    var img = WpfClipboard.GetImage();
                    if (img != null)
                    {
                        byte[]? bytes = EncodeBitmapToPng(img);
                        if (bytes != null && bytes.Length > 0)
                        {
                            var (cachePath, hash, byteSize) = SaveImageToDiskCache(bytes, img);
                            capturedHash = hash;
                            captured = new ClipboardEntry
                            {
                                IsImage = true,
                                ImageCachePath = cachePath,
                                ImageHash = hash,
                                ImageByteSize = byteSize,
                                ImageWidth = img.PixelWidth,
                                ImageHeight = img.PixelHeight,
                                Timestamp = DateTimeOffset.Now
                            };
                            lock (_sync)
                            {
                                UpsertEntryLocked(captured, moveToTop: true);
                            }
                        }
                    }
                }
            }
            catch { }

            if (captured == null) return false;

            if (raiseLocalEvent)
            {
                bool isEcho = DateTime.UtcNow <= _lastRemoteHashUntilUtc &&
                              string.Equals(capturedHash, _lastRemoteHash, StringComparison.OrdinalIgnoreCase);
                if (!isEcho)
                {
                    LocalEntryCaptured?.Invoke(captured);
                }
            }

            return true;
        }

        public async Task PasteEntryAsync(ClipboardEntry entry)
        {
            if (_disposed || entry == null) return;

            _suppressUntilUtc = DateTime.UtcNow.AddMilliseconds(450);
            bool contentSet = false;

            if (entry.WinRtItem != null)
            {
                try
                {
                    var status = WinRtClipboard.SetHistoryItemAsContent(entry.WinRtItem);
                    contentSet = status == SetHistoryItemAsContentStatus.Success;
                }
                catch { }
            }

            if (!contentSet)
            {
                try
                {
                    if (entry.HasImage)
                    {
                        var bmp = DecodeBitmapFromFile(entry.ImageCachePath);
                        if (bmp != null)
                        {
                            WpfClipboard.SetImage(bmp);
                            contentSet = true;
                        }
                    }
                    else if (!string.IsNullOrEmpty(entry.Text))
                    {
                        WpfClipboard.SetText(entry.Text, System.Windows.TextDataFormat.UnicodeText);
                        contentSet = true;
                    }
                }
                catch { }
            }

            if (!contentSet) return;

            await Task.Delay(45);
            Win32.SimulateCtrlV();

            lock (_sync)
            {
                entry.Timestamp = DateTimeOffset.Now;
                UpsertEntryLocked(entry, moveToTop: true);
                SortEntriesByTimestampLocked();
                SavePersistedHistoryLocked();
            }

            HistoryUpdated?.Invoke(this, EventArgs.Empty);
        }

        public void DeleteEntry(ClipboardEntry entry)
        {
            if (_disposed || entry == null) return;

            if (entry.WinRtItem != null)
            {
                try
                {
                    WinRtClipboard.DeleteItemFromHistory(entry.WinRtItem);
                }
                catch { }
            }

            lock (_sync)
            {
                _entries.RemoveAll(e => ReferenceEquals(e, entry) || (!string.IsNullOrEmpty(entry.Id) && e.Id == entry.Id));
                CleanupUnusedCacheFilesLocked();
                SavePersistedHistoryLocked();
            }

            HistoryUpdated?.Invoke(this, EventArgs.Empty);
        }

        public void ClearAll()
        {
            if (_disposed) return;

            try
            {
                WinRtClipboard.ClearHistory();
            }
            catch { }

            lock (_sync)
            {
                _entries.Clear();
                CleanupUnusedCacheFilesLocked();
                SavePersistedHistoryLocked();
            }

            HistoryUpdated?.Invoke(this, EventArgs.Empty);
        }

        private void UpsertEntryLocked(ClipboardEntry incoming, bool moveToTop)
        {
            int existingIndex = -1;
            for (int i = 0; i < _entries.Count; i++)
            {
                var existing = _entries[i];
                if (!string.IsNullOrEmpty(incoming.Id) && existing.Id == incoming.Id)
                {
                    existingIndex = i;
                    break;
                }
                if (!incoming.IsImage && !existing.IsImage && existing.Text == incoming.Text)
                {
                    existingIndex = i;
                    break;
                }
                if (incoming.IsImage && existing.IsImage &&
                    ((!string.IsNullOrEmpty(incoming.ImageHash) &&
                      string.Equals(incoming.ImageHash, existing.ImageHash, StringComparison.OrdinalIgnoreCase)) ||
                     (existing.ImageWidth > 0 && existing.ImageHeight > 0 &&
                      existing.ImageWidth == incoming.ImageWidth &&
                      existing.ImageHeight == incoming.ImageHeight &&
                      Math.Abs((incoming.Timestamp - existing.Timestamp).TotalSeconds) <= 4.0)))
                {
                    existingIndex = i;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                var existing = _entries[existingIndex];
                if (incoming.WinRtItem != null) existing.WinRtItem = incoming.WinRtItem;
                if (!string.IsNullOrEmpty(incoming.Id)) existing.Id = incoming.Id;
                if (!string.IsNullOrEmpty(incoming.ImageCachePath) && File.Exists(incoming.ImageCachePath)) existing.ImageCachePath = incoming.ImageCachePath;
                if (!string.IsNullOrEmpty(incoming.ImageHash)) existing.ImageHash = incoming.ImageHash;
                if (incoming.ImageByteSize > 0) existing.ImageByteSize = incoming.ImageByteSize;
                if (incoming.ImageWidth > 0) existing.ImageWidth = incoming.ImageWidth;
                if (incoming.ImageHeight > 0) existing.ImageHeight = incoming.ImageHeight;
                if (!string.IsNullOrEmpty(incoming.SourceDeviceName)) existing.SourceDeviceName = incoming.SourceDeviceName;
                if (incoming.Timestamp > existing.Timestamp) existing.Timestamp = incoming.Timestamp;

                if (moveToTop && existingIndex > 0)
                {
                    _entries.RemoveAt(existingIndex);
                    _entries.Insert(0, existing);
                }
            }
            else
            {
                if (moveToTop)
                {
                    _entries.Insert(0, incoming);
                }
                else
                {
                    _entries.Add(incoming);
                }
            }

            SortEntriesByTimestampLocked();
        }

        private void SortEntriesByTimestampLocked()
        {
            _entries.Sort(static (a, b) => b.Timestamp.CompareTo(a.Timestamp));
            if (_entries.Count > _maxEntries)
            {
                _entries.RemoveRange(_maxEntries, _entries.Count - _maxEntries);
                CleanupUnusedCacheFilesLocked();
            }
        }

        private void LoadPersistedHistory()
        {
            try
            {
                if (!File.Exists(_storagePath)) return;
                string json = File.ReadAllText(_storagePath);
                var items = JsonSerializer.Deserialize<List<PersistedClipboardItem>>(json);
                if (items == null) return;

                lock (_sync)
                {
                    _entries.Clear();
                    foreach (var item in items.Take(_maxEntries))
                    {
                        if (!string.IsNullOrWhiteSpace(item.Text))
                        {
                            _entries.Add(new ClipboardEntry
                            {
                                Id = string.IsNullOrEmpty(item.Id) ? Guid.NewGuid().ToString("N") : item.Id,
                                IsImage = false,
                                Text = item.Text,
                                Timestamp = item.Timestamp
                            });
                        }
                    }
                    SortEntriesByTimestampLocked();
                }
            }
            catch { }
        }

        private void SavePersistedHistoryLocked()
        {
            try
            {
                var toSave = _entries
                    .Where(e => !e.IsImage && !string.IsNullOrWhiteSpace(e.Text))
                    .Take(_maxEntries)
                    .Select(e => new PersistedClipboardItem
                    {
                        Id = e.Id,
                        Text = e.Text,
                        Timestamp = e.Timestamp
                    })
                    .ToList();

                string json = JsonSerializer.Serialize(toSave, new JsonSerializerOptions { WriteIndented = false });
                File.WriteAllText(_storagePath, json);
            }
            catch { }
        }

        private static async Task<byte[]?> ReadStreamBytesAsync(global::Windows.Storage.Streams.IRandomAccessStreamReference streamRef)
        {
            try
            {
                using var readStream = await streamRef.OpenReadAsync();
                using var netStream = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(readStream);
                using var ms = new MemoryStream();
                await netStream.CopyToAsync(ms);
                return ms.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private static byte[]? EncodeBitmapToPng(BitmapSource source)
        {
            try
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(source));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                return ms.ToArray();
            }
            catch
            {
                return null;
            }
        }

        public static BitmapImage? DecodeBitmapFromBytes(byte[]? bytes, int decodePixelWidth = 0)
        {
            if (bytes == null || bytes.Length == 0) return null;
            try
            {
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                if (decodePixelWidth > 0)
                {
                    bmp.DecodePixelWidth = decodePixelWidth;
                }
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        public static BitmapImage? DecodeBitmapFromFile(string? filePath, int decodePixelWidth = 0)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                if (decodePixelWidth > 0)
                {
                    bmp.DecodePixelWidth = decodePixelWidth;
                }
                bmp.StreamSource = fs;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private static string ComputeCanonicalImageHash(BitmapSource bmp)
        {
            try
            {
                BitmapSource src = bmp;
                if (src.Format != PixelFormats.Bgra32)
                {
                    var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                    conv.Freeze();
                    src = conv;
                }

                int w = src.PixelWidth;
                int h = src.PixelHeight;
                if (w <= 0 || h <= 0) return string.Empty;

                int stride = w * 4;
                byte[] buf = new byte[8 + (stride * h)];
                BitConverter.TryWriteBytes(buf.AsSpan(0, 4), w);
                BitConverter.TryWriteBytes(buf.AsSpan(4, 4), h);
                src.CopyPixels(buf, stride, 8);
                return SyncCryptoHelper.ComputeSha256Hex(buf);
            }
            catch
            {
                return string.Empty;
            }
        }

        private (string? path, string hash, long size) SaveImageToDiskCache(byte[] rawBytes, BitmapSource? preDecoded = null)
        {
            try
            {
                byte[] bytes = rawBytes;
                bool isPng = rawBytes.Length >= 8 &&
                             rawBytes[0] == 0x89 &&
                             rawBytes[1] == 0x50 &&
                             rawBytes[2] == 0x4E &&
                             rawBytes[3] == 0x47;

                BitmapSource? decoded = preDecoded;
                if (!isPng)
                {
                    decoded ??= DecodeBitmapFromBytes(rawBytes);
                    if (decoded != null)
                    {
                        byte[]? pngBytes = EncodeBitmapToPng(decoded);
                        if (pngBytes != null && pngBytes.Length > 0)
                        {
                            bytes = pngBytes;
                        }
                    }
                }
                else if (decoded == null)
                {
                    decoded = DecodeBitmapFromBytes(bytes);
                }

                string hash = decoded != null ? ComputeCanonicalImageHash(decoded) : string.Empty;
                if (string.IsNullOrEmpty(hash))
                {
                    hash = SyncCryptoHelper.ComputeSha256Hex(bytes);
                }

                Directory.CreateDirectory(_imageCacheDir);
                string filePath = Path.Combine(_imageCacheDir, hash.Substring(0, 24) + ".img");
                if (!File.Exists(filePath))
                {
                    File.WriteAllBytes(filePath, bytes);
                }
                return (filePath, hash, bytes.LongLength);
            }
            catch
            {
                return (null, string.Empty, 0);
            }
        }

        private void CleanupUnusedCacheFilesLocked()
        {
            try
            {
                if (!Directory.Exists(_imageCacheDir)) return;
                var livePaths = new HashSet<string>(
                    _entries.Where(e => !string.IsNullOrEmpty(e.ImageCachePath)).Select(e => e.ImageCachePath!),
                    StringComparer.OrdinalIgnoreCase);

                var nowUtc = DateTime.UtcNow;
                foreach (string file in Directory.EnumerateFiles(_imageCacheDir, "*.img"))
                {
                    if (!livePaths.Contains(file))
                    {
                        try
                        {
                            if ((nowUtc - File.GetLastWriteTimeUtc(file)).TotalSeconds < 30.0)
                                continue;
                            File.Delete(file);
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private void CleanupAllCacheFilesSafe()
        {
            try
            {
                if (!Directory.Exists(_imageCacheDir)) return;
                foreach (string file in Directory.EnumerateFiles(_imageCacheDir, "*.img"))
                {
                    try { File.Delete(file); } catch { }
                }
            }
            catch { }
        }

        private static (int width, int height) GetImageDimensions(byte[] bytes)
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                var frame = BitmapFrame.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                return (frame.PixelWidth, frame.PixelHeight);
            }
            catch
            {
                return (0, 0);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_isSubscribed)
                {
                    WinRtClipboard.HistoryChanged -= WinRtClipboard_HistoryChanged;
                    _isSubscribed = false;
                }
            }
            catch { }
            try { _refreshGate.Dispose(); } catch { }
        }
    }
}
