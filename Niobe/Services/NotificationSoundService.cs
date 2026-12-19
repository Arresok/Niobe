using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Niobe.Services
{
    public static class NotificationSoundService
    {
        private static readonly object Gate = new();
        private static DateTime _lastPlayedUtc = DateTime.MinValue;
        private static MediaPlayer? _player;

        public static readonly (string Label, string Key)[] Presets =
        {
            ("Системный", "System"),
            ("Discord", "Discord"),
            ("iPhone · Отскок", "IosRebound"),
            ("iPhone · Капля", "IosDroplet"),
            ("iPhone · Трезвучие", "IosTritone"),
            ("iMessage", "IosImessage"),
            ("Apple Pay", "IosApplePay"),
            ("AirDrop", "IosAirdrop"),
            ("iPhone · Почта", "IosMail"),
            ("iPhone · Стекло", "IosGlass"),
            ("iPhone · Колокол", "IosBell"),
            ("iPhone · Свист", "IosSwish"),
            ("iPhone · Слайд", "IosSlide"),
            ("iPhone · Привет", "IosCheers"),
            ("iPhone · Цветение", "IosBloom"),
            ("iPhone · Калипсо", "IosCalypso"),
            ("iPhone · Чирик", "IosTweet"),
            ("Спокойный", "AkxCalm"),
            ("Аккорд", "AkxChord"),
            ("Блеск", "AkxGlisten"),
            ("Вежливый", "AkxPolite"),
            ("Тап-тап", "AkxTaptap"),
            ("Win · Мессенджер", "WinMessaging"),
            ("Win · Календарь", "WinCalendar"),
            ("Свой файл", "Custom")
        };

        public static void PlayNotification(NiobeSettings settings)
        {
            if (settings == null || !settings.NotificationSoundEnabled) return;

            lock (Gate)
            {
                var now = DateTime.UtcNow;
                if ((now - _lastPlayedUtc).TotalMilliseconds < 350) return;
                _lastPlayedUtc = now;
            }

            PlayInternal(settings.NotificationSoundPreset, settings.NotificationSoundVolume, settings.NotificationCustomSoundPath);
        }

        public static void PlayPreview(string preset, double volume, string? customPath)
        {
            PlayInternal(preset, volume, customPath);
        }

        public static string NormalizePresetKey(string? preset)
        {
            string key = (preset ?? "").Trim();
            foreach (var p in Presets)
            {
                if (string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase))
                    return p.Key;
            }

            return key switch
            {
                "Windows" => "System",
                "Drop" => "IosDroplet",
                "Glass" => "IosGlass",
                "Soft" => "AkxCalm",
                "Minimal" => "AkxTaptap",
                "Studio" => "Discord",
                "Dreamy" => "IosBloom",
                "Organic" => "AkxPolite",
                "Crystal" => "IosRebound",
                "Pop" => "IosImessage",
                "Double" => "AkxChord",
                _ => "System"
            };
        }

        private static string? ResolveUserDefaultWindowsSoundPath()
        {
            string[] regPaths =
            {
                @"AppEvents\Schemes\Apps\.Default\Notification.Default\.Current",
                @"AppEvents\Schemes\Apps\.Default\Notification.IM\.Current"
            };

            foreach (string regPath in regPaths)
            {
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(regPath);
                    string? raw = key?.GetValue(null) as string;
                    if (string.IsNullOrWhiteSpace(raw)) continue;

                    string expanded = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
                    if (File.Exists(expanded)) return expanded;

                    string inMedia = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", expanded);
                    if (File.Exists(inMedia)) return inMedia;
                }
                catch { }
            }

            foreach (string fallback in new[]
            {
                @"C:\Windows\Media\Windows Notify System Generic.wav",
                @"C:\Windows\Media\Windows Notify Messaging.wav"
            })
            {
                if (File.Exists(fallback)) return fallback;
            }
            return null;
        }

        private static string? ResolveSoundPath(string normalizedPreset, string? customPath)
        {
            if (string.Equals(normalizedPreset, "Custom", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(customPath) &&
                File.Exists(customPath))
            {
                return customPath;
            }

            if (string.Equals(normalizedPreset, "System", StringComparison.OrdinalIgnoreCase))
            {
                return ResolveUserDefaultWindowsSoundPath();
            }

            if (string.Equals(normalizedPreset, "WinMessaging", StringComparison.OrdinalIgnoreCase))
            {
                const string p = @"C:\Windows\Media\Windows Notify Messaging.wav";
                if (File.Exists(p)) return p;
            }

            if (string.Equals(normalizedPreset, "WinCalendar", StringComparison.OrdinalIgnoreCase))
            {
                const string p = @"C:\Windows\Media\Windows Notify Calendar.wav";
                if (File.Exists(p)) return p;
            }

            string? fileName = normalizedPreset switch
            {
                "Discord" => "discord.mp3",
                "IosRebound" => "ios_rebound.mp3",
                "IosDroplet" => "ios_droplet.mp3",
                "IosTritone" => "ios_tritone.mp3",
                "IosImessage" => "ios_imessage.mp3",
                "IosApplePay" => "ios_applepay.mp3",
                "IosAirdrop" => "ios_airdrop.mp3",
                "IosMail" => "ios_mail.mp3",
                "IosGlass" => "ios_glass.mp3",
                "IosBell" => "ios_bell.mp3",
                "IosSwish" => "ios_swish.mp3",
                "IosSlide" => "ios_slide.mp3",
                "IosCheers" => "ios_cheers.mp3",
                "IosBloom" => "ios_bloom.mp3",
                "IosCalypso" => "ios_calypso.mp3",
                "IosTweet" => "ios_tweet.mp3",
                "AkxCalm" => "akx_calm.mp3",
                "AkxChord" => "akx_chord.mp3",
                "AkxGlisten" => "akx_glisten.mp3",
                "AkxPolite" => "akx_polite.mp3",
                "AkxTaptap" => "akx_taptap.mp3",
                _ => null
            };

            if (!string.IsNullOrEmpty(fileName))
            {
                string bundled = Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", fileName);
                if (File.Exists(bundled)) return bundled;
            }

            return ResolveUserDefaultWindowsSoundPath();
        }

        private static void PlayInternal(string? preset, double volume, string? customPath)
        {
            string normalizedPreset = NormalizePresetKey(preset);
            string? path = ResolveSoundPath(normalizedPreset, customPath);
            if (string.IsNullOrEmpty(path)) return;

            double clampedVol = Math.Clamp(volume, 0.05, 1.0);
            var disp = Application.Current?.Dispatcher;
            if (disp == null) return;

            disp.BeginInvoke(() =>
            {
                try
                {
                    _player ??= new MediaPlayer();
                    _player.Stop();
                    _player.Close();
                    _player.Open(new Uri(path, UriKind.Absolute));
                    _player.Volume = clampedVol;
                    _player.Play();
                }
                catch { }
            });
        }
    }
}
