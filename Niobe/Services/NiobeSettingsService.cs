using System;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using Microsoft.Win32;

namespace Niobe.Services
{
    public sealed class HappServerConfig
    {
        public string Name { get; set; } = "";
        public string Flag { get; set; } = "";
        public string Host { get; set; } = "";
        public int Port { get; set; } = 443;
    }

    public sealed class NiobeSettings
    {
        // Appearance
        public string ThemePreset { get; set; } = "Obsidian";
        public string AccentHex { get; set; } = "#8EA2FF";
        public double PanelOpacity { get; set; } = 1.0;
        public double CornerRadius { get; set; } = 26.0;
        public double BorderBrightness { get; set; } = 0.35;
        public double IslandScale { get; set; } = 1.0;

        // Pill & Wave
        public bool ShowCompactClock { get; set; } = true;
        public bool ShowCompactWave { get; set; } = true;
        public bool ShowCompactCover { get; set; } = true;
        public bool ShowCompactStatus { get; set; } = true;
        public string CompactIndicatorMode { get; set; } = "Keyboard";
        public double TopOffset { get; set; } = 8.0;
        public string WaveStyle { get; set; } = "Rainbow";
        public bool AdaptivePlayerGlow { get; set; } = true;

        // Behavior & Fullscreen
        public string ExpandTrigger { get; set; } = "Hover";
        public int CollapseDelayMs { get; set; } = 320;
        public int HideTimerSeconds { get; set; } = 10;
        public string FullscreenMode { get; set; } = "Mini";
        public bool DesktopOnlyPillMode { get; set; } = true;
        public double WindowBarWidth { get; set; } = 136.0;

        // Modules, Clipboard & System
        public bool ShowHappVpn { get; set; } = true;
        public string HappVpnColorMode { get; set; } = "Accent";
        public string HappExePath { get; set; } = "";
        public string HappSubscriptionUrl { get; set; } = "";
        public List<HappServerConfig> HappServers { get; set; } = new();
        public bool ShowQuickTiles { get; set; } = true;
        public bool ShowTrackToasts { get; set; } = true;
        public bool ShowDiscordCallIsland { get; set; } = true;
        public bool ShowWindowsNotificationsInIsland { get; set; } = true;
        public string NotificationDisplayMode { get; set; } = "Toast"; // "Toast" | "Island"
        public bool SuppressDefaultWindowsToasts { get; set; } = true;
        public bool NotificationSoundEnabled { get; set; } = true;
        public string NotificationSoundPreset { get; set; } = "System"; // "System" | "Glass" | "Soft" | "Minimal" | "Studio" | "Dreamy" | "Organic" | "Custom"
        public double NotificationSoundVolume { get; set; } = 0.75;
        public string NotificationCustomSoundPath { get; set; } = "";
        public bool SuppressIslandNotifsInFullscreen { get; set; } = true;

        // Universal Music Auto-Pause (SMTC + WASAPI)
        public bool EnableMusicAutoPause { get; set; } = false;
        public int MusicAutoPauseVideoCooldownMs { get; set; } = 1000;
        public int MusicAutoPauseSilenceCooldownMs { get; set; } = 2500;

        // Optional Personal Actions & 2FA Tab
        public bool ShowActionsTab { get; set; } = true;

        // Main Footer Clock
        public bool ShowMainClock { get; set; } = true;
        public bool MainClock24Hour { get; set; } = true;
        public bool MainClockShowSeconds { get; set; } = false;
        public bool MainClockShowDate { get; set; } = true;
        public string MainClockStyle { get; set; } = "Pill"; // "Pill" | "Plain" | "Accent"
        public double MainClockFontSize { get; set; } = 11.5;
        public int TimerDefaultMinutes { get; set; } = 5;
        public int PomodoroFocusMinutes { get; set; } = 25;
        public int PomodoroBreakMinutes { get; set; } = 5;
        public bool TimerSoundEnabled { get; set; } = true;
        public string TimerSoundPreset { get; set; } = "Crystal"; // "Crystal" | "Chime" | "Pulse" | "Zen" | "Custom"
        public double TimerSoundVolume { get; set; } = 0.85;
        public int TimerSoundRepeat { get; set; } = 2;
        public string TimerCustomSoundPath { get; set; } = "";

        // Weather (Open-Meteo)
        public bool WeatherAutoLocation { get; set; } = true;
        public string WeatherCityName { get; set; } = "";
        public double WeatherLatitude { get; set; } = 0.0;
        public double WeatherLongitude { get; set; } = 0.0;
        public string WeatherTempUnit { get; set; } = "C"; // "C" | "F"
        public string WeatherWindUnit { get; set; } = "ms"; // "ms" | "kmh"
        public int WeatherRefreshMinutes { get; set; } = 30;
        public string CaptureProvider { get; set; } = "Niobe";
        public string ScreenshotsFolder { get; set; } = "";
        public string RecordingsFolder { get; set; } = "";
        public int RecordFps { get; set; } = 60;
        public string RecordQuality { get; set; } = "High";
        public bool RecordShowCursor { get; set; } = true;
        public bool RecordSystemAudio { get; set; } = true;
        public bool RecordMicrophone { get; set; } = false;
        public string RecordMicDeviceId { get; set; } = "";
        public double RecordMicGain { get; set; } = 1.0;
        public string RecordDefaultMode { get; set; } = "Region";
        public bool SwapMainColumns { get; set; } = false;
        public bool SwapLeftBlocks { get; set; } = false;
        public bool SwapRightBlocks { get; set; } = false;
        public List<string> MainBlockOrder { get; set; } = new();
        public double ExpandedWidth { get; set; } = 710.0;
        public double ExpandedHeight { get; set; } = 398.0;
        public double MainColumnSplit { get; set; } = 0.59;
        public double LeftRowSplit { get; set; } = 0.58;
        public double RightRowSplit { get; set; } = 0.54;
        public double QuickTileHeight { get; set; } = 48.0;
        public List<string> QuickTileOrder { get; set; } = new() { "crop", "fullscreen", "ocr", "qr", "record", "command" };
        public List<string> HiddenQuickTiles { get; set; } = new();
        public bool InterceptWinV { get; set; } = true;
        public int ClipboardHistoryLimit { get; set; } = 30;
        public bool ClipboardRmbPreview { get; set; } = true;
        public bool LaunchAtStartup { get; set; } = false;
        public int MonitorIndex { get; set; } = 0; // 0 = Primary / Auto

        // Niobe Sync (PC <-> Direct LAN / Linux SyncServer <-> Android)
        public bool SyncEnabled { get; set; } = false;
        public string SyncMode { get; set; } = ""; // "Direct" | "Server" (auto on upgrade)
        public int SyncDirectPort { get; set; } = 7890;
        public string SyncDeviceId { get; set; } = "";
        public string SyncDeviceName { get; set; } = "";
        public string SyncServerUrl { get; set; } = "";
        public string SyncLocalServerUrl { get; set; } = "";
        public string SyncSecret { get; set; } = "";
        public bool SyncClipboard { get; set; } = true;
        public bool SyncClipboardImages { get; set; } = true;
        public bool SyncNotifications { get; set; } = true;
        public bool SyncAutoCopyOtp { get; set; } = false;
        public bool SyncFiles { get; set; } = true;
        public string SyncDownloadsFolder { get; set; } = "";

        // iPhone ANCS Bluetooth LE notifications
        public bool IphoneAncsEnabled { get; set; } = false;
        public string IphoneAncsDeviceId { get; set; } = "";
    }

    public readonly record struct ThemePalette(
        Color PillBg,
        Color PillBgSecondary,
        Color CardBg,
        Color InnerBg,
        Color CardBorder,
        Color PillBorder,
        Color TextPrimary,
        Color TextSecondary,
        Color TextMuted,
        Color TileBg,
        Color TileBorder,
        Color TileHoverBg,
        Color NavActiveBg,
        bool IsLight,
        bool IsLiquidGlass,
        string DisplayName);

    public sealed class NiobeConfigBundle
    {
        public string Format { get; set; } = "NiobeConfig";
        public int SchemaVersion { get; set; } = 1;
        public string AppVersion { get; set; } = "";
        public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
        public bool SanitizedForSharing { get; set; }
        public NiobeSettings Settings { get; set; } = new();
        public List<QuickActionItem>? QuickActions { get; set; }
    }

    public sealed class NiobeSettingsService
    {
        private const string StartupRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupValueName = "Niobe";
        private readonly string _settingsPath;

        public NiobeSettings Current { get; private set; } = new();

        public static readonly (string Key, string Label, Color Swatch, bool IsLight, bool IsGlass)[] ThemePresets = new[]
        {
            ("LiquidGlass", "Жидкое стекло", Color.FromRgb(42, 62, 92), false, true),
            ("Obsidian", "Обсидиан", Color.FromRgb(10, 10, 14), false, false),
            ("OledBlack", "OLED", Color.FromRgb(0, 0, 0), false, false),
            ("Midnight", "Полночь", Color.FromRgb(14, 20, 42), false, false),
            ("Graphite", "Графит", Color.FromRgb(30, 31, 38), false, false),
            ("Ocean", "Океан", Color.FromRgb(11, 32, 44), false, false),
            ("Forest", "Лес", Color.FromRgb(12, 32, 22), false, false),
            ("Sunset", "Закат", Color.FromRgb(42, 18, 30), false, false),
            ("Snow", "Снег", Color.FromRgb(242, 244, 250), true, false),
            ("Sand", "Песок", Color.FromRgb(244, 236, 222), true, false),
            ("Mint", "Мята", Color.FromRgb(228, 245, 238), true, false),
            ("Lavender", "Лаванда", Color.FromRgb(236, 231, 250), true, false)
        };

        public static readonly string[] AccentPaletteHexes = new[]
        {
            "#8EA2FF",
            "#30D158",
            "#FF453A",
            "#FF9F0A",
            "#BF5AF2",
            "#5AC8FA",
            "#FF6482",
            "#FFFFFF"
        };

        public NiobeSettingsService()
        {
            string appDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Niobe");
            Directory.CreateDirectory(appDir);
            _settingsPath = Path.Combine(appDir, "settings.json");
        }

        public NiobeSettings Load()
        {
            try
            {
                if (File.Exists(_settingsPath))
                {
                    string json = File.ReadAllText(_settingsPath);
                    var loaded = JsonSerializer.Deserialize<NiobeSettings>(json);
                    if (loaded != null)
                    {
                        Current = ClampSettings(loaded);
                    }
                }
            }
            catch
            {
                Current = new NiobeSettings();
            }

            // Sync startup flag with actual Windows Run registry key
            Current.LaunchAtStartup = IsStartupEnabledInRegistry();
            Current = ClampSettings(Current);
            return Current;
        }

        public static string GetEffectiveSyncDownloadsFolder(NiobeSettings settings)
        {
            if (!string.IsNullOrWhiteSpace(settings.SyncDownloadsFolder))
            {
                return settings.SyncDownloadsFolder;
            }
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads",
                "Niobe");
        }

        public void Save()
        {
            try
            {
                Current = ClampSettings(Current);
                string json = JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true });
                string tempPath = _settingsPath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _settingsPath, overwrite: true);
            }
            catch { }
        }

        public void ResetToDefaults()
        {
            Current = ClampSettings(new NiobeSettings());
            ApplyStartupRegistry(false);
            Save();
        }

        public (bool Success, string Message) ExportConfigToFile(
            string filePath,
            bool sanitizeForSharing,
            IReadOnlyList<QuickActionItem>? quickActions = null)
        {
            try
            {
                string raw = JsonSerializer.Serialize(Current);
                var cloned = JsonSerializer.Deserialize<NiobeSettings>(raw) ?? new NiobeSettings();
                List<QuickActionItem>? exportedActions = null;

                if (quickActions != null && quickActions.Count > 0)
                {
                    string actionsRaw = JsonSerializer.Serialize(quickActions);
                    exportedActions = JsonSerializer.Deserialize<List<QuickActionItem>>(actionsRaw);
                }

                if (sanitizeForSharing)
                {
                    cloned.SyncEnabled = false;
                    cloned.SyncDeviceId = "";
                    cloned.SyncDeviceName = "";
                    cloned.SyncServerUrl = "";
                    cloned.SyncLocalServerUrl = "";
                    cloned.SyncSecret = "";
                    cloned.SyncDownloadsFolder = "";
                    cloned.IphoneAncsEnabled = false;
                    cloned.IphoneAncsDeviceId = "";
                    cloned.HappExePath = "";
                    cloned.HappSubscriptionUrl = "";
                    cloned.HappServers = new();
                    cloned.ScreenshotsFolder = "";
                    cloned.RecordingsFolder = "";
                    cloned.RecordMicDeviceId = "";
                    cloned.NotificationCustomSoundPath = "";
                    cloned.TimerCustomSoundPath = "";
                    cloned.WeatherCityName = "";
                    cloned.WeatherLatitude = 0.0;
                    cloned.WeatherLongitude = 0.0;
                    cloned.WeatherAutoLocation = true;
                    cloned.LaunchAtStartup = false;

                    if (exportedActions != null)
                    {
                        exportedActions = exportedActions
                            .Where(a => a.Kind is QuickActionKind.DisplayResolution or QuickActionKind.OpenUrl or QuickActionKind.CopySnippet)
                            .Select(a =>
                            {
                                if (a.Kind == QuickActionKind.DisplayResolution)
                                    a.MonitorDeviceName = "";
                                return a;
                            })
                            .ToList();
                    }
                }

                var bundle = new NiobeConfigBundle
                {
                    Format = "NiobeConfig",
                    SchemaVersion = 1,
                    AppVersion = UpdateService.GetCurrentVersionString(),
                    ExportedAtUtc = DateTime.UtcNow,
                    SanitizedForSharing = sanitizeForSharing,
                    Settings = ClampSettings(cloned),
                    QuickActions = exportedActions
                };

                string json = JsonSerializer.Serialize(bundle, new JsonSerializerOptions { WriteIndented = true });
                string tempPath = filePath + ".tmp";
                File.WriteAllText(tempPath, json, System.Text.Encoding.UTF8);
                File.Move(tempPath, filePath, overwrite: true);

                return (true, sanitizeForSharing
                    ? $"Пресет сохранён (без личных ключей и путей): {Path.GetFileName(filePath)}"
                    : $"Полный бэкап сохранён: {Path.GetFileName(filePath)}");
            }
            catch (Exception ex)
            {
                return (false, $"Ошибка экспорта: {ex.Message}");
            }
        }

        public (bool Success, string Message, List<QuickActionItem>? ImportedQuickActions) ImportConfigFromFile(string filePath)
        {
            try
            {
                if (!File.Exists(filePath))
                    return (false, "Файл конфигурации не найден", null);

                string json = File.ReadAllText(filePath, System.Text.Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                    return (false, "Файл конфигурации пуст", null);

                NiobeSettings? importedSettings = null;
                List<QuickActionItem>? importedActions = null;
                bool isSanitized = false;

                using (var doc = JsonDocument.Parse(json))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                        return (false, "Неверный формат JSON", null);

                    if (root.TryGetProperty("Settings", out _))
                    {
                        var bundle = JsonSerializer.Deserialize<NiobeConfigBundle>(json, new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        });
                        if (bundle?.Settings == null)
                            return (false, "Повреждённый файл NiobeConfig", null);
                        importedSettings = bundle.Settings;
                        importedActions = bundle.QuickActions;
                        isSanitized = bundle.SanitizedForSharing;
                    }
                    else
                    {
                        importedSettings = JsonSerializer.Deserialize<NiobeSettings>(json, new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        });
                    }
                }

                if (importedSettings == null)
                    return (false, "Не удалось прочитать настройки из файла", null);

                // Preserve existing local credentials & hardware paths when importing a sanitized preset or empty fields
                var prev = Current;
                if (isSanitized || string.IsNullOrWhiteSpace(importedSettings.SyncSecret))
                {
                    importedSettings.SyncEnabled = prev.SyncEnabled;
                    importedSettings.SyncMode = prev.SyncMode;
                    importedSettings.SyncDeviceId = prev.SyncDeviceId;
                    importedSettings.SyncDeviceName = prev.SyncDeviceName;
                    importedSettings.SyncServerUrl = prev.SyncServerUrl;
                    importedSettings.SyncLocalServerUrl = prev.SyncLocalServerUrl;
                    importedSettings.SyncSecret = prev.SyncSecret;
                    importedSettings.SyncDownloadsFolder = prev.SyncDownloadsFolder;
                }
                if (isSanitized || (string.IsNullOrWhiteSpace(importedSettings.HappExePath) && string.IsNullOrWhiteSpace(importedSettings.HappSubscriptionUrl) && (importedSettings.HappServers == null || importedSettings.HappServers.Count == 0)))
                {
                    importedSettings.HappExePath = prev.HappExePath;
                    importedSettings.HappSubscriptionUrl = prev.HappSubscriptionUrl;
                    importedSettings.HappServers = prev.HappServers ?? new();
                }
                if (isSanitized || string.IsNullOrWhiteSpace(importedSettings.IphoneAncsDeviceId))
                {
                    importedSettings.IphoneAncsEnabled = prev.IphoneAncsEnabled;
                    importedSettings.IphoneAncsDeviceId = prev.IphoneAncsDeviceId;
                }
                if (isSanitized || string.IsNullOrWhiteSpace(importedSettings.ScreenshotsFolder))
                    importedSettings.ScreenshotsFolder = prev.ScreenshotsFolder;
                if (isSanitized || string.IsNullOrWhiteSpace(importedSettings.RecordingsFolder))
                    importedSettings.RecordingsFolder = prev.RecordingsFolder;
                if (isSanitized || string.IsNullOrWhiteSpace(importedSettings.RecordMicDeviceId))
                    importedSettings.RecordMicDeviceId = prev.RecordMicDeviceId;
                if (isSanitized || string.IsNullOrWhiteSpace(importedSettings.NotificationCustomSoundPath))
                    importedSettings.NotificationCustomSoundPath = prev.NotificationCustomSoundPath;
                if (isSanitized || string.IsNullOrWhiteSpace(importedSettings.TimerCustomSoundPath))
                    importedSettings.TimerCustomSoundPath = prev.TimerCustomSoundPath;
                if (isSanitized)
                {
                    importedSettings.WeatherAutoLocation = prev.WeatherAutoLocation;
                    importedSettings.WeatherCityName = prev.WeatherCityName;
                    importedSettings.WeatherLatitude = prev.WeatherLatitude;
                    importedSettings.WeatherLongitude = prev.WeatherLongitude;
                    importedSettings.LaunchAtStartup = prev.LaunchAtStartup;
                }

                Current = ClampSettings(importedSettings);
                Save();

                return (true, isSanitized
                    ? "Пресет импортирован ✓ (твои Sync/VPN/пути сохранены)"
                    : "Конфиг импортирован ✓", importedActions);
            }
            catch (Exception ex)
            {
                return (false, $"Ошибка импорта: {ex.Message}", null);
            }
        }

        public bool IsStartupEnabledInRegistry()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(StartupRegPath, false);
                return key?.GetValue(StartupValueName) is string val && !string.IsNullOrWhiteSpace(val);
            }
            catch
            {
                return Current.LaunchAtStartup;
            }
        }

        public void ApplyStartupRegistry(bool enable)
        {
            Current.LaunchAtStartup = enable;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(StartupRegPath, true);
                if (key == null) return;

                if (enable)
                {
                    string? exePath = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exePath))
                    {
                        key.SetValue(StartupValueName, $"\"{exePath}\"");
                    }
                }
                else
                {
                    key.DeleteValue(StartupValueName, false);
                }
            }
            catch { }
        }

        public static Color ParseHexColor(string? hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            try
            {
                var obj = ColorConverter.ConvertFromString(hex.Trim());
                if (obj is Color c) return c;
            }
            catch { }
            return fallback;
        }

        public static ThemePalette GetThemeColors(string preset, double opacity, double borderBrightness)
        {
            opacity = Math.Clamp(opacity, 0.70, 1.0);
            borderBrightness = Math.Clamp(borderBrightness, 0.0, 1.0);

            if (string.Equals(preset, "Glass", StringComparison.OrdinalIgnoreCase))
                preset = "LiquidGlass";

            Color pillBase;
            Color pillSecondary;
            Color cardBase;
            Color innerBase;
            bool isLight = false;
            bool isLiquidGlass = false;
            string name;

            switch (preset)
            {
                case "LiquidGlass":
                    pillBase = Color.FromRgb(20, 29, 46);
                    pillSecondary = Color.FromRgb(30, 43, 66);
                    cardBase = Color.FromRgb(26, 36, 56);
                    innerBase = Color.FromRgb(36, 49, 74);
                    isLiquidGlass = true;
                    name = "Жидкое стекло";
                    break;
                case "OledBlack":
                    pillBase = Color.FromRgb(0, 0, 0);
                    pillSecondary = Color.FromRgb(4, 4, 6);
                    cardBase = Color.FromRgb(7, 7, 9);
                    innerBase = Color.FromRgb(12, 12, 15);
                    name = "OLED";
                    break;
                case "Midnight":
                    pillBase = Color.FromRgb(10, 13, 24);
                    pillSecondary = Color.FromRgb(15, 20, 38);
                    cardBase = Color.FromRgb(16, 20, 34);
                    innerBase = Color.FromRgb(22, 27, 44);
                    name = "Полночь";
                    break;
                case "Graphite":
                    pillBase = Color.FromRgb(20, 20, 24);
                    pillSecondary = Color.FromRgb(27, 28, 34);
                    cardBase = Color.FromRgb(28, 28, 34);
                    innerBase = Color.FromRgb(35, 35, 42);
                    name = "Графит";
                    break;
                case "Ocean":
                    pillBase = Color.FromRgb(8, 22, 32);
                    pillSecondary = Color.FromRgb(13, 34, 48);
                    cardBase = Color.FromRgb(14, 30, 42);
                    innerBase = Color.FromRgb(20, 40, 54);
                    name = "Океан";
                    break;
                case "Forest":
                    pillBase = Color.FromRgb(9, 22, 16);
                    pillSecondary = Color.FromRgb(14, 34, 24);
                    cardBase = Color.FromRgb(14, 30, 21);
                    innerBase = Color.FromRgb(20, 40, 29);
                    name = "Лес";
                    break;
                case "Sunset":
                    pillBase = Color.FromRgb(28, 12, 22);
                    pillSecondary = Color.FromRgb(44, 19, 32);
                    cardBase = Color.FromRgb(36, 17, 28);
                    innerBase = Color.FromRgb(46, 23, 36);
                    name = "Закат";
                    break;
                case "Snow":
                    pillBase = Color.FromRgb(242, 244, 250);
                    pillSecondary = Color.FromRgb(234, 237, 246);
                    cardBase = Color.FromRgb(255, 255, 255);
                    innerBase = Color.FromRgb(236, 239, 246);
                    isLight = true;
                    name = "Снег";
                    break;
                case "Sand":
                    pillBase = Color.FromRgb(244, 236, 222);
                    pillSecondary = Color.FromRgb(236, 226, 208);
                    cardBase = Color.FromRgb(252, 247, 238);
                    innerBase = Color.FromRgb(238, 228, 212);
                    isLight = true;
                    name = "Песок";
                    break;
                case "Mint":
                    pillBase = Color.FromRgb(228, 245, 238);
                    pillSecondary = Color.FromRgb(218, 238, 230);
                    cardBase = Color.FromRgb(246, 253, 249);
                    innerBase = Color.FromRgb(224, 241, 234);
                    isLight = true;
                    name = "Мята";
                    break;
                case "Lavender":
                    pillBase = Color.FromRgb(236, 231, 250);
                    pillSecondary = Color.FromRgb(227, 220, 245);
                    cardBase = Color.FromRgb(249, 246, 255);
                    innerBase = Color.FromRgb(232, 226, 247);
                    isLight = true;
                    name = "Лаванда";
                    break;
                default: // "Obsidian"
                    pillBase = Color.FromRgb(0, 0, 0);
                    pillSecondary = Color.FromRgb(10, 10, 14);
                    cardBase = Color.FromRgb(18, 18, 20);
                    innerBase = Color.FromRgb(22, 22, 26);
                    name = "Обсидиан";
                    break;
            }

            double effOpacity = isLiquidGlass ? Math.Min(opacity, 0.84) : opacity;
            byte alpha = isLiquidGlass
                ? (byte)Math.Clamp((int)Math.Round(effOpacity * 255.0), 150, 218)
                : (byte)Math.Clamp((int)Math.Round(effOpacity * 255.0), 165, 255);
            Color pillBg = Color.FromArgb(alpha, pillBase.R, pillBase.G, pillBase.B);
            Color pillBg2 = Color.FromArgb((byte)Math.Max(135, alpha - 14), pillSecondary.R, pillSecondary.G, pillSecondary.B);

            byte cardAlpha = isLiquidGlass
                ? (byte)Math.Clamp((int)Math.Round((effOpacity - 0.14) * 255.0), 140, 195)
                : (byte)Math.Clamp((int)Math.Round(Math.Min(1.0, opacity + 0.06) * 255.0), 180, 255);
            Color cardBg = Color.FromArgb(cardAlpha, cardBase.R, cardBase.G, cardBase.B);
            Color innerBg = Color.FromArgb(cardAlpha, innerBase.R, innerBase.G, innerBase.B);

            Color pillBorder;
            Color cardBorder;
            if (isLight)
            {
                byte borderAlpha = (byte)Math.Clamp((int)Math.Round(24 + borderBrightness * 56), 18, 90);
                pillBorder = Color.FromArgb(borderAlpha, 28, 32, 48);
                cardBorder = Color.FromArgb((byte)Math.Max(16, borderAlpha - 6), 28, 32, 48);
            }
            else if (isLiquidGlass)
            {
                byte glassRim = (byte)Math.Clamp((int)Math.Round(72 + borderBrightness * 95), 60, 185);
                pillBorder = Color.FromArgb(glassRim, 215, 232, 255);
                cardBorder = Color.FromArgb((byte)Math.Max(42, glassRim - 34), 195, 218, 255);
            }
            else
            {
                byte bPill = (byte)Math.Clamp((int)Math.Round(22 + borderBrightness * 68), 16, 120);
                byte bCard = (byte)Math.Clamp((int)Math.Round(24 + borderBrightness * 62), 18, 115);
                pillBorder = preset == "Midnight"
                    ? Color.FromRgb((byte)Math.Max(0, bPill - 4), bPill, (byte)Math.Min(255, bPill + 18))
                    : Color.FromRgb(bPill, bPill, (byte)Math.Min(255, bPill + 6));
                cardBorder = preset == "Midnight"
                    ? Color.FromRgb((byte)Math.Max(0, bCard - 4), bCard, (byte)Math.Min(255, bCard + 18))
                    : Color.FromRgb(bCard, bCard, (byte)Math.Min(255, bCard + 6));
            }

            Color textPrimary = isLight ? Color.FromRgb(21, 22, 30) : Color.FromRgb(245, 245, 250);
            Color textSecondary = isLight ? Color.FromRgb(68, 70, 86) : Color.FromRgb(192, 192, 206);
            Color textMuted = isLight ? Color.FromRgb(112, 116, 136) : Color.FromRgb(136, 136, 152);

            Color tileBg = isLight
                ? Color.FromArgb(248,
                    (byte)Math.Round(cardBase.R + (innerBase.R - cardBase.R) * 0.28),
                    (byte)Math.Round(cardBase.G + (innerBase.G - cardBase.G) * 0.28),
                    (byte)Math.Round(cardBase.B + (innerBase.B - cardBase.B) * 0.28))
                : (isLiquidGlass
                    ? Color.FromArgb(164, 30, 42, 64)
                    : (preset == "OledBlack" ? Color.FromArgb(cardAlpha, 14, 14, 18) : innerBg));
            Color tileBorder = isLight
                ? Color.FromArgb((byte)Math.Clamp((int)Math.Round(30 + borderBrightness * 48), 28, 84), 28, 32, 48)
                : (isLiquidGlass
                    ? cardBorder
                    : Color.FromRgb(
                        (byte)Math.Max(30, (int)cardBorder.R + 6),
                        (byte)Math.Max(30, (int)cardBorder.G + 6),
                        (byte)Math.Max(34, (int)cardBorder.B + 8)));
            Color tileHoverBg = isLight
                ? Color.FromArgb(255,
                    (byte)Math.Round(cardBase.R + (innerBase.R - cardBase.R) * 0.70),
                    (byte)Math.Round(cardBase.G + (innerBase.G - cardBase.G) * 0.70),
                    (byte)Math.Round(cardBase.B + (innerBase.B - cardBase.B) * 0.70))
                : (isLiquidGlass
                    ? Color.FromArgb(196, 46, 64, 96)
                    : (preset == "OledBlack"
                        ? Color.FromRgb(26, 26, 33)
                        : Color.FromRgb((byte)Math.Min(255, innerBase.R + 12), (byte)Math.Min(255, innerBase.G + 12), (byte)Math.Min(255, innerBase.B + 14))));
            Color navActiveBg = isLight
                ? Color.FromArgb(40, 20, 24, 38)
                : (isLiquidGlass ? Color.FromArgb(52, 255, 255, 255) : Color.FromRgb(34, 34, 42));

            return new ThemePalette(
                pillBg,
                pillBg2,
                cardBg,
                innerBg,
                cardBorder,
                pillBorder,
                textPrimary,
                textSecondary,
                textMuted,
                tileBg,
                tileBorder,
                tileHoverBg,
                navActiveBg,
                isLight,
                isLiquidGlass,
                name);
        }

        public static string GetEffectiveScreenshotsFolder(NiobeSettings s) =>
            !string.IsNullOrWhiteSpace(s.ScreenshotsFolder)
                ? s.ScreenshotsFolder
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");

        public static string GetEffectiveRecordingsFolder(NiobeSettings s) =>
            !string.IsNullOrWhiteSpace(s.RecordingsFolder)
                ? s.RecordingsFolder
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Niobe Captures");

        public static readonly string[] DefaultQuickTileOrder = new[]
        {
            "crop", "fullscreen", "ocr", "qr", "record", "command"
        };

        // Slot 0: Left-Top, Slot 1: Right-Top, Slot 2: Left-Bottom, Slot 3: Right-Bottom
        public static readonly string[] DefaultMainBlockOrder = new[]
        {
            "player", "tiles", "volume", "vpn"
        };

        private static NiobeSettings ClampSettings(NiobeSettings s)
        {
            s.PanelOpacity = Math.Clamp(s.PanelOpacity, 0.70, 1.0);
            s.CornerRadius = Math.Clamp(s.CornerRadius, 14.0, 30.0);
            s.BorderBrightness = Math.Clamp(s.BorderBrightness, 0.0, 1.0);
            s.IslandScale = Math.Clamp(Math.Round((s.IslandScale <= 0 ? 1.0 : s.IslandScale) * 20.0) / 20.0, 0.80, 1.30);
            s.TopOffset = Math.Clamp(s.TopOffset, 0.0, 24.0);
            s.CollapseDelayMs = Math.Clamp(s.CollapseDelayMs, 150, 1000);
            s.HideTimerSeconds = Math.Clamp(s.HideTimerSeconds, 5, 120);
            s.TimerDefaultMinutes = Math.Clamp(s.TimerDefaultMinutes <= 0 ? 5 : s.TimerDefaultMinutes, 1, 180);
            s.PomodoroFocusMinutes = Math.Clamp(s.PomodoroFocusMinutes <= 0 ? 25 : s.PomodoroFocusMinutes, 5, 90);
            s.PomodoroBreakMinutes = Math.Clamp(s.PomodoroBreakMinutes <= 0 ? 5 : s.PomodoroBreakMinutes, 1, 30);
            s.ClipboardHistoryLimit = Math.Clamp(s.ClipboardHistoryLimit, 5, 100);
            s.RecordFps = s.RecordFps <= 30 ? 30 : 60;
            s.RecordMicGain = Math.Clamp(s.RecordMicGain, 0.5, 2.0);
            if (s.MonitorIndex < 0) s.MonitorIndex = 0;

            s.CompactIndicatorMode = s.CompactIndicatorMode switch
            {
                "Keyboard" or "Vpn" or "System" or "Off" => s.CompactIndicatorMode,
                _ => "Keyboard"
            };

            s.ExpandedWidth = Math.Clamp(Math.Round(s.ExpandedWidth), 640.0, 900.0);
            s.ExpandedHeight = Math.Clamp(Math.Round(s.ExpandedHeight), 360.0, 540.0);
            s.MainColumnSplit = Math.Clamp(s.MainColumnSplit, 0.35, 0.70);
            s.LeftRowSplit = Math.Clamp(s.LeftRowSplit, 0.30, 0.75);
            s.RightRowSplit = Math.Clamp(s.RightRowSplit, 0.30, 0.75);
            s.QuickTileHeight = Math.Clamp(Math.Round(s.QuickTileHeight), 36.0, 68.0);

            if (s.MainBlockOrder == null || s.MainBlockOrder.Count == 0)
            {
                string lt = s.SwapLeftBlocks ? "volume" : "player";
                string lb = s.SwapLeftBlocks ? "player" : "volume";
                string rt = s.SwapRightBlocks ? "vpn" : "tiles";
                string rb = s.SwapRightBlocks ? "tiles" : "vpn";
                s.MainBlockOrder = s.SwapMainColumns
                    ? new List<string> { rt, lt, rb, lb }
                    : new List<string> { lt, rt, lb, rb };
            }

            var cleanedBlocks = new List<string>(DefaultMainBlockOrder.Length);
            foreach (string id in s.MainBlockOrder)
            {
                if (Array.IndexOf(DefaultMainBlockOrder, id) >= 0 && !cleanedBlocks.Contains(id))
                    cleanedBlocks.Add(id);
            }
            foreach (string defId in DefaultMainBlockOrder)
            {
                if (!cleanedBlocks.Contains(defId))
                    cleanedBlocks.Add(defId);
            }
            s.MainBlockOrder = cleanedBlocks;

            s.QuickTileOrder ??= new List<string>();
            var cleanedOrder = new List<string>(DefaultQuickTileOrder.Length);
            foreach (string id in s.QuickTileOrder)
            {
                if (Array.IndexOf(DefaultQuickTileOrder, id) >= 0 && !cleanedOrder.Contains(id))
                    cleanedOrder.Add(id);
            }
            foreach (string defId in DefaultQuickTileOrder)
            {
                if (!cleanedOrder.Contains(defId))
                    cleanedOrder.Add(defId);
            }
            s.QuickTileOrder = cleanedOrder;

            s.HiddenQuickTiles ??= new List<string>();
            s.HiddenQuickTiles = s.HiddenQuickTiles
                .Where(id => Array.IndexOf(DefaultQuickTileOrder, id) >= 0)
                .Distinct()
                .ToList();
            s.HappExePath = (s.HappExePath ?? "").Trim();
            s.HappSubscriptionUrl = (s.HappSubscriptionUrl ?? "").Trim();
            s.HappVpnColorMode = string.Equals(s.HappVpnColorMode, "Green", StringComparison.OrdinalIgnoreCase)
                ? "Green"
                : "Accent";
            s.SyncDeviceId = string.IsNullOrWhiteSpace(s.SyncDeviceId) ? Guid.NewGuid().ToString("N") : s.SyncDeviceId.Trim();
            s.SyncDeviceName = string.IsNullOrWhiteSpace(s.SyncDeviceName) ? Environment.MachineName : s.SyncDeviceName.Trim();
            s.SyncServerUrl = (s.SyncServerUrl ?? "").Trim().TrimEnd('/');
            s.SyncLocalServerUrl = (s.SyncLocalServerUrl ?? "").Trim().TrimEnd('/');
            s.SyncSecret = (s.SyncSecret ?? "").Trim();
            s.SyncDownloadsFolder = (s.SyncDownloadsFolder ?? "").Trim();
            s.SyncDirectPort = Math.Clamp(s.SyncDirectPort <= 0 ? 7890 : s.SyncDirectPort, 1024, 65535);
            if (!string.Equals(s.SyncMode, "Direct", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(s.SyncMode, "Server", StringComparison.OrdinalIgnoreCase))
            {
                bool hasConfiguredServer = !string.IsNullOrEmpty(s.SyncServerUrl) || !string.IsNullOrEmpty(s.SyncLocalServerUrl);
                s.SyncMode = hasConfiguredServer ? "Server" : "Direct";
            }
            else
            {
                s.SyncMode = string.Equals(s.SyncMode, "Server", StringComparison.OrdinalIgnoreCase) ? "Server" : "Direct";
            }
            s.HappServers ??= new List<HappServerConfig>();
            var cleanedServers = new List<HappServerConfig>(s.HappServers.Count);
            foreach (var srv in s.HappServers)
            {
                if (srv == null) continue;
                string name = (srv.Name ?? "").Trim();
                string host = (srv.Host ?? "").Trim();
                if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(host)) continue;
                cleanedServers.Add(new HappServerConfig
                {
                    Name = string.IsNullOrEmpty(name) ? host : name,
                    Flag = (srv.Flag ?? "").Trim(),
                    Host = host,
                    Port = (srv.Port >= 1 && srv.Port <= 65535) ? srv.Port : 443
                });
            }
            s.HappServers = cleanedServers;

            if (s.HiddenQuickTiles.Count >= DefaultQuickTileOrder.Length)
            {
                s.HiddenQuickTiles.RemoveAt(s.HiddenQuickTiles.Count - 1);
            }

            return s;
        }
    }
}
