using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Niobe.Services
{
    public enum QuickActionKind
    {
        DisplayResolution,
        LaunchOrScript,
        AudioOutputToggle,
        OpenUrl,
        CopySnippet
    }

    public sealed class QuickActionItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "Действие";
        public QuickActionKind Kind { get; set; } = QuickActionKind.LaunchOrScript;
        public string AccentHex { get; set; } = "#8EA2FF";
        public string IconGlyph { get; set; } = "\uE945";

        // DisplayResolution
        public string MonitorDeviceName { get; set; } = string.Empty;
        public int TargetWidth { get; set; } = 1920;
        public int TargetHeight { get; set; } = 1440;
        public int TargetHz { get; set; } = 0;
        public int RestoreWidth { get; set; } = 0;
        public int RestoreHeight { get; set; } = 0;
        public int RestoreHz { get; set; } = 0;

        // LaunchOrScript
        public string TargetPath { get; set; } = string.Empty;
        public string Arguments { get; set; } = string.Empty;
        public bool IsShellCommand { get; set; }
        public bool RunHidden { get; set; } = true;

        // AudioOutputToggle
        public string AudioDeviceIdA { get; set; } = string.Empty;
        public string AudioDeviceNameA { get; set; } = string.Empty;
        public string AudioDeviceIdB { get; set; } = string.Empty;
        public string AudioDeviceNameB { get; set; } = string.Empty;

        // OpenUrl
        public string Url { get; set; } = string.Empty;

        // CopySnippet
        public string SnippetText { get; set; } = string.Empty;
    }

    public sealed record DisplayMonitorModeInfo(
        string DeviceName,
        string FriendlyLabel,
        int CurrentWidth,
        int CurrentHeight,
        int CurrentHz,
        bool IsPrimary);

    public sealed record DisplayModeOption(
        int Width,
        int Height,
        List<int> Frequencies)
    {
        public string Label => $"{Width}×{Height}";
    }

    /// <summary>
    /// Stores and executes user-configured quick actions: display resolution toggle (Win32),
    /// app/script/folder launcher, audio output switcher, URL opener, and text snippets.
    /// </summary>
    public sealed class QuickActionsService
    {
        private static readonly string StorePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Niobe",
            "quick_actions.json");

        private readonly object _lock = new();
        private List<QuickActionItem> _items = new();

        public IReadOnlyList<QuickActionItem> Items
        {
            get
            {
                lock (_lock) return _items.ToList();
            }
        }

        public void Load()
        {
            lock (_lock)
            {
                _items = new List<QuickActionItem>();
                try
                {
                    if (!File.Exists(StorePath)) return;
                    string json = File.ReadAllText(StorePath);
                    var loaded = JsonSerializer.Deserialize<List<QuickActionItem>>(json);
                    if (loaded != null) _items = loaded;
                }
                catch
                {
                    _items = new List<QuickActionItem>();
                }
            }
        }

        public void Save()
        {
            lock (_lock)
            {
                try
                {
                    string? dir = Path.GetDirectoryName(StorePath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    string json = JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = true });
                    string tmp = StorePath + ".tmp";
                    File.WriteAllText(tmp, json);
                    File.Move(tmp, StorePath, overwrite: true);
                }
                catch { }
            }
        }

        public void Upsert(QuickActionItem item)
        {
            lock (_lock)
            {
                int idx = _items.FindIndex(x => string.Equals(x.Id, item.Id, StringComparison.Ordinal));
                if (idx >= 0) _items[idx] = item;
                else _items.Add(item);
            }
            Save();
        }

        public void Remove(string id)
        {
            bool removed;
            lock (_lock)
            {
                removed = _items.RemoveAll(x => string.Equals(x.Id, id, StringComparison.Ordinal)) > 0;
            }
            if (removed) Save();
        }

        public int ImportItems(IEnumerable<QuickActionItem> imported)
        {
            int count = 0;
            lock (_lock)
            {
                foreach (var item in imported)
                {
                    if (item == null || string.IsNullOrWhiteSpace(item.Name)) continue;

                    int byId = _items.FindIndex(x => string.Equals(x.Id, item.Id, StringComparison.Ordinal));
                    if (byId >= 0)
                    {
                        _items[byId] = item;
                        count++;
                        continue;
                    }

                    bool dup = _items.Any(x =>
                        x.Kind == item.Kind &&
                        string.Equals(x.Name, item.Name, StringComparison.OrdinalIgnoreCase));
                    if (dup) continue;

                    if (string.IsNullOrWhiteSpace(item.Id))
                        item.Id = Guid.NewGuid().ToString("N");
                    _items.Add(item);
                    count++;
                }
            }
            if (count > 0) Save();
            return count;
        }

        public static string GetDefaultGlyph(QuickActionKind kind) => kind switch
        {
            QuickActionKind.DisplayResolution => "\uE7F4",
            QuickActionKind.LaunchOrScript => "\uE756",
            QuickActionKind.AudioOutputToggle => "\uE7F5",
            QuickActionKind.OpenUrl => "\uE774",
            QuickActionKind.CopySnippet => "\uE8C8",
            _ => "\uE945"
        };

        // ==================== Launch / Script / URL ====================

        public static (bool Success, string Message) ExecuteLaunchOrScript(QuickActionItem item)
        {
            string target = (item.TargetPath ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(target))
                return (false, "Путь или команда не заданы");

            try
            {
                if (item.IsShellCommand)
                {
                    bool looksPowerShell = target.StartsWith("ps:", StringComparison.OrdinalIgnoreCase);
                    string cmd = looksPowerShell ? target.Substring(3).Trim() : target;

                    var psi = new ProcessStartInfo
                    {
                        FileName = looksPowerShell ? "powershell.exe" : "cmd.exe",
                        Arguments = looksPowerShell
                            ? $"-NoProfile -ExecutionPolicy Bypass -Command \"{cmd.Replace("\"", "\\\"")}\""
                            : $"/c {cmd}",
                        UseShellExecute = !item.RunHidden,
                        CreateNoWindow = item.RunHidden,
                        WindowStyle = item.RunHidden ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
                    };
                    Process.Start(psi);
                    return (true, $"Запущено: {item.Name}");
                }
                else
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = target,
                        Arguments = item.Arguments ?? string.Empty,
                        UseShellExecute = true
                    };
                    Process.Start(psi);
                    return (true, $"Открыто: {item.Name}");
                }
            }
            catch (Exception ex)
            {
                return (false, $"Ошибка: {ex.Message}");
            }
        }

        public static (bool Success, string Message) ExecuteOpenUrl(QuickActionItem item)
        {
            string url = (item.Url ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(url))
                return (false, "URL не указан");
            if (!url.Contains("://", StringComparison.Ordinal))
                url = "https://" + url;

            if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
                (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
            {
                return (false, "Разрешены только http:// и https:// ссылки");
            }

            try
            {
                Process.Start(new ProcessStartInfo(parsed.AbsoluteUri) { UseShellExecute = true });
                return (true, $"Открыт сайт: {item.Name}");
            }
            catch (Exception ex)
            {
                return (false, $"Ошибка: {ex.Message}");
            }
        }

        // ==================== Win32 Display Resolution Toggle ====================

        private const int ENUM_CURRENT_SETTINGS = -1;
        private const int DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x1;
        private const int DISPLAY_DEVICE_PRIMARY_DEVICE = 0x4;
        private const uint DM_PELSWIDTH = 0x00080000;
        private const uint DM_PELSHEIGHT = 0x00100000;
        private const uint DM_DISPLAYFREQUENCY = 0x00400000;
        private const uint CDS_UPDATEREGISTRY = 0x01;
        private const int DISP_CHANGE_SUCCESSFUL = 0;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public uint dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettingsExW(string? lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ChangeDisplaySettingsExW(string? lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

        private static DEVMODE CreateDevMode() => new() { dmSize = (short)Marshal.SizeOf<DEVMODE>() };

        public static List<DisplayMonitorModeInfo> GetMonitors()
        {
            var list = new List<DisplayMonitorModeInfo>();
            int idx = 1;
            for (uint i = 0; i < 16; i++)
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!EnumDisplayDevicesW(null, i, ref dd, 0)) break;
                if ((dd.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0) continue;

                var dm = CreateDevMode();
                if (!EnumDisplaySettingsExW(dd.DeviceName, ENUM_CURRENT_SETTINGS, ref dm, 0))
                    continue;

                bool isPrimary = (dd.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0;
                string label = $"Монитор {idx}{(isPrimary ? " (основной)" : "")} · {dm.dmPelsWidth}×{dm.dmPelsHeight} @ {dm.dmDisplayFrequency} Гц";
                list.Add(new DisplayMonitorModeInfo(dd.DeviceName, label, dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency, isPrimary));
                idx++;
            }
            return list;
        }

        public static (int Width, int Height, int Hz) GetCurrentMode(string? deviceName)
        {
            string? dev = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName;
            var dm = CreateDevMode();
            if (EnumDisplaySettingsExW(dev, ENUM_CURRENT_SETTINGS, ref dm, 0))
                return (dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency);
            return (0, 0, 0);
        }

        public static List<DisplayModeOption> GetSupportedModes(string? deviceName)
        {
            string? dev = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName;
            var map = new Dictionary<(int W, int H), HashSet<int>>();
            var dm = CreateDevMode();

            for (int i = 0; EnumDisplaySettingsExW(dev, i, ref dm, 0); i++)
            {
                if (dm.dmBitsPerPel < 32 || dm.dmPelsWidth < 640 || dm.dmPelsHeight < 480)
                    continue;
                var key = (dm.dmPelsWidth, dm.dmPelsHeight);
                if (!map.TryGetValue(key, out var hzSet))
                {
                    hzSet = new HashSet<int>();
                    map[key] = hzSet;
                }
                if (dm.dmDisplayFrequency > 0) hzSet.Add(dm.dmDisplayFrequency);
            }

            return map
                .OrderByDescending(kv => kv.Key.W * kv.Key.H)
                .ThenByDescending(kv => kv.Key.W)
                .Select(kv => new DisplayModeOption(kv.Key.W, kv.Key.H, kv.Value.OrderByDescending(h => h).ToList()))
                .ToList();
        }

        public static (bool Success, string Message) ApplyDisplayMode(string? deviceName, int width, int height, int hz)
        {
            if (width < 640 || height < 480)
                return (false, "Некорректное разрешение");

            string? dev = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName;

            // 1. Try finding an exact registered DEVMODE from EnumDisplaySettingsEx
            var dm = CreateDevMode();
            DEVMODE? bestMatch = null;
            int bestHzDiff = int.MaxValue;

            for (int i = 0; EnumDisplaySettingsExW(dev, i, ref dm, 0); i++)
            {
                if (dm.dmBitsPerPel < 32) continue;
                if (dm.dmPelsWidth == width && dm.dmPelsHeight == height)
                {
                    if (hz <= 0)
                    {
                        if (bestMatch == null || dm.dmDisplayFrequency > bestMatch.Value.dmDisplayFrequency)
                            bestMatch = dm;
                    }
                    else
                    {
                        int diff = Math.Abs(dm.dmDisplayFrequency - hz);
                        if (diff < bestHzDiff)
                        {
                            bestHzDiff = diff;
                            bestMatch = dm;
                        }
                    }
                }
            }

            DEVMODE targetDm;
            if (bestMatch.HasValue)
            {
                targetDm = bestMatch.Value;
                targetDm.dmFields |= DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;
            }
            else
            {
                targetDm = CreateDevMode();
                if (!EnumDisplaySettingsExW(dev, ENUM_CURRENT_SETTINGS, ref targetDm, 0))
                    return (false, "Не удалось прочитать текущий режим монитора");
                targetDm.dmPelsWidth = width;
                targetDm.dmPelsHeight = height;
                targetDm.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT;
                if (hz > 0)
                {
                    targetDm.dmDisplayFrequency = hz;
                    targetDm.dmFields |= DM_DISPLAYFREQUENCY;
                }
            }

            int code = ChangeDisplaySettingsExW(dev, ref targetDm, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
            if (code == DISP_CHANGE_SUCCESSFUL)
                return (true, $"{targetDm.dmPelsWidth}×{targetDm.dmPelsHeight} @ {targetDm.dmDisplayFrequency} Гц");

            return code switch
            {
                -1 => (false, "Требуется перезагрузка"),
                -2 => (false, $"Режим {width}×{height} не поддерживается драйвером"),
                -3 => (false, "Не удалось записать настройки экрана"),
                -4 => (false, "Некорректные параметры режима"),
                _ => (false, $"Ошибка смены разрешения ({code})")
            };
        }

        public static bool IsResolutionActive(QuickActionItem item)
        {
            if (item.Kind != QuickActionKind.DisplayResolution) return false;
            var (curW, curH, curHz) = GetCurrentMode(item.MonitorDeviceName);
            if (curW != item.TargetWidth || curH != item.TargetHeight) return false;
            return item.TargetHz <= 0 || Math.Abs(curHz - item.TargetHz) <= 1;
        }

        public (bool Success, string Message) ToggleResolution(QuickActionItem item)
        {
            var (curW, curH, curHz) = GetCurrentMode(item.MonitorDeviceName);
            bool atTarget = curW == item.TargetWidth && curH == item.TargetHeight &&
                            (item.TargetHz <= 0 || Math.Abs(curHz - item.TargetHz) <= 1);

            if (!atTarget)
            {
                // Auto-capture restore resolution if unset
                if (item.RestoreWidth < 640 || item.RestoreHeight < 480)
                {
                    item.RestoreWidth = curW;
                    item.RestoreHeight = curH;
                    item.RestoreHz = curHz;
                    Upsert(item);
                }
                var res = ApplyDisplayMode(item.MonitorDeviceName, item.TargetWidth, item.TargetHeight, item.TargetHz);
                return (res.Success, res.Success ? $"Экран: {res.Message}" : res.Message);
            }
            else
            {
                int rw = item.RestoreWidth >= 640 ? item.RestoreWidth : 1920;
                int rh = item.RestoreHeight >= 480 ? item.RestoreHeight : 1080;
                var res = ApplyDisplayMode(item.MonitorDeviceName, rw, rh, item.RestoreHz);
                return (res.Success, res.Success ? $"Возвращено: {res.Message}" : res.Message);
            }
        }
    }
}
