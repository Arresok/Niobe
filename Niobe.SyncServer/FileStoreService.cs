using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Niobe.Sync.Protocol;

namespace Niobe.SyncServer
{
    public sealed class StoredFileMeta
    {
        public string FileId { get; init; } = string.Empty;
        public string RoomId { get; init; } = "default";
        public string FileName { get; init; } = string.Empty;
        public string MimeType { get; init; } = "application/octet-stream";
        public long SizeBytes { get; init; }
        public string Sha256 { get; init; } = string.Empty;
        public string DiskPath { get; init; } = string.Empty;
        public DateTimeOffset ExpiresAtUtc { get; init; }
    }

    public sealed class FileStoreService
    {
        private static readonly Regex SafeIdRegex = new(@"^[a-zA-Z0-9]{1,64}$", RegexOptions.Compiled);
        private readonly ConcurrentDictionary<string, StoredFileMeta> _files = new();
        private readonly string _uploadsDir;
        private readonly TimeSpan _ttl;

        public FileStoreService(string dataDir, int ttlMinutes)
        {
            _uploadsDir = Path.Combine(dataDir, "uploads");
            Directory.CreateDirectory(_uploadsDir);
            _ttl = TimeSpan.FromMinutes(Math.Clamp(ttlMinutes, 1, 1440));
        }

        public async Task<FileOfferPayload> SaveUploadAsync(
            Stream body,
            string? rawFileName,
            string? mimeType,
            long maxBytes,
            string roomId,
            CancellationToken ct)
        {
            string safeName = string.IsNullOrWhiteSpace(rawFileName)
                ? $"file_{DateTime.UtcNow:yyyyMMdd_HHmmss}.bin"
                : Path.GetFileName(rawFileName.Trim());
            if (string.IsNullOrWhiteSpace(safeName))
                safeName = "file.bin";

            string fileId = Guid.NewGuid().ToString("N");
            string diskPath = Path.Combine(_uploadsDir, fileId + ".bin");

            long totalRead = 0;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[64 * 1024];

            try
            {
                await using (var fs = new FileStream(diskPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                {
                    while (true)
                    {
                        int read = await body.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                        if (read <= 0) break;

                        totalRead += read;
                        if (totalRead > maxBytes)
                        {
                            throw new InvalidOperationException($"File exceeds limit of {maxBytes / (1024 * 1024)} MB");
                        }

                        sha.AppendData(buffer, 0, read);
                        await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                    }
                }
            }
            catch
            {
                try { if (File.Exists(diskPath)) File.Delete(diskPath); } catch { }
                throw;
            }

            string shaHex = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            string resolvedMime = string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType.Trim();

            var meta = new StoredFileMeta
            {
                FileId = fileId,
                RoomId = string.IsNullOrWhiteSpace(roomId) ? "default" : roomId,
                FileName = safeName,
                MimeType = resolvedMime,
                SizeBytes = totalRead,
                Sha256 = shaHex,
                DiskPath = diskPath,
                ExpiresAtUtc = DateTimeOffset.UtcNow.Add(_ttl)
            };

            _files[fileId] = meta;

            return new FileOfferPayload
            {
                FileId = fileId,
                FileName = safeName,
                SizeBytes = totalRead,
                MimeType = resolvedMime,
                DownloadPath = $"/files/{fileId}",
                Sha256 = shaHex
            };
        }

        public bool TryGetFile(string fileId, string roomId, out StoredFileMeta? meta)
        {
            meta = null;
            if (string.IsNullOrWhiteSpace(fileId) || !SafeIdRegex.IsMatch(fileId))
                return false;

            if (!_files.TryGetValue(fileId, out var found))
                return false;

            if (!string.Equals(found.RoomId, roomId, StringComparison.OrdinalIgnoreCase))
                return false;

            if (found.ExpiresAtUtc <= DateTimeOffset.UtcNow || !File.Exists(found.DiskPath))
            {
                RemoveEntry(fileId, found.DiskPath);
                return false;
            }

            meta = found;
            return true;
        }

        public int CleanupExpired()
        {
            int removed = 0;
            var now = DateTimeOffset.UtcNow;
            foreach (var kv in _files)
            {
                if (kv.Value.ExpiresAtUtc <= now || !File.Exists(kv.Value.DiskPath))
                {
                    RemoveEntry(kv.Key, kv.Value.DiskPath);
                    removed++;
                }
            }
            return removed;
        }

        private void RemoveEntry(string fileId, string diskPath)
        {
            _files.TryRemove(fileId, out _);
            try
            {
                if (File.Exists(diskPath))
                    File.Delete(diskPath);
            }
            catch { }
        }
    }

    public sealed class FileCleanupWorker : BackgroundService
    {
        private readonly FileStoreService _store;

        public FileCleanupWorker(FileStoreService store)
        {
            _store = store;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
                    _store.CleanupExpired();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch { }
            }
        }
    }
}
