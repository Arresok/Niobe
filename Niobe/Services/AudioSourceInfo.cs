using System;
using System.IO;
using System.Windows.Media;

namespace Niobe.Services
{
    public class AudioSourceInfo
    {
        public string RawAppId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = "UNKNOWN";
        public string VolumeLabel { get; set; } = "Медиа";
        public string BadgeText { get; set; } = "♫";
        public Color BrandColor { get; set; } = Color.FromRgb(124, 92, 252);
        public string[] ProcessKeywords { get; set; } = Array.Empty<string>();
        public bool IsYandexMusic => DisplayName == "YANDEX MUSIC";
        public bool IsSpotify => DisplayName == "SPOTIFY";
        public bool IsOperaGx => DisplayName == "OPERA GX";

        public static AudioSourceInfo FromAppIdOrProcess(string? appId, string? activeProcessName = null)
        {
            string id = (appId ?? "").Trim();
            string proc = (activeProcessName ?? "").Trim();
            string sig = (id + " " + proc).ToLowerInvariant();

            // 1. Opera GX
            if (sig.Contains("operagx") || 
                (sig.Contains("opera") && (sig.Contains("gx") || id.Contains("operagxwebbrowser", StringComparison.OrdinalIgnoreCase))))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "OPERA GX",
                    VolumeLabel = "Opera GX",
                    BadgeText = "GX",
                    BrandColor = Color.FromRgb(250, 30, 78), // Opera GX Neon Crimson
                    ProcessKeywords = new[] { "opera", "operagx" }
                };
            }

            // 2. Standard Opera
            if (sig.Contains("opera"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "OPERA",
                    VolumeLabel = "Opera",
                    BadgeText = "O",
                    BrandColor = Color.FromRgb(255, 27, 45),
                    ProcessKeywords = new[] { "opera" }
                };
            }

            // 3. Yandex Music / Yandex Browser
            if (sig.Contains("yandex") || sig.Contains("yandexmusic"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "YANDEX MUSIC",
                    VolumeLabel = "Яндекс Музыка",
                    BadgeText = "Я",
                    BrandColor = Color.FromRgb(255, 204, 0), // Yandex Gold Yellow
                    ProcessKeywords = new[] { "yandexmusic", "yandex", "browser" }
                };
            }

            // 4. Spotify
            if (sig.Contains("spotify"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "SPOTIFY",
                    VolumeLabel = "Spotify",
                    BadgeText = "♫",
                    BrandColor = Color.FromRgb(30, 215, 96), // Spotify Green
                    ProcessKeywords = new[] { "spotify" }
                };
            }

            // 5. Google Chrome
            if (sig.Contains("chrome"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "CHROME",
                    VolumeLabel = "Google Chrome",
                    BadgeText = "C",
                    BrandColor = Color.FromRgb(66, 133, 244), // Google Blue
                    ProcessKeywords = new[] { "chrome" }
                };
            }

            // 6. Microsoft Edge
            if (sig.Contains("edge") || sig.Contains("msedge"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "EDGE",
                    VolumeLabel = "Microsoft Edge",
                    BadgeText = "E",
                    BrandColor = Color.FromRgb(0, 120, 215), // Edge Blue
                    ProcessKeywords = new[] { "msedge", "edge" }
                };
            }

            // 7. Mozilla Firefox
            if (sig.Contains("firefox"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "FIREFOX",
                    VolumeLabel = "Mozilla Firefox",
                    BadgeText = "FF",
                    BrandColor = Color.FromRgb(255, 113, 57), // Firefox Orange
                    ProcessKeywords = new[] { "firefox" }
                };
            }

            // 8. Telegram
            if (sig.Contains("telegram"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "TELEGRAM",
                    VolumeLabel = "Telegram",
                    BadgeText = "TG",
                    BrandColor = Color.FromRgb(42, 171, 238), // Telegram Blue
                    ProcessKeywords = new[] { "telegram" }
                };
            }

            // 9. Discord
            if (sig.Contains("discord"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "DISCORD",
                    VolumeLabel = "Discord",
                    BadgeText = "DC",
                    BrandColor = Color.FromRgb(88, 101, 242), // Blurple
                    ProcessKeywords = new[] { "discord" }
                };
            }

            // 10. VK
            if (sig.Contains("vk") || sig.Contains("vkontakte"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "VK MUSIC",
                    VolumeLabel = "VK Музыка",
                    BadgeText = "VK",
                    BrandColor = Color.FromRgb(0, 119, 255), // VK Blue
                    ProcessKeywords = new[] { "vk" }
                };
            }

            // 11. AIMP
            if (sig.Contains("aimp"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "AIMP",
                    VolumeLabel = "AIMP",
                    BadgeText = "A",
                    BrandColor = Color.FromRgb(255, 102, 0),
                    ProcessKeywords = new[] { "aimp" }
                };
            }

            // 12. VLC
            if (sig.Contains("vlc"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "VLC",
                    VolumeLabel = "VLC Media Player",
                    BadgeText = "VLC",
                    BrandColor = Color.FromRgb(255, 136, 0),
                    ProcessKeywords = new[] { "vlc" }
                };
            }

            // 13. Foobar2000
            if (sig.Contains("foobar"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "FOOBAR",
                    VolumeLabel = "Foobar2000",
                    BadgeText = "FB",
                    BrandColor = Color.FromRgb(142, 142, 147),
                    ProcessKeywords = new[] { "foobar2000", "foobar" }
                };
            }

            // 14. Apple Music / iTunes
            if (sig.Contains("apple") || sig.Contains("itunes"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "APPLE MUSIC",
                    VolumeLabel = "Apple Music",
                    BadgeText = "♫",
                    BrandColor = Color.FromRgb(250, 36, 60),
                    ProcessKeywords = new[] { "applemusic", "itunes" }
                };
            }

            // 15. Windows Media Player / Groove Music
            if (sig.Contains("zunemusic") || sig.Contains("wmplayer") || sig.Contains("microsoft.media"))
            {
                return new AudioSourceInfo
                {
                    RawAppId = id,
                    DisplayName = "MEDIA PLAYER",
                    VolumeLabel = "Media Player",
                    BadgeText = "▶",
                    BrandColor = Color.FromRgb(155, 81, 224),
                    ProcessKeywords = new[] { "wmplayer", "microsoft.media", "music.ui" }
                };
            }

            // Dynamic Extraction Fallback
            string friendlyName = ExtractFriendlyName(id, proc);
            string kw = !string.IsNullOrEmpty(proc) ? proc.ToLowerInvariant() : friendlyName.ToLowerInvariant();
            string badge = friendlyName.Length > 2 ? friendlyName.Substring(0, 2).ToUpperInvariant() : friendlyName.ToUpperInvariant();
            if (string.IsNullOrEmpty(badge)) badge = "♫";

            return new AudioSourceInfo
            {
                RawAppId = id,
                DisplayName = friendlyName.ToUpperInvariant(),
                VolumeLabel = friendlyName,
                BadgeText = badge,
                BrandColor = Color.FromRgb(140, 140, 155),
                ProcessKeywords = new[] { kw }
            };
        }

        private static string ExtractFriendlyName(string appId, string proc)
        {
            if (!string.IsNullOrEmpty(proc))
            {
                return char.ToUpper(proc[0]) + proc.Substring(1);
            }
            if (string.IsNullOrEmpty(appId)) return "Аудио";

            string cleaned = Path.GetFileNameWithoutExtension(appId);
            int bang = cleaned.IndexOf('!');
            if (bang >= 0 && bang + 1 < cleaned.Length)
            {
                return cleaned.Substring(bang + 1);
            }
            int dot = cleaned.LastIndexOf('.');
            if (dot >= 0 && dot + 1 < cleaned.Length)
            {
                return cleaned.Substring(dot + 1);
            }
            return cleaned;
        }
    }
}
