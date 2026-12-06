using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using Niobe.Helpers;

namespace Niobe.Services
{
    public class VoiceStateEventArgs : EventArgs
    {
        public bool IsInVoice { get; set; }
        public bool IsMuted { get; set; }
        public string AppName { get; set; } = string.Empty;
    }

    public class VoiceAppService : IDisposable
    {
        public event EventHandler<VoiceStateEventArgs>? VoiceStateChanged;

        private readonly DispatcherTimer _pollTimer = new();
        private readonly object _uiaLock = new();
        private static readonly object _micLock = new();
        private static MMDeviceEnumerator? _micEnumerator;

        private bool _isInVoice = false;
        private bool _isMuted = false;
        private string _activeApp = string.Empty;
        private int _isPolling = 0;
        private bool _disposed = false;

        private readonly string _discordLogPath;
        private bool _discordInVoice = false;
        private DateTime _discordLogLastWriteUtc = DateTime.MinValue;
        private long _discordLogLastLength = -1;

        private AutomationElement? _cachedMuteButton;
        private AutomationPropertyChangedEventHandler? _propChangedHandler;
        private DateTime _lastButtonLookup = DateTime.MinValue;

        public bool IsInVoice => _isInVoice;
        public bool IsMuted => _isMuted;
        public string ActiveApp => _activeApp;

        public VoiceAppService()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            _discordLogPath = Path.Combine(appData, "discord", "logs", "renderer_js.log");

            // UIA property listener handles live toggles; 750ms polling acts as lightweight watchdog
            _pollTimer.Interval = TimeSpan.FromMilliseconds(750);
            _pollTimer.Tick += async (s, e) => await PollVoiceStateAsync();
        }

        public void Start()
        {
            if (_disposed) return;
            _pollTimer.Start();
            _ = PollVoiceStateAsync();
        }

        public void Stop()
        {
            _pollTimer.Stop();
            DetachUiaHandler();
        }

        public async Task PollVoiceStateAsync()
        {
            if (_disposed || Interlocked.CompareExchange(ref _isPolling, 1, 0) != 0)
                return;

            try
            {
                await Task.Run(() => PollVoiceStateCoreAsync()).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _isPolling, 0);
            }
        }

        private async Task PollVoiceStateCoreAsync()
        {
            if (_disposed) return;

            bool tsInVoice = false;
            bool tsMuted = false;

            // 1. TeamSpeak ClientQuery (port 25639)
            try
            {
                if (ProcessHelper.HasProcess("ts3client_win64") || ProcessHelper.HasProcess("ts3client_win32"))
                {
                    using var client = new TcpClient();
                    var connectTask = client.ConnectAsync("127.0.0.1", 25639);
                    if (await Task.WhenAny(connectTask, Task.Delay(100)) == connectTask && client.Connected)
                    {
                        using var stream = client.GetStream();
                        stream.ReadTimeout = 150;
                        stream.WriteTimeout = 150;

                        byte[] buffer = new byte[1024];
                        _ = await stream.ReadAsync(buffer, 0, buffer.Length);

                        byte[] whoamiCmd = Encoding.ASCII.GetBytes("whoami\n");
                        await stream.WriteAsync(whoamiCmd, 0, whoamiCmd.Length);

                        int read = await stream.ReadAsync(buffer, 0, buffer.Length);
                        string resp = Encoding.ASCII.GetString(buffer, 0, read);

                        if (resp.Contains("client_channel_id="))
                        {
                            var parts = resp.Split(' ');
                            string clid = "";
                            string channelId = "";
                            foreach (var p in parts)
                            {
                                if (p.StartsWith("clid=")) clid = p.Substring(5);
                                else if (p.StartsWith("client_channel_id=")) channelId = p.Substring(18);
                            }

                            if (!string.IsNullOrEmpty(channelId) && channelId != "0" && int.TryParse(channelId, out int cid) && cid > 0)
                            {
                                tsInVoice = true;

                                if (!string.IsNullOrEmpty(clid))
                                {
                                    byte[] muteCmd = Encoding.ASCII.GetBytes($"clientvariable clid={clid} client_input_muted\n");
                                    await stream.WriteAsync(muteCmd, 0, muteCmd.Length);
                                    read = await stream.ReadAsync(buffer, 0, buffer.Length);
                                    string muteResp = Encoding.ASCII.GetString(buffer, 0, read);
                                    if (muteResp.Contains("client_input_muted=1"))
                                    {
                                        tsMuted = true;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            // 2. Discord Voice Connection & Live Mute State
            bool discordConnected = CheckDiscordVoice();
            bool discordMuted = false;

            if (discordConnected)
            {
                var (hasLiveState, liveMuted) = GetDiscordLiveStateViaUIA();
                discordMuted = hasLiveState ? liveMuted : _isMuted;

                if (IsSystemMicMuted())
                {
                    discordMuted = true;
                }
            }

            bool newInVoice = false;
            bool newMuted = false;
            string newApp = "";

            if (tsInVoice)
            {
                newInVoice = true;
                newApp = "TeamSpeak";
                newMuted = tsMuted;
            }
            else if (discordConnected)
            {
                newInVoice = true;
                newApp = "Discord";
                newMuted = discordMuted;
            }

            if (!newInVoice && _isInVoice)
            {
                _isMuted = false;
                DetachUiaHandler();
            }

            if (newInVoice != _isInVoice || newMuted != _isMuted || newApp != _activeApp)
            {
                _isInVoice = newInVoice;
                _isMuted = newMuted;
                _activeApp = newApp;

                NotifyChange();
            }
        }

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        private (bool hasLiveState, bool isMuted) GetDiscordLiveStateViaUIA()
        {
            try
            {
                AutomationElement? cached;
                DateTime lastLookup;
                lock (_uiaLock)
                {
                    cached = _cachedMuteButton;
                    lastLookup = _lastButtonLookup;
                }

                // Check cached button element first (~0.01ms)
                if (cached != null && (DateTime.Now - lastLookup).TotalMilliseconds < 1500)
                {
                    try
                    {
                        string name = cached.Current.Name;
                        string help = cached.Current.HelpText;
                        string matchText = !string.IsNullOrEmpty(name) ? name : help;
                        if (!string.IsNullOrEmpty(matchText))
                        {
                            return (true, CheckIsMutedFromName(matchText));
                        }
                    }
                    catch
                    {
                        DetachUiaHandler();
                    }
                }

                lock (_uiaLock)
                {
                    _lastButtonLookup = DateTime.Now;
                }

                HashSet<int> discordPids = ProcessHelper.GetProcessIds("Discord");
                if (discordPids.Count == 0)
                    return (false, false);

                var candidates = new List<AutomationElement>();

                var discordHwnds = new List<IntPtr>();
                EnumWindows((hWnd, lParam) =>
                {
                    GetWindowThreadProcessId(hWnd, out uint pid);
                    if (discordPids.Contains((int)pid))
                    {
                        var sbClass = new StringBuilder(256);
                        GetClassName(hWnd, sbClass, 256);
                        if (sbClass.ToString().StartsWith("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase))
                        {
                            discordHwnds.Add(hWnd);
                        }
                    }
                    return true;
                }, IntPtr.Zero);

                foreach (var hWnd in discordHwnds)
                {
                    try
                    {
                        var el = AutomationElement.FromHandle(hWnd);
                        if (el != null) candidates.Add(el);
                    }
                    catch { }
                }

                if (candidates.Count == 0)
                {
                    var root = AutomationElement.RootElement;
                    if (root != null)
                    {
                        var windows = root.FindAll(TreeScope.Children, Condition.TrueCondition);
                        foreach (AutomationElement win in windows)
                        {
                            try
                            {
                                int pid = win.Current.ProcessId;
                                if (!discordPids.Contains(pid)) continue;
                                if (win.Current.ClassName.StartsWith("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase))
                                {
                                    candidates.Add(win);
                                }
                            }
                            catch { }
                        }
                    }
                }

                var targetCond = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom)
                );

                foreach (var win in candidates)
                {
                    try
                    {
                        var elements = win.FindAll(TreeScope.Descendants, targetCond);
                        foreach (AutomationElement el in elements)
                        {
                            string btnName = el.Current.Name;
                            string help = el.Current.HelpText;

                            if (IsDiscordMicButton(btnName) || IsDiscordMicButton(help))
                            {
                                AttachUiaHandler(el);
                                string matchText = !string.IsNullOrEmpty(btnName) ? btnName : help;
                                bool isMuted = CheckIsMutedFromName(matchText);

                                try
                                {
                                    if (el.TryGetCurrentPattern(TogglePattern.Pattern, out object? patObj) && patObj is TogglePattern toggle)
                                    {
                                        if (toggle.Current.ToggleState == ToggleState.On && !matchText.Contains("заглушить"))
                                        {
                                            isMuted = true;
                                        }
                                    }
                                }
                                catch { }

                                return (true, isMuted);
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }

            return (false, false);
        }

        private static bool IsDiscordMicButton(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            if (text.Contains("звук", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("deafen", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("камер", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("видео", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("video", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("демонстрац", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("экран", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("stream", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("настройк", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("setting", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("сервер", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("канал", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("участник", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return text.Contains("микрофон", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("microphone", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("разглуш", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("заглуш", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("mute", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSystemMicMuted()
        {
            lock (_micLock)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        _micEnumerator ??= new MMDeviceEnumerator();
                        using var mic = _micEnumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                        return mic?.AudioEndpointVolume?.Mute ?? false;
                    }
                    catch
                    {
                        try { _micEnumerator?.Dispose(); } catch { }
                        _micEnumerator = null;
                    }
                }
                return false;
            }
        }

        private void AttachUiaHandler(AutomationElement btn)
        {
            lock (_uiaLock)
            {
                try
                {
                    if (_cachedMuteButton != null && Automation.Compare(_cachedMuteButton, btn))
                        return;

                    DetachUiaHandlerLocked();

                    _cachedMuteButton = btn;
                    _propChangedHandler = OnMuteButtonPropertyChanged;
                    Automation.AddAutomationPropertyChangedEventHandler(
                        btn,
                        TreeScope.Element,
                        _propChangedHandler,
                        AutomationElement.NameProperty);
                }
                catch { }
            }
        }

        private void DetachUiaHandler()
        {
            lock (_uiaLock)
            {
                DetachUiaHandlerLocked();
            }
        }

        private void DetachUiaHandlerLocked()
        {
            try
            {
                if (_cachedMuteButton != null && _propChangedHandler != null)
                {
                    Automation.RemoveAutomationPropertyChangedEventHandler(_cachedMuteButton, _propChangedHandler);
                }
            }
            catch { }
            finally
            {
                _cachedMuteButton = null;
                _propChangedHandler = null;
            }
        }

        private void OnMuteButtonPropertyChanged(object sender, AutomationPropertyChangedEventArgs e)
        {
            if (e.Property == AutomationElement.NameProperty && e.NewValue is string newName)
            {
                bool isMuted = CheckIsMutedFromName(newName);
                if (isMuted != _isMuted && _isInVoice && _activeApp == "Discord")
                {
                    _isMuted = isMuted;
                    NotifyChange();
                }
            }
        }

        private static bool CheckIsMutedFromName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return false;

            string lower = name.Trim().ToLowerInvariant();

            if (lower.Contains("включить") ||
                lower.Contains("разглуш") ||
                lower.Contains("отключ") ||
                lower.Contains("выключ") ||
                lower.Contains("заглушен") ||
                lower.Contains("заглушён") ||
                lower.Contains("unmute") ||
                lower.Contains("muted"))
            {
                return true;
            }

            if (lower.Contains("заглушить") || lower.Contains("mute"))
            {
                return false;
            }

            return false;
        }

        private bool CheckDiscordVoice()
        {
            if (!ProcessHelper.HasProcess("Discord"))
            {
                _discordInVoice = false;
                return false;
            }

            if (IsDiscordMicCapturing())
            {
                _discordInVoice = true;
                return true;
            }

            if (string.IsNullOrEmpty(_discordLogPath) || !File.Exists(_discordLogPath))
                return false;

            try
            {
                var info = new FileInfo(_discordLogPath);
                if (info.LastWriteTimeUtc == _discordLogLastWriteUtc && info.Length == _discordLogLastLength)
                {
                    return _discordInVoice;
                }

                _discordLogLastWriteUtc = info.LastWriteTimeUtc;
                _discordLogLastLength = info.Length;

                using var fs = new FileStream(_discordLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                long length = fs.Length;
                long readLength = Math.Min(65536, length);
                fs.Seek(length - readLength, SeekOrigin.Begin);

                using var sr = new StreamReader(fs, Encoding.UTF8);
                string text = sr.ReadToEnd();

                int c1 = text.LastIndexOf("[RTCControlSocket(default)] Sending heartbeat", StringComparison.OrdinalIgnoreCase);
                int c2 = text.LastIndexOf("[RTCControlSocket(default)] Heartbeat ACK received", StringComparison.OrdinalIgnoreCase);
                int c3 = text.LastIndexOf("RTC connection state: RTC_CONNECTING => RTC_CONNECTED", StringComparison.OrdinalIgnoreCase);
                int c4 = text.LastIndexOf("Updating channel:", StringComparison.OrdinalIgnoreCase);
                int c5 = text.LastIndexOf("[Connection(default)] Connection state change: CONNECTING => CONNECTED", StringComparison.OrdinalIgnoreCase);
                int maxConnect = Math.Max(c1, Math.Max(c2, Math.Max(c3, Math.Max(c4, c5))));

                int d1 = text.LastIndexOf("[RTCControlSocket(default)] CLOSE", StringComparison.OrdinalIgnoreCase);
                int d2 = text.LastIndexOf("[Connection(default)] Connection state change: CONNECTED => DISCONNECTED", StringComparison.OrdinalIgnoreCase);
                int d3 = text.LastIndexOf("[Connection(default)] Connection state change: RTC_CONNECTED => DISCONNECTED", StringComparison.OrdinalIgnoreCase);
                int d4 = text.LastIndexOf("RTC connection state: RTC_DISCONNECTED => DISCONNECTED", StringComparison.OrdinalIgnoreCase);
                if (d4 >= 0)
                {
                    int lineStart = text.LastIndexOf('\n', d4);
                    if (lineStart < 0) lineStart = 0;
                    int lineEnd = text.IndexOf('\n', d4);
                    if (lineEnd < 0) lineEnd = text.Length;
                    string line = text.Substring(lineStart, lineEnd - lineStart);
                    if (line.Contains("stream", StringComparison.OrdinalIgnoreCase))
                    {
                        d4 = -1;
                    }
                }

                int maxDisconnect = Math.Max(d1, Math.Max(d2, Math.Max(d3, d4)));

                if (maxConnect > -1 && maxConnect >= maxDisconnect)
                {
                    _discordInVoice = true;
                }
                else if (maxDisconnect > -1 && maxDisconnect > maxConnect)
                {
                    _discordInVoice = false;
                }

                return _discordInVoice;
            }
            catch
            {
                return _discordInVoice;
            }
        }

        private static bool IsDiscordMicCapturing()
        {
            try
            {
                using var baseKey = Registry.CurrentUser.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone\NonPackaged");
                if (baseKey == null) return false;

                var names = baseKey.GetSubKeyNames();
                for (int i = names.Length - 1; i >= 0; i--)
                {
                    string subName = names[i];
                    if (subName.Contains("Discord.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        using var appKey = baseKey.OpenSubKey(subName);
                        if (appKey != null)
                        {
                            object? stopVal = appKey.GetValue("LastUsedTimeStop");
                            if (stopVal is long stopLong && stopLong == 0)
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private void NotifyChange()
        {
            VoiceStateChanged?.Invoke(this, new VoiceStateEventArgs
            {
                IsInVoice = _isInVoice,
                IsMuted = _isMuted,
                AppName = _activeApp
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();

            lock (_micLock)
            {
                try { _micEnumerator?.Dispose(); } catch { }
                _micEnumerator = null;
            }
        }
    }
}
