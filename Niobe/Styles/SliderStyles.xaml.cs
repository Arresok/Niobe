using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Niobe.Styles
{
    public partial class SliderStyles : ResourceDictionary
    {
        public SliderStyles()
        {
            InitializeComponent();
        }

        private static void SetSliderValueFromMouse(Slider slider, MouseEventArgs e)
        {
            var track = slider.Template?.FindName("PART_Track", slider) as Track;
            if (track != null && track.ActualWidth > 0)
            {
                double val = track.ValueFromPoint(e.GetPosition(track));
                if (!double.IsNaN(val) && !double.IsInfinity(val))
                {
                    slider.Value = Math.Clamp(val, slider.Minimum, slider.Maximum);
                }
            }
        }

        private void VolumeSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is Slider slider)
            {
                SetSliderValueFromMouse(slider, e);
                slider.CaptureMouse();
                e.Handled = true;
            }
        }

        private void VolumeSlider_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (sender is Slider slider && slider.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
            {
                SetSliderValueFromMouse(slider, e);
            }
        }

        private void VolumeSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is Slider slider && slider.IsMouseCaptured)
            {
                slider.ReleaseMouseCapture();
                e.Handled = true;
            }
        }
    }
}
