using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Niobe.Sync.Protocol;
using Niobe.SyncServer;

var port = ReadIntEnv("NIOBE_SYNC_PORT", 7890, 1, 65535);
var maxFileMb = ReadIntEnv("NIOBE_SYNC_MAX_FILE_MB", 250, 1, 4096);
var fileTtlMin = ReadIntEnv("NIOBE_SYNC_FILE_TTL_MIN", 30, 1, 1440);
var multiRoomMode = string.Equals(Environment.GetEnvironmentVariable("NIOBE_SYNC_RELAY_MODE")?.Trim(), "multi", StringComparison.OrdinalIgnoreCase);
var dataDir = Path.GetFullPath(Environment.GetEnvironmentVariable("NIOBE_SYNC_DATA_DIR") ?? Path.Combine(AppContext.BaseDirectory, "data"));
Directory.CreateDirectory(dataDir);

var configPath = Path.Combine(dataDir, "server-config.json");
var envSecret = Environment.GetEnvironmentVariable("NIOBE_SYNC_SECRET")?.Trim();
string syncSecret = multiRoomMode ? string.Empty : LoadOrCreateSecret(configPath, envSecret, out _);
byte[] expectedKeyBytes = multiRoomMode ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(SyncCryptoHelper.ComputeAuthKey(syncSecret));
var roomKeyRegex = new Regex("^[0-9a-fA-F]{64}$", RegexOptions.Compiled);

var builder = WebApplication.CreateBuilder(args);
long maxFileBytes = maxFileMb * 1024L * 1024L;
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = maxFileBytes + 1024 * 1024;
    options.ListenAnyIP(port);
});

var hub = new SyncHub();
var fileStore = new FileStoreService(dataDir, fileTtlMin);
builder.Services.AddSingleton(hub);
builder.Services.AddSingleton(fileStore);
builder.Services.AddHostedService<FileCleanupWorker>();

var app = builder.Build();
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(25)
});

string appVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.6.0";

bool TryAuthorize(HttpRequest req, out string roomId)
{
    roomId = string.Empty;
    string? supplied = req.Headers["X-Niobe-Key"].ToString();
    if (string.IsNullOrWhiteSpace(supplied))
        supplied = req.Query["key"].ToString();
    if (string.IsNullOrWhiteSpace(supplied))
        return false;

    string trimmed = supplied.Trim();
    if (multiRoomMode)
    {
        if (!roomKeyRegex.IsMatch(trimmed))
            return false;
        roomId = trimmed.ToLowerInvariant();
        return true;
    }

    byte[] suppliedBytes = Encoding.UTF8.GetBytes(trimmed);
    if (suppliedBytes.Length == expectedKeyBytes.Length &&
        CryptographicOperations.FixedTimeEquals(suppliedBytes, expectedKeyBytes))
    {
        roomId = "default";
        return true;
    }
    return false;
}

app.MapGet("/health", () => Results.Json(new
{
    status = "ok",
    mode = multiRoomMode ? "multi" : "single",
    version = appVersion,
    onlineDevices = hub.GetOnlineDevicesSnapshot().Count
}, SyncJson.Options));

app.MapGet("/ws", async (HttpContext ctx) =>
{
    if (!TryAuthorize(ctx.Request, out string roomId))
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    await hub.HandleConnectionAsync(ws, roomId, ctx.RequestAborted);
});

app.MapGet("/api/devices", (HttpRequest req) =>
{
    if (!TryAuthorize(req, out string roomId))
        return Results.Unauthorized();

    return Results.Json(hub.GetOnlineDevicesSnapshot(roomId), SyncJson.Options);
});

app.MapPost("/files/upload", async (HttpRequest req) =>
{
    if (!TryAuthorize(req, out string roomId))
        return Results.Unauthorized();

    string? encodedName = req.Headers["X-File-Name"].ToString();
    string? fileName = string.IsNullOrWhiteSpace(encodedName) ? null : Uri.UnescapeDataString(encodedName);
    string? mimeType = req.Headers["X-Mime-Type"].ToString();

    try
    {
        var offer = await fileStore.SaveUploadAsync(req.Body, fileName, mimeType, maxFileBytes, roomId, req.HttpContext.RequestAborted);
        return Results.Json(offer, SyncJson.Options);
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
}).DisableRequestTimeout();

app.MapGet("/files/{fileId}", (HttpRequest req, string fileId) =>
{
    if (!TryAuthorize(req, out string roomId))
        return Results.Unauthorized();

    if (!fileStore.TryGetFile(fileId, roomId, out var meta) || meta == null)
        return Results.NotFound();

    return Results.File(meta.DiskPath, meta.MimeType, meta.FileName, enableRangeProcessing: true);
});

app.MapPost("/api/test-notification", async (HttpRequest req) =>
{
    if (!TryAuthorize(req, out string roomId))
        return Results.Unauthorized();

    TestNotificationRequest? body = null;
    try
    {
        body = await JsonSerializer.DeserializeAsync<TestNotificationRequest>(req.Body, SyncJson.Options);
    }
    catch { }

    string title = string.IsNullOrWhiteSpace(body?.Title) ? "Вход в аккаунт" : body.Title;
    string text = string.IsNullOrWhiteSpace(body?.Body) ? "Ваш код подтверждения: 482910. Никому не сообщайте этот код." : body.Body;
    string appName = string.IsNullOrWhiteSpace(body?.AppName) ? "Android SMS" : body.AppName;
    string fromName = string.IsNullOrWhiteSpace(body?.FromDeviceName) ? "Niobe SyncServer" : body.FromDeviceName;
    string? otp = string.IsNullOrWhiteSpace(body?.OtpCode) ? SyncCryptoHelper.ExtractOtpCode(title, text) : body.OtpCode;

    var notif = new NotificationSyncPayload
    {
        NotificationId = "test-" + Guid.NewGuid().ToString("N")[..8],
        AppPackage = "com.niobe.test",
        AppName = appName,
        Title = title,
        Body = text,
        CanReply = body?.CanReply ?? true,
        OtpCode = otp,
        AccentHex = "#8EA2FF",
        TimestampUtc = DateTimeOffset.UtcNow
    };

    string plainPayload = JsonSerializer.Serialize(notif, SyncJson.Options);
    var envelope = new SyncEnvelope
    {
        Type = SyncMessageTypes.Notification,
        FromDeviceId = "server-test",
        FromDeviceName = fromName,
        TimestampUtc = DateTimeOffset.UtcNow,
        Encrypted = !multiRoomMode,
        Payload = multiRoomMode ? plainPayload : SyncCryptoHelper.EncryptString(plainPayload, syncSecret)
    };

    await hub.BroadcastServerMessageAsync(envelope, roomId);
    return Results.Json(new { ok = true, notificationId = notif.NotificationId, onlineDevices = hub.GetOnlineDevicesSnapshot(roomId).Count }, SyncJson.Options);
});

Console.WriteLine("==========================================");
Console.WriteLine($" Niobe.SyncServer v{appVersion}");
Console.WriteLine($" Mode      : {(multiRoomMode ? "multi-room E2EE Relay" : "single-secret")}");
Console.WriteLine($" Listening : http://0.0.0.0:{port}");
Console.WriteLine($" Data dir  : {dataDir}");
Console.WriteLine($" Max file  : {maxFileMb} MB (TTL: {fileTtlMin} min)");
if (!multiRoomMode)
    Console.WriteLine($" SyncSecret: {syncSecret}");
Console.WriteLine("==========================================");

app.Run();

static int ReadIntEnv(string name, int fallback, int min, int max)
{
    string? val = Environment.GetEnvironmentVariable(name);
    return int.TryParse(val, out int parsed) ? Math.Clamp(parsed, min, max) : fallback;
}

static string LoadOrCreateSecret(string configPath, string? envSecret, out bool newlyGenerated)
{
    newlyGenerated = false;
    if (!string.IsNullOrEmpty(envSecret))
        return envSecret;

    try
    {
        if (File.Exists(configPath))
        {
            string raw = File.ReadAllText(configPath);
            var existing = JsonSerializer.Deserialize<ServerStoredConfig>(raw, SyncJson.Options);
            if (!string.IsNullOrWhiteSpace(existing?.SyncSecret))
                return existing.SyncSecret;
        }
    }
    catch { }

    newlyGenerated = true;
    string generated = SyncCryptoHelper.GenerateSecret();
    try
    {
        string json = JsonSerializer.Serialize(new ServerStoredConfig { SyncSecret = generated }, new JsonSerializerOptions(SyncJson.Options) { WriteIndented = true });
        File.WriteAllText(configPath, json);
    }
    catch { }
    return generated;
}

internal sealed class ServerStoredConfig
{
    public string SyncSecret { get; set; } = string.Empty;
}

internal sealed class TestNotificationRequest
{
    public string? AppName { get; set; }
    public string? Title { get; set; }
    public string? Body { get; set; }
    public bool? CanReply { get; set; }
    public string? OtpCode { get; set; }
    public string? FromDeviceName { get; set; }
}
