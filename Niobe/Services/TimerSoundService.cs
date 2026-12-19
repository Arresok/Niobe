using System;
using System.IO;
using System.Media;
using System.Threading;
using System.Threading.Tasks;

namespace Niobe.Services
{
    public static class TimerSoundService
    {
        private const int SampleRate = 44100;
        private static readonly object Gate = new();
        private static CancellationTokenSource? _activeCts;

        public static readonly (string Label, string Key)[] Presets =
        {
            ("Кристалл", "Crystal"),
            ("Мягкий звон", "Chime"),
            ("Цифровой пульс", "Pulse"),
            ("Дзен-гонг", "Zen"),
            ("Свой WAV", "Custom")
        };

        public static void PlayTimerComplete(NiobeSettings settings)
        {
            if (settings == null || !settings.TimerSoundEnabled) return;
            PlayInternal(settings.TimerSoundPreset, settings.TimerSoundVolume, settings.TimerSoundRepeat, settings.TimerCustomSoundPath);
        }

        public static void PlayPreview(string preset, double volume, int repeat, string? customPath)
        {
            PlayInternal(preset, volume, Math.Clamp(repeat, 1, 3), customPath);
        }

        public static void StopPlayback()
        {
            lock (Gate)
            {
                try
                {
                    _activeCts?.Cancel();
                    _activeCts?.Dispose();
                }
                catch { }
                _activeCts = null;
            }
        }

        private static void PlayInternal(string? preset, double volume, int repeat, string? customPath)
        {
            string normalizedPreset = string.IsNullOrWhiteSpace(preset) ? "Crystal" : preset;
            double clampedVol = Math.Clamp(volume, 0.1, 1.0);
            int clampedRepeat = Math.Clamp(repeat, 1, 3);

            CancellationTokenSource cts;
            lock (Gate)
            {
                try
                {
                    _activeCts?.Cancel();
                    _activeCts?.Dispose();
                }
                catch { }
                cts = new CancellationTokenSource();
                _activeCts = cts;
            }

            var ct = cts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    byte[] wavBytes = LoadOrSynthesizeWav(normalizedPreset, clampedVol, customPath);
                    int gapMs = string.Equals(normalizedPreset, "Zen", StringComparison.OrdinalIgnoreCase) ? 450 : 280;

                    for (int i = 0; i < clampedRepeat; i++)
                    {
                        if (ct.IsCancellationRequested) break;

                        using var ms = new MemoryStream(wavBytes, writable: false);
                        using var player = new SoundPlayer(ms);
                        player.Load();

                        using var reg = ct.Register(() =>
                        {
                            try { player.Stop(); } catch { }
                        });

                        player.PlaySync();

                        if (i + 1 < clampedRepeat && !ct.IsCancellationRequested)
                        {
                            await Task.Delay(gapMs, ct).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch { }
            }, ct);
        }

        private static byte[] LoadOrSynthesizeWav(string preset, double volume, string? customPath)
        {
            if (string.Equals(preset, "Custom", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(customPath) &&
                File.Exists(customPath))
            {
                try
                {
                    byte[] raw = File.ReadAllBytes(customPath);
                    return TryScalePcm16Wav(raw, volume);
                }
                catch { }
            }

            return preset switch
            {
                "Chime" => SynthesizeChime(volume),
                "Pulse" => SynthesizePulse(volume),
                "Zen" => SynthesizeZen(volume),
                _ => SynthesizeCrystal(volume)
            };
        }

        private static byte[] SynthesizeCrystal(double volume)
        {
            var notes = new (double Freq, double Start, double Dur, double Gain)[]
            {
                (1046.50, 0.00, 0.65, 0.42), // C6
                (1318.51, 0.11, 0.65, 0.38), // E6
                (1567.98, 0.22, 0.70, 0.36), // G6
                (2093.00, 0.34, 0.90, 0.32)  // C7
            };

            return RenderWav(1.30, volume, t =>
            {
                double sum = 0.0;
                foreach (var n in notes)
                {
                    double dt = t - n.Start;
                    if (dt < 0 || dt > n.Dur) continue;
                    double env = Envelope(dt, 0.012, n.Dur, 4.2);
                    double s = Math.Sin(2.0 * Math.PI * n.Freq * dt)
                             + 0.26 * Math.Sin(2.0 * Math.PI * n.Freq * 2.0 * dt)
                             + 0.10 * Math.Sin(2.0 * Math.PI * n.Freq * 3.0 * dt);
                    sum += s * env * n.Gain;
                }
                return sum;
            });
        }

        private static byte[] SynthesizeChime(double volume)
        {
            var notes = new (double Freq, double Start, double Dur, double Gain)[]
            {
                (880.00, 0.00, 0.72, 0.48),  // A5
                (1174.66, 0.19, 0.95, 0.44)  // D6
            };

            return RenderWav(1.22, volume, t =>
            {
                double sum = 0.0;
                foreach (var n in notes)
                {
                    double dt = t - n.Start;
                    if (dt < 0 || dt > n.Dur) continue;
                    double env = Envelope(dt, 0.016, n.Dur, 3.6);
                    double s = Math.Sin(2.0 * Math.PI * n.Freq * dt)
                             + 0.20 * Math.Sin(2.0 * Math.PI * n.Freq * 2.0 * dt)
                             + 0.06 * Math.Sin(2.0 * Math.PI * n.Freq * 3.0 * dt);
                    sum += s * env * n.Gain;
                }
                return sum;
            });
        }

        private static byte[] SynthesizePulse(double volume)
        {
            var notes = new (double Freq, double Start, double Dur, double Gain)[]
            {
                (880.00, 0.00, 0.14, 0.56),
                (1174.66, 0.16, 0.22, 0.58),
                (880.00, 0.44, 0.14, 0.50),
                (1174.66, 0.60, 0.28, 0.54)
            };

            return RenderWav(0.95, volume, t =>
            {
                double sum = 0.0;
                foreach (var n in notes)
                {
                    double dt = t - n.Start;
                    if (dt < 0 || dt > n.Dur) continue;
                    double env = Envelope(dt, 0.008, n.Dur, 5.2);
                    double s = Math.Sin(2.0 * Math.PI * n.Freq * dt)
                             + 0.18 * Math.Sin(2.0 * Math.PI * n.Freq * 2.0 * dt);
                    sum += s * env * n.Gain;
                }
                return sum;
            });
        }

        private static byte[] SynthesizeZen(double volume)
        {
            var chord = new (double Freq, double Gain, double Decay)[]
            {
                (293.66, 0.46, 1.45), // D4
                (440.00, 0.34, 1.75), // A4
                (587.33, 0.28, 2.05)  // D5
            };

            return RenderWav(2.15, volume, t =>
            {
                double sum = 0.0;
                foreach (var c in chord)
                {
                    double env = Envelope(t, 0.045, 2.10, c.Decay);
                    double s = Math.Sin(2.0 * Math.PI * c.Freq * t)
                             + 0.14 * Math.Sin(2.0 * Math.PI * c.Freq * 2.0 * t);
                    sum += s * env * c.Gain;
                }
                return sum;
            });
        }

        private static double Envelope(double dt, double attack, double duration, double decayRate)
        {
            if (dt < 0 || dt > duration) return 0.0;
            double a = dt < attack ? dt / Math.Max(0.001, attack) : 1.0;
            double d = Math.Exp(-decayRate * Math.Max(0.0, dt - attack));
            double tailFade = dt > duration - 0.03 ? (duration - dt) / 0.03 : 1.0;
            return a * d * Math.Clamp(tailFade, 0.0, 1.0);
        }

        private static byte[] RenderWav(double durationSec, double volume, Func<double, double> sampleFn)
        {
            int frames = (int)(SampleRate * durationSec);
            int channels = 2;
            int dataBytes = frames * channels * 2;

            using var ms = new MemoryStream(44 + dataBytes);
            using var bw = new BinaryWriter(ms);

            // RIFF/WAVE header (16-bit PCM stereo)
            bw.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' });
            bw.Write(36 + dataBytes);
            bw.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E' });
            bw.Write(new[] { (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
            bw.Write(16);
            bw.Write((short)1); // PCM
            bw.Write((short)channels);
            bw.Write(SampleRate);
            bw.Write(SampleRate * channels * 2);
            bw.Write((short)(channels * 2));
            bw.Write((short)16);
            bw.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' });
            bw.Write(dataBytes);

            double gain = Math.Clamp(volume, 0.1, 1.0) * 0.9;
            for (int i = 0; i < frames; i++)
            {
                double t = i / (double)SampleRate;
                double raw = Math.Tanh(sampleFn(t) * 1.15) * gain;
                short pcm = (short)Math.Clamp((int)Math.Round(raw * short.MaxValue), short.MinValue, short.MaxValue);
                bw.Write(pcm); // L
                bw.Write(pcm); // R
            }

            return ms.ToArray();
        }

        private static byte[] TryScalePcm16Wav(byte[] wav, double volume)
        {
            if (Math.Abs(volume - 1.0) < 0.01 || wav.Length < 44)
                return wav;

            try
            {
                // Validate RIFF/WAVE PCM 16-bit
                if (wav[0] != 'R' || wav[1] != 'I' || wav[2] != 'F' || wav[3] != 'F' ||
                    wav[8] != 'W' || wav[9] != 'A' || wav[10] != 'V' || wav[11] != 'E')
                {
                    return wav;
                }

                short audioFormat = 0;
                short bitsPerSample = 0;
                int dataOffset = -1;
                int dataSize = 0;

                int pos = 12;
                while (pos + 8 <= wav.Length)
                {
                    string chunkId = System.Text.Encoding.ASCII.GetString(wav, pos, 4);
                    int chunkSize = BitConverter.ToInt32(wav, pos + 4);
                    if (chunkSize < 0 || pos + 8 + chunkSize > wav.Length) break;

                    if (chunkId == "fmt " && chunkSize >= 16)
                    {
                        audioFormat = BitConverter.ToInt16(wav, pos + 8);
                        bitsPerSample = BitConverter.ToInt16(wav, pos + 22);
                    }
                    else if (chunkId == "data")
                    {
                        dataOffset = pos + 8;
                        dataSize = chunkSize;
                        break;
                    }
                    pos += 8 + chunkSize + (chunkSize & 1);
                }

                if (audioFormat != 1 || bitsPerSample != 16 || dataOffset < 0 || dataSize <= 0)
                    return wav;

                byte[] copy = (byte[])wav.Clone();
                int end = Math.Min(copy.Length - 1, dataOffset + dataSize - 1);
                for (int i = dataOffset; i < end; i += 2)
                {
                    short sample = BitConverter.ToInt16(copy, i);
                    short scaled = (short)Math.Clamp((int)Math.Round(sample * volume), short.MinValue, short.MaxValue);
                    copy[i] = (byte)(scaled & 0xFF);
                    copy[i + 1] = (byte)((scaled >> 8) & 0xFF);
                }
                return copy;
            }
            catch
            {
                return wav;
            }
        }
    }
}
