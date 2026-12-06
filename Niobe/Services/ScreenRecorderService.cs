using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Niobe.Native;

namespace Niobe.Services
{
    public sealed record ScreenRecordOptions(
        Int32Rect? PhysicalRegion,
        string OutputFolder,
        int Fps = 60,
        string Quality = "High",
        bool DrawMouse = true,
        bool RecordSystemAudio = true,
        bool RecordMicrophone = false,
        string MicrophoneDeviceId = "",
        double MicrophoneGain = 1.0);

    public sealed class ScreenRecorderService : IDisposable
    {
        private sealed class ZeroWaveProvider : IWaveProvider
        {
            public WaveFormat WaveFormat { get; }
            public ZeroWaveProvider(WaveFormat waveFormat) => WaveFormat = waveFormat;
            public int Read(byte[] buffer, int offset, int count)
            {
                Array.Clear(buffer, offset, count);
                return count;
            }
            public int Read(Span<byte> buffer)
            {
                buffer.Clear();
                return buffer.Length;
            }
        }

        private Process? _ffmpegProcess;
        private readonly Stopwatch _stopwatch = new();
        private readonly DispatcherTimer _tickTimer = new();
        private readonly object _audioLock = new();

        private WasapiRecorder? _loopbackCapture;
        private WasapiPlayer? _silentPlayback;
        private WaveFileWriter? _wavWriter;
        private byte[] _audioScratch = Array.Empty<byte>();

        private WasapiRecorder? _micCapture;
        private MMDevice? _micDevice;
        private WaveFileWriter? _micWavWriter;
        private byte[] _micScratch = Array.Empty<byte>();

        private string? _cachedFfmpegPath;
        private string? _cachedBestEncoder;
        private ScreenRecordOptions? _lastOptions;
        private string? _finalOutputPath;
        private string? _tempVideoPath;
        private string? _tempAudioPath;
        private string? _tempMicPath;
        private bool _sysAudioActive;
        private bool _micAudioActive;
        private bool _retriedCpuFallback;
        private bool _stoppingIntentionally;
        private bool _disposed;

        public bool IsRecording { get; private set; }
        public TimeSpan Elapsed => _stopwatch.Elapsed;
        public string? LastOutputPath => _finalOutputPath;

        public event Action<bool, TimeSpan>? RecordingStateChanged;
        public event Action<string, bool>? RecordingFinished;

        public ScreenRecorderService()
        {
            _tickTimer.Interval = TimeSpan.FromMilliseconds(500);
            _tickTimer.Tick += (s, e) =>
            {
                if (IsRecording)
                {
                    RecordingStateChanged?.Invoke(true, _stopwatch.Elapsed);
                }
            };
        }

        public static List<(string Id, string Name)> GetCaptureDevices()
        {
            var result = new List<(string Id, string Name)>();
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
                foreach (var dev in devices)
                {
                    try
                    {
                        result.Add((dev.ID, dev.FriendlyName));
                    }
                    finally
                    {
                        dev.Dispose();
                    }
                }
            }
            catch { }
            return result;
        }

        public static string? FindFfmpegPath()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            string[] directCandidates =
            {
                Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "ffmpeg.exe"),
                Path.Combine(localAppData, "Niobe", "tools", "ffmpeg.exe"),
                @"C:\ffmpeg\bin\ffmpeg.exe",
                Path.Combine(programFiles, "ffmpeg", "bin", "ffmpeg.exe")
            };

            foreach (string path in directCandidates)
            {
                if (File.Exists(path)) return path;
            }

            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        string probe = Path.Combine(dir.Trim(), "ffmpeg.exe");
                        if (File.Exists(probe)) return probe;
                    }
                    catch { }
                }
            }

            try
            {
                string wingetPkgRoot = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
                if (Directory.Exists(wingetPkgRoot))
                {
                    foreach (string pkgDir in Directory.EnumerateDirectories(wingetPkgRoot, "*FFmpeg*"))
                    {
                        string? found = Directory.EnumerateFiles(pkgDir, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault();
                        if (!string.IsNullOrEmpty(found)) return found;
                    }
                }
            }
            catch { }

            return null;
        }

        private static string? _staticEncoderCache;

        public static string GetDetectedEncoderLabel()
        {
            if (!string.IsNullOrEmpty(_staticEncoderCache))
                return _staticEncoderCache;

            string? path = FindFfmpegPath();
            if (string.IsNullOrEmpty(path)) return "";

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = path,
                    Arguments = "-hide_banner -encoders",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(2500);

                    if (output.Contains("h264_nvenc", StringComparison.OrdinalIgnoreCase))
                        return _staticEncoderCache = "NVENC";
                    if (output.Contains("h264_amf", StringComparison.OrdinalIgnoreCase))
                        return _staticEncoderCache = "AMD AMF";
                    if (output.Contains("h264_qsv", StringComparison.OrdinalIgnoreCase))
                        return _staticEncoderCache = "Intel QSV";
                }
            }
            catch { }

            return _staticEncoderCache = "CPU x264";
        }

        public static async Task<(bool Success, string Message)> InstallFfmpegAsync(IProgress<string>? progress = null)
        {
            if (FindFfmpegPath() != null)
                return (true, "FFmpeg уже установлен");

            progress?.Report("Установка через winget...");
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "winget",
                    Arguments = "install --id Gyan.FFmpeg.Essentials --exact --silent --accept-package-agreements --accept-source-agreements",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                    await proc.WaitForExitAsync(cts.Token);
                    if (FindFfmpegPath() != null)
                    {
                        _staticEncoderCache = null;
                        return (true, "FFmpeg установлен и готов к записи");
                    }
                }
            }
            catch { }

            // Fallback: direct download of Gyan.dev FFmpeg release essentials archive
            string toolsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Niobe", "tools");
            string targetExe = Path.Combine(toolsDir, "ffmpeg.exe");
            string tempZip = Path.Combine(Path.GetTempPath(), $"niobe_ffmpeg_{Guid.NewGuid():N}.zip");

            try
            {
                Directory.CreateDirectory(toolsDir);
                progress?.Report("Загрузка FFmpeg...");

                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Niobe/1.2");

                using var resp = await http.GetAsync("https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip", HttpCompletionOption.ResponseHeadersRead);
                if (!resp.IsSuccessStatusCode)
                    return (false, $"Не удалось скачать FFmpeg (HTTP {(int)resp.StatusCode})");

                long? totalBytes = resp.Content.Headers.ContentLength;
                await using (var src = await resp.Content.ReadAsStreamAsync())
                await using (var dst = File.Create(tempZip))
                {
                    byte[] buffer = new byte[65536];
                    long readTotal = 0;
                    int lastPct = -1;
                    int n;
                    while ((n = await src.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await dst.WriteAsync(buffer, 0, n);
                        readTotal += n;
                        if (totalBytes > 0)
                        {
                            int pct = (int)Math.Clamp(readTotal * 100 / totalBytes.Value, 0, 100);
                            if (pct != lastPct)
                            {
                                lastPct = pct;
                                progress?.Report($"Загрузка FFmpeg: {pct}%");
                            }
                        }
                    }
                }

                progress?.Report("Распаковка ffmpeg.exe...");
                await Task.Run(() =>
                {
                    using var archive = ZipFile.OpenRead(tempZip);
                    var entry = archive.Entries.FirstOrDefault(e =>
                        e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase));
                    if (entry == null)
                        throw new FileNotFoundException("В архиве не найден ffmpeg.exe");

                    string tmpExe = targetExe + ".tmp";
                    entry.ExtractToFile(tmpExe, overwrite: true);
                    File.Move(tmpExe, targetExe, overwrite: true);
                });

                if (File.Exists(targetExe))
                {
                    _staticEncoderCache = null;
                    return (true, "FFmpeg установлен и готов к записи");
                }

                return (false, "Не удалось извлечь ffmpeg.exe");
            }
            catch (Exception ex)
            {
                return (false, $"Ошибка установки: {ex.Message}");
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }
        }

        private string DetectBestEncoder(string ffmpegPath)
        {
            if (!string.IsNullOrEmpty(_cachedBestEncoder))
                return _cachedBestEncoder;

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = "-hide_banner -encoders",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(2500);

                    if (output.Contains("h264_nvenc", StringComparison.OrdinalIgnoreCase))
                        return _cachedBestEncoder = "h264_nvenc";
                    if (output.Contains("h264_amf", StringComparison.OrdinalIgnoreCase))
                        return _cachedBestEncoder = "h264_amf";
                    if (output.Contains("h264_qsv", StringComparison.OrdinalIgnoreCase))
                        return _cachedBestEncoder = "h264_qsv";
                }
            }
            catch { }

            return _cachedBestEncoder = "libx264";
        }

        public bool StartRecording(ScreenRecordOptions options, out string? error)
        {
            error = null;
            if (_disposed)
            {
                error = "Рекордер отключён";
                return false;
            }
            if (IsRecording)
            {
                error = "Запись уже идёт";
                return false;
            }

            _cachedFfmpegPath ??= FindFfmpegPath();
            if (string.IsNullOrEmpty(_cachedFfmpegPath) || !File.Exists(_cachedFfmpegPath))
            {
                error = "FFmpeg не найден (установите Gyan.FFmpeg.Essentials)";
                return false;
            }

            try
            {
                Directory.CreateDirectory(options.OutputFolder);
            }
            catch (Exception ex)
            {
                error = $"Недопустимый путь сохранения: {ex.Message}";
                return false;
            }

            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
            _finalOutputPath = Path.Combine(options.OutputFolder, $"Запись {stamp}.mp4");
            _lastOptions = options;
            _retriedCpuFallback = false;

            string guid = Guid.NewGuid().ToString("N");
            _sysAudioActive = false;
            _micAudioActive = false;
            _tempVideoPath = null;
            _tempAudioPath = null;
            _tempMicPath = null;

            if (options.RecordSystemAudio)
            {
                string audPath = Path.Combine(Path.GetTempPath(), $"niobe_sys_{guid}.wav");
                if (TryStartSystemAudioCapture(audPath))
                {
                    _sysAudioActive = true;
                    _tempAudioPath = audPath;
                }
            }

            if (options.RecordMicrophone)
            {
                string micPath = Path.Combine(Path.GetTempPath(), $"niobe_mic_{guid}.wav");
                if (TryStartMicCapture(micPath, options.MicrophoneDeviceId))
                {
                    _micAudioActive = true;
                    _tempMicPath = micPath;
                }
            }

            if (_sysAudioActive || _micAudioActive)
            {
                _tempVideoPath = Path.Combine(Path.GetTempPath(), $"niobe_vid_{guid}.mp4");
            }

            string videoTarget = (_sysAudioActive || _micAudioActive) && !string.IsNullOrEmpty(_tempVideoPath)
                ? _tempVideoPath
                : _finalOutputPath;

            string encoder = DetectBestEncoder(_cachedFfmpegPath);
            if (!LaunchFfmpegProcess(_cachedFfmpegPath, options, videoTarget, encoder, out error))
            {
                StopAudioCapture();
                CleanupTempFiles();
                return false;
            }

            return true;
        }

        private bool TryStartSystemAudioCapture(string wavPath)
        {
            lock (_audioLock)
            {
                try
                {
                    var capture = new WasapiRecorderBuilder().WithLoopbackCapture().Build();
                    var writer = new WaveFileWriter(wavPath, capture.WaveFormat);

                    capture.DataAvailable += (buffer, flags, devicePos, qpcPos) =>
                    {
                        if (buffer.IsEmpty) return;
                        lock (_audioLock)
                        {
                            try
                            {
                                if (_wavWriter == null) return;
                                if (_audioScratch.Length < buffer.Length)
                                    _audioScratch = new byte[buffer.Length];
                                buffer.CopyTo(_audioScratch);
                                _wavWriter.Write(_audioScratch, 0, buffer.Length);
                            }
                            catch { }
                        }
                    };

                    var silent = new WasapiPlayerBuilder().WithSharedMode().Build();
                    silent.Init(new ZeroWaveProvider(capture.WaveFormat));

                    _loopbackCapture = capture;
                    _wavWriter = writer;
                    _silentPlayback = silent;

                    silent.Play();
                    capture.StartRecording();
                    return true;
                }
                catch
                {
                    try { _silentPlayback?.Dispose(); } catch { }
                    try { _loopbackCapture?.Dispose(); } catch { }
                    try { _wavWriter?.Dispose(); } catch { }
                    _silentPlayback = null;
                    _loopbackCapture = null;
                    _wavWriter = null;
                    try { if (File.Exists(wavPath)) File.Delete(wavPath); } catch { }
                    return false;
                }
            }
        }

        private bool TryStartMicCapture(string wavPath, string deviceId)
        {
            lock (_audioLock)
            {
                MMDevice? device = null;
                try
                {
                    using (var enumerator = new MMDeviceEnumerator())
                    {
                        if (!string.IsNullOrWhiteSpace(deviceId))
                        {
                            try
                            {
                                var candidate = enumerator.GetDevice(deviceId);
                                if (candidate != null && candidate.State == DeviceState.Active)
                                    device = candidate;
                                else
                                    candidate?.Dispose();
                            }
                            catch { }
                        }

                        device ??= enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                    }

                    if (device == null) return false;

                    var capture = new WasapiRecorderBuilder().WithDevice(device).WithSharedMode().Build();
                    var writer = new WaveFileWriter(wavPath, capture.WaveFormat);

                    capture.DataAvailable += (buffer, flags, devicePos, qpcPos) =>
                    {
                        if (buffer.IsEmpty) return;
                        lock (_audioLock)
                        {
                            try
                            {
                                if (_micWavWriter == null) return;
                                if (_micScratch.Length < buffer.Length)
                                    _micScratch = new byte[buffer.Length];
                                buffer.CopyTo(_micScratch);
                                _micWavWriter.Write(_micScratch, 0, buffer.Length);
                            }
                            catch { }
                        }
                    };

                    _micDevice = device;
                    _micCapture = capture;
                    _micWavWriter = writer;

                    capture.StartRecording();
                    return true;
                }
                catch
                {
                    try { _micCapture?.Dispose(); } catch { }
                    try { _micWavWriter?.Dispose(); } catch { }
                    try { device?.Dispose(); } catch { }
                    _micCapture = null;
                    _micWavWriter = null;
                    _micDevice = null;
                    try { if (File.Exists(wavPath)) File.Delete(wavPath); } catch { }
                    return false;
                }
            }
        }

        private void StopAudioCapture()
        {
            lock (_audioLock)
            {
                try { _loopbackCapture?.StopRecording(); } catch { }
                try { _silentPlayback?.Stop(); } catch { }
                try { _silentPlayback?.Dispose(); } catch { }
                _silentPlayback = null;
                try { _loopbackCapture?.Dispose(); } catch { }
                _loopbackCapture = null;
                try { _wavWriter?.Flush(); _wavWriter?.Dispose(); } catch { }
                _wavWriter = null;

                try { _micCapture?.StopRecording(); } catch { }
                try { _micCapture?.Dispose(); } catch { }
                _micCapture = null;
                try { _micDevice?.Dispose(); } catch { }
                _micDevice = null;
                try { _micWavWriter?.Flush(); _micWavWriter?.Dispose(); } catch { }
                _micWavWriter = null;
            }
        }

        private void CleanupTempFiles()
        {
            try { if (!string.IsNullOrEmpty(_tempVideoPath) && File.Exists(_tempVideoPath)) File.Delete(_tempVideoPath); } catch { }
            try { if (!string.IsNullOrEmpty(_tempAudioPath) && File.Exists(_tempAudioPath)) File.Delete(_tempAudioPath); } catch { }
            try { if (!string.IsNullOrEmpty(_tempMicPath) && File.Exists(_tempMicPath)) File.Delete(_tempMicPath); } catch { }
            _tempVideoPath = null;
            _tempAudioPath = null;
            _tempMicPath = null;
            _sysAudioActive = false;
            _micAudioActive = false;
        }

        private bool LaunchFfmpegProcess(string ffmpegPath, ScreenRecordOptions options, string targetPath, string encoder, out string? error)
        {
            error = null;
            try
            {
                int virtX = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN);
                int virtY = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN);
                int virtW = Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN);
                int virtH = Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN);

                int x = virtX;
                int y = virtY;
                int w = virtW;
                int h = virtH;

                if (options.PhysicalRegion.HasValue)
                {
                    var r = options.PhysicalRegion.Value;
                    int x1 = Math.Clamp(r.X, virtX, virtX + virtW - 16);
                    int y1 = Math.Clamp(r.Y, virtY, virtY + virtH - 16);
                    int maxW = (virtX + virtW) - x1;
                    int maxH = (virtY + virtH) - y1;
                    x = x1;
                    y = y1;
                    w = Math.Clamp(r.Width, 16, maxW);
                    h = Math.Clamp(r.Height, 16, maxH);
                }

                w &= ~1;
                h &= ~1;
                if (w < 16 || h < 16)
                {
                    error = "Область записи слишком мала";
                    return false;
                }

                int fps = options.Fps <= 30 ? 30 : 60;
                int drawMouse = options.DrawMouse ? 1 : 0;

                string codecArgs = (encoder, options.Quality) switch
                {
                    ("h264_nvenc", "Compact") => "-c:v h264_nvenc -preset p3 -rc vbr -cq 30 -b:v 0",
                    ("h264_nvenc", "Medium")  => "-c:v h264_nvenc -preset p4 -rc vbr -cq 24 -b:v 0",
                    ("h264_nvenc", _)         => "-c:v h264_nvenc -preset p4 -rc vbr -cq 19 -b:v 0",

                    ("h264_amf", "Compact")   => "-c:v h264_amf -quality speed",
                    ("h264_amf", "Medium")    => "-c:v h264_amf -quality balanced",
                    ("h264_amf", _)           => "-c:v h264_amf -quality quality",

                    ("h264_qsv", "Compact")   => "-c:v h264_qsv -global_quality 30",
                    ("h264_qsv", "Medium")    => "-c:v h264_qsv -global_quality 24",
                    ("h264_qsv", _)           => "-c:v h264_qsv -global_quality 19",

                    (_, "Compact")            => "-c:v libx264 -preset ultrafast -crf 30",
                    (_, "Medium")             => "-c:v libx264 -preset ultrafast -crf 24",
                    _                         => "-c:v libx264 -preset veryfast -crf 19"
                };

                string args = $"-y -f gdigrab -framerate {fps} -draw_mouse {drawMouse} -offset_x {x} -offset_y {y} -video_size {w}x{h} -i desktop {codecArgs} -pix_fmt yuv420p -movflags +faststart \"{targetPath}\"";

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = args,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardError = true
                };

                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                _stoppingIntentionally = false;
                proc.ErrorDataReceived += (s, e) => { };
                proc.Exited += (s, e) => OnFfmpegProcessExited(proc, ffmpegPath, targetPath, encoder);

                if (!proc.Start())
                {
                    proc.Dispose();
                    error = "Не удалось запустить процесс FFmpeg";
                    return false;
                }

                proc.BeginErrorReadLine();
                _ffmpegProcess = proc;
                IsRecording = true;
                _stopwatch.Restart();
                _tickTimer.Start();
                RecordingStateChanged?.Invoke(true, TimeSpan.Zero);
                return true;
            }
            catch (Exception ex)
            {
                error = $"Ошибка запуска записи: {ex.Message}";
                return false;
            }
        }

        private void OnFfmpegProcessExited(Process proc, string ffmpegPath, string targetPath, string encoder)
        {
            if (_disposed || _stoppingIntentionally) return;

            bool failedEarly = _stopwatch.Elapsed.TotalSeconds < 2.0;
            try { proc.Dispose(); } catch { }
            if (ReferenceEquals(_ffmpegProcess, proc))
            {
                _ffmpegProcess = null;
            }

            if (failedEarly && !_retriedCpuFallback && encoder != "libx264" && _lastOptions != null)
            {
                _retriedCpuFallback = true;
                _cachedBestEncoder = "libx264";
                try { if (File.Exists(targetPath)) File.Delete(targetPath); } catch { }

                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (_disposed) return;
                    if (!LaunchFfmpegProcess(ffmpegPath, _lastOptions, targetPath, "libx264", out var err))
                    {
                        StopAudioCapture();
                        CleanupTempFiles();
                        ResetRecordingState();
                        RecordingFinished?.Invoke(err ?? "Ошибка аппаратного и программного кодирования", false);
                    }
                });
                return;
            }

            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                StopAudioCapture();
                CleanupTempFiles();
                ResetRecordingState();
                RecordingFinished?.Invoke("Запись неожиданно завершилась", false);
            });
        }

        private void ResetRecordingState()
        {
            _tickTimer.Stop();
            _stopwatch.Reset();
            IsRecording = false;
            RecordingStateChanged?.Invoke(false, TimeSpan.Zero);
        }

        public async Task<string?> StopRecordingAsync()
        {
            var proc = _ffmpegProcess;
            string? finalPath = _finalOutputPath;
            string? tempVid = _tempVideoPath;
            string? tempSysAud = _tempAudioPath;
            string? tempMicAud = _tempMicPath;
            bool hadAnyAudio = _sysAudioActive || _micAudioActive;
            double micGain = _lastOptions?.MicrophoneGain ?? 1.0;
            string? ffmpegPath = _cachedFfmpegPath;

            if (proc == null)
            {
                StopAudioCapture();
                CleanupTempFiles();
                ResetRecordingState();
                return null;
            }

            _stoppingIntentionally = true;
            _ffmpegProcess = null;
            _tickTimer.Stop();
            _stopwatch.Stop();
            IsRecording = false;
            RecordingStateChanged?.Invoke(false, TimeSpan.Zero);

            StopAudioCapture();

            try
            {
                if (!proc.HasExited)
                {
                    try
                    {
                        await proc.StandardInput.WriteAsync("q\n");
                        await proc.StandardInput.FlushAsync();
                    }
                    catch { }

                    using var cts = new CancellationTokenSource(4000);
                    try
                    {
                        await proc.WaitForExitAsync(cts.Token);
                    }
                    catch
                    {
                        try { if (!proc.HasExited) proc.Kill(true); } catch { }
                    }
                }
            }
            catch { }
            finally
            {
                try { proc.Dispose(); } catch { }
            }

            if (hadAnyAudio && !string.IsNullOrEmpty(tempVid) && File.Exists(tempVid) && new FileInfo(tempVid).Length > 0 && !string.IsNullOrEmpty(finalPath))
            {
                bool hasSys = !string.IsNullOrEmpty(tempSysAud) && File.Exists(tempSysAud) && new FileInfo(tempSysAud).Length > 128;
                bool hasMic = !string.IsNullOrEmpty(tempMicAud) && File.Exists(tempMicAud) && new FileInfo(tempMicAud).Length > 128;

                bool muxed = false;
                if ((hasSys || hasMic) && !string.IsNullOrEmpty(ffmpegPath))
                {
                    muxed = await Task.Run(() =>
                        TryMuxVideoAndAudio(ffmpegPath, tempVid, hasSys ? tempSysAud : null, hasMic ? tempMicAud : null, micGain, finalPath));
                }

                if (!muxed)
                {
                    try { File.Move(tempVid, finalPath, overwrite: true); } catch { }
                }
            }

            CleanupTempFiles();

            if (!string.IsNullOrEmpty(finalPath) && File.Exists(finalPath) && new FileInfo(finalPath).Length > 0)
            {
                RecordingFinished?.Invoke(finalPath, true);
                return finalPath;
            }

            RecordingFinished?.Invoke("Не удалось сохранить видеозапись", false);
            return null;
        }

        private static bool TryMuxVideoAndAudio(
            string ffmpegPath,
            string videoPath,
            string? sysAudioPath,
            string? micAudioPath,
            double micGain,
            string finalPath)
        {
            try
            {
                string gainStr = Math.Clamp(micGain, 0.5, 2.0).ToString("0.00", CultureInfo.InvariantCulture);
                string args;

                if (!string.IsNullOrEmpty(sysAudioPath) && !string.IsNullOrEmpty(micAudioPath))
                {
                    args = $"-y -i \"{videoPath}\" -i \"{sysAudioPath}\" -i \"{micAudioPath}\" " +
                           $"-filter_complex \"[1:a]volume=1.0[a0];[2:a]volume={gainStr}[a1];[a0][a1]amix=inputs=2:duration=longest:dropout_transition=0:normalize=0[aout]\" " +
                           $"-map 0:v -map \"[aout]\" -c:v copy -c:a aac -b:a 192k -shortest -movflags +faststart \"{finalPath}\"";
                }
                else if (!string.IsNullOrEmpty(sysAudioPath))
                {
                    args = $"-y -i \"{videoPath}\" -i \"{sysAudioPath}\" -c:v copy -c:a aac -b:a 192k -shortest -movflags +faststart \"{finalPath}\"";
                }
                else
                {
                    args = $"-y -i \"{videoPath}\" -i \"{micAudioPath}\" -af \"volume={gainStr}\" -c:v copy -c:a aac -b:a 192k -shortest -movflags +faststart \"{finalPath}\"";
                }

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = args,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardError = true
                };
                using var muxProc = Process.Start(psi);
                if (muxProc == null) return false;
                muxProc.BeginErrorReadLine();
                if (!muxProc.WaitForExit(20000))
                {
                    try { muxProc.Kill(true); } catch { }
                    return false;
                }
                return muxProc.ExitCode == 0 && File.Exists(finalPath) && new FileInfo(finalPath).Length > 0;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stoppingIntentionally = true;
            _tickTimer.Stop();
            _stopwatch.Stop();

            StopAudioCapture();

            if (_ffmpegProcess != null)
            {
                try
                {
                    if (!_ffmpegProcess.HasExited)
                    {
                        try
                        {
                            _ffmpegProcess.StandardInput.Write("q\n");
                            _ffmpegProcess.StandardInput.Flush();
                            _ffmpegProcess.WaitForExit(1500);
                        }
                        catch { }
                        if (!_ffmpegProcess.HasExited)
                            _ffmpegProcess.Kill(true);
                    }
                    _ffmpegProcess.Dispose();
                }
                catch { }
                _ffmpegProcess = null;
            }

            CleanupTempFiles();
        }
    }
}
