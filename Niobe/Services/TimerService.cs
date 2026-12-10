using System;
using System.Windows.Threading;

namespace Niobe.Services
{
    public enum TimerRunMode
    {
        Countdown,
        Pomodoro
    }

    public enum TimerState
    {
        Idle,
        Running,
        Paused
    }

    public sealed class TimerService : IDisposable
    {
        private readonly DispatcherTimer _tickTimer;
        private DateTime _targetUtc;
        private TimeSpan _pausedRemaining;
        private int _defaultMinutes = 5;
        private int _pomodoroFocusMinutes = 25;
        private int _pomodoroBreakMinutes = 5;

        public TimerRunMode Mode { get; private set; } = TimerRunMode.Countdown;
        public TimerState State { get; private set; } = TimerState.Idle;
        public bool IsBreak { get; private set; }
        public int PomodoroCycle { get; private set; } = 1;
        public TimeSpan TotalDuration { get; private set; } = TimeSpan.FromMinutes(5);
        public TimeSpan Remaining { get; private set; } = TimeSpan.FromMinutes(5);

        public bool IsActive => State == TimerState.Running || State == TimerState.Paused;

        public double Progress
        {
            get
            {
                if (TotalDuration.TotalSeconds <= 0.1) return 0.0;
                double done = 1.0 - (Remaining.TotalSeconds / TotalDuration.TotalSeconds);
                return Math.Clamp(done, 0.0, 1.0);
            }
        }

        public event Action? StateChanged;
        public event Action<TimerRunMode, bool>? TimerCompleted;

        public TimerService()
        {
            _tickTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _tickTimer.Tick += OnTick;
        }

        public void Configure(int defaultMinutes, int focusMinutes, int breakMinutes)
        {
            _defaultMinutes = Math.Clamp(defaultMinutes, 1, 180);
            _pomodoroFocusMinutes = Math.Clamp(focusMinutes, 5, 90);
            _pomodoroBreakMinutes = Math.Clamp(breakMinutes, 1, 30);

            if (State == TimerState.Idle)
            {
                ResetIdleDuration();
                StateChanged?.Invoke();
            }
        }

        public void SetMode(TimerRunMode mode)
        {
            if (Mode == mode && State == TimerState.Idle) return;

            _tickTimer.Stop();
            Mode = mode;
            State = TimerState.Idle;
            IsBreak = false;
            PomodoroCycle = 1;
            ResetIdleDuration();
            StateChanged?.Invoke();
        }

        public void SetPomodoroDurations(int focusMinutes, int breakMinutes)
        {
            _pomodoroFocusMinutes = Math.Clamp(focusMinutes, 5, 90);
            _pomodoroBreakMinutes = Math.Clamp(breakMinutes, 1, 30);
            Mode = TimerRunMode.Pomodoro;
            _tickTimer.Stop();
            State = TimerState.Idle;
            IsBreak = false;
            PomodoroCycle = 1;
            ResetIdleDuration();
            StateChanged?.Invoke();
        }

        public void SetCountdownDuration(TimeSpan duration)
        {
            TimeSpan clamped = TimeSpan.FromSeconds(Math.Clamp(duration.TotalSeconds, 60, 180 * 60));
            Mode = TimerRunMode.Countdown;
            _defaultMinutes = Math.Max(1, (int)Math.Round(clamped.TotalMinutes));
            _tickTimer.Stop();
            State = TimerState.Idle;
            IsBreak = false;
            TotalDuration = clamped;
            Remaining = clamped;
            _pausedRemaining = clamped;
            StateChanged?.Invoke();
        }

        public void AdjustMinutes(int deltaMinutes)
        {
            if (State == TimerState.Running)
            {
                TimeSpan rem = _targetUtc - DateTime.UtcNow + TimeSpan.FromMinutes(deltaMinutes);
                if (rem.TotalSeconds < 10) rem = TimeSpan.FromSeconds(10);
                _targetUtc = DateTime.UtcNow + rem;
                TotalDuration = TimeSpan.FromSeconds(Math.Max(TotalDuration.TotalSeconds + deltaMinutes * 60.0, rem.TotalSeconds));
                Remaining = rem;
            }
            else if (State == TimerState.Paused)
            {
                TimeSpan rem = _pausedRemaining + TimeSpan.FromMinutes(deltaMinutes);
                if (rem.TotalSeconds < 60) rem = TimeSpan.FromMinutes(1);
                if (rem.TotalMinutes > 180) rem = TimeSpan.FromMinutes(180);
                _pausedRemaining = rem;
                Remaining = rem;
                TotalDuration = TimeSpan.FromSeconds(Math.Max(TotalDuration.TotalSeconds, rem.TotalSeconds));
            }
            else
            {
                int newMin = Math.Clamp((int)Math.Round(TotalDuration.TotalMinutes) + deltaMinutes, 1, 180);
                if (Mode == TimerRunMode.Countdown)
                {
                    _defaultMinutes = newMin;
                }
                TotalDuration = TimeSpan.FromMinutes(newMin);
                Remaining = TotalDuration;
                _pausedRemaining = TotalDuration;
            }

            StateChanged?.Invoke();
        }

        public void StartOrResume()
        {
            if (State == TimerState.Running) return;

            if (State == TimerState.Paused && _pausedRemaining.TotalSeconds >= 1)
            {
                Remaining = _pausedRemaining;
            }
            else if (Remaining.TotalSeconds < 1)
            {
                ResetIdleDuration();
            }

            _targetUtc = DateTime.UtcNow + Remaining;
            State = TimerState.Running;
            _tickTimer.Start();
            StateChanged?.Invoke();
        }

        public void Pause()
        {
            if (State != TimerState.Running) return;

            _tickTimer.Stop();
            TimeSpan rem = _targetUtc - DateTime.UtcNow;
            if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;
            Remaining = rem;
            _pausedRemaining = rem;
            State = TimerState.Paused;
            StateChanged?.Invoke();
        }

        public void ToggleStartPause()
        {
            if (State == TimerState.Running) Pause();
            else StartOrResume();
        }

        public void Reset()
        {
            _tickTimer.Stop();
            State = TimerState.Idle;
            IsBreak = false;
            ResetIdleDuration();
            StateChanged?.Invoke();
        }

        public void SkipPomodoroPhase(bool autoStart = false)
        {
            if (Mode != TimerRunMode.Pomodoro) return;

            _tickTimer.Stop();
            if (!IsBreak)
            {
                IsBreak = true;
            }
            else
            {
                IsBreak = false;
                PomodoroCycle++;
            }

            TotalDuration = TimeSpan.FromMinutes(IsBreak ? _pomodoroBreakMinutes : _pomodoroFocusMinutes);
            Remaining = TotalDuration;
            _pausedRemaining = TotalDuration;
            State = TimerState.Idle;

            if (autoStart)
            {
                StartOrResume();
            }
            else
            {
                StateChanged?.Invoke();
            }
        }

        private void ResetIdleDuration()
        {
            int mins = Mode == TimerRunMode.Pomodoro
                ? (IsBreak ? _pomodoroBreakMinutes : _pomodoroFocusMinutes)
                : _defaultMinutes;
            TotalDuration = TimeSpan.FromMinutes(Math.Max(1, mins));
            Remaining = TotalDuration;
            _pausedRemaining = TotalDuration;
        }

        private void OnTick(object? sender, EventArgs e)
        {
            if (State != TimerState.Running)
            {
                _tickTimer.Stop();
                return;
            }

            TimeSpan rem = _targetUtc - DateTime.UtcNow;
            if (rem <= TimeSpan.Zero)
            {
                _tickTimer.Stop();
                TimerRunMode finishedMode = Mode;
                bool wasBreak = IsBreak;

                State = TimerState.Idle;
                if (finishedMode == TimerRunMode.Pomodoro)
                {
                    if (!wasBreak)
                    {
                        IsBreak = true;
                        TotalDuration = TimeSpan.FromMinutes(_pomodoroBreakMinutes);
                    }
                    else
                    {
                        IsBreak = false;
                        PomodoroCycle++;
                        TotalDuration = TimeSpan.FromMinutes(_pomodoroFocusMinutes);
                    }
                    Remaining = TotalDuration;
                    _pausedRemaining = TotalDuration;
                }
                else
                {
                    Remaining = TotalDuration;
                    _pausedRemaining = TotalDuration;
                }

                StateChanged?.Invoke();
                TimerCompleted?.Invoke(finishedMode, wasBreak);
                return;
            }

            Remaining = rem;
            StateChanged?.Invoke();
        }

        public static string FormatCountdown(TimeSpan ts)
        {
            if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
            int totalSec = (int)Math.Ceiling(ts.TotalSeconds);
            int hours = totalSec / 3600;
            int mins = (totalSec % 3600) / 60;
            int secs = totalSec % 60;
            return hours > 0 ? $"{hours}:{mins:D2}:{secs:D2}" : $"{mins:D2}:{secs:D2}";
        }

        public void Dispose()
        {
            _tickTimer.Stop();
        }
    }
}
