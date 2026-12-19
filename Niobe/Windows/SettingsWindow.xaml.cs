using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Niobe.Helpers;
using Niobe.Native;
using Niobe.Services;

namespace Niobe.Windows
{
    public partial class SettingsWindow : Window
    {
        private int _monitorIndex;

        public StackPanel ContentContainerPanel => ContentContainer;
        public ScrollViewer ContentScroll => ContentScrollViewer;

        public event Action<int>? CategorySelected;
        public event Action? ResetRequested;

        public SettingsWindow()
        {
            InitializeComponent();
            Loaded += SettingsWindow_Loaded;
        }

        private void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
        {
            CenterOnMonitor(_monitorIndex);

            var fadeIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            RootModalBorder.BeginAnimation(OpacityProperty, fadeIn);
        }

        public void SetVersionText(string version)
        {
            if (SettingsVersionText != null && !string.IsNullOrWhiteSpace(version))
            {
                SettingsVersionText.Text = version;
            }
        }

        public void ApplyWindowTheme(ThemePalette theme, Brush? liquidBg, Brush? liquidBorder, Brush cardBorderBrush)
        {
            if (RootModalBorder == null) return;
            RootModalBorder.Background = UiBrushes.Get(10, 10, 13);
            RootModalBorder.BorderBrush = UiBrushes.Get(38, 38, 46);
        }

        public void UpdateNavVisuals(int activeCategory, ThemePalette theme, Color accentColor)
        {
            Resources["ThemeAccentText"] = UiBrushes.Get(accentColor);

            var navBtns = new[]
            {
                SettingsCatBtn0, SettingsCatBtn1, SettingsCatBtn2, SettingsCatBtn3, SettingsCatBtn4,
                SettingsCatBtn5, SettingsCatBtn6, SettingsCatBtn7, SettingsCatBtn8, SettingsCatBtn9
            };
            var activeBg = UiBrushes.Get(28, 28, 36);
            var activeBorder = UiBrushes.Get(Color.FromArgb(145, accentColor.R, accentColor.G, accentColor.B));

            for (int i = 0; i < navBtns.Length; i++)
            {
                var btn = navBtns[i];
                if (btn == null) continue;
                bool active = i == activeCategory;
                btn.Background = active ? activeBg : Brushes.Transparent;
                btn.BorderBrush = active ? activeBorder : Brushes.Transparent;
            }
        }

        public void CenterOnMonitor(int monitorIndex)
        {
            _monitorIndex = monitorIndex;
            try
            {
                var monitors = Win32.GetMonitors();
                if (monitors.Count > 0)
                {
                    Win32.MonitorDisplayInfo? target = null;
                    if (monitorIndex > 0 && monitorIndex <= monitors.Count)
                    {
                        target = monitors[monitorIndex - 1];
                    }
                    target ??= monitors.Find(m => m.IsPrimary) ?? monitors[0];

                    var source = PresentationSource.FromVisual(this);
                    if (source?.CompositionTarget != null)
                    {
                        var fromDev = source.CompositionTarget.TransformFromDevice;
                        var topLeft = fromDev.Transform(new Point(target.Bounds.Left, target.Bounds.Top));
                        var bottomRight = fromDev.Transform(new Point(target.Bounds.Right, target.Bounds.Bottom));
                        double monW = bottomRight.X - topLeft.X;
                        double monH = bottomRight.Y - topLeft.Y;

                        Width = Math.Min(860, Math.Max(640, monW - 40));
                        Height = Math.Min(720, Math.Max(460, monH - 48));
                        Left = topLeft.X + (monW - Width) / 2.0;
                        Top = topLeft.Y + (monH - Height) / 2.0;
                        return;
                    }
                }
            }
            catch { }

            var wa = SystemParameters.WorkArea;
            Width = Math.Min(860, Math.Max(640, wa.Width - 40));
            Height = Math.Min(720, Math.Max(460, wa.Height - 48));
            Left = wa.Left + (wa.Width - Width) / 2.0;
            Top = wa.Top + (wa.Height - Height) / 2.0;
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        }

        private void CategoryBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag != null && int.TryParse(btn.Tag.ToString(), out int cat))
            {
                CategorySelected?.Invoke(Math.Clamp(cat, 0, 9));
            }
        }

        private void ResetBtn_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ResetRequested?.Invoke();
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
