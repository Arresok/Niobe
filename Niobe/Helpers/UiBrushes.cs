using System.Collections.Concurrent;
using System.Windows.Media;

namespace Niobe.Helpers
{
    internal static class UiBrushes
    {
        private static readonly ConcurrentDictionary<uint, SolidColorBrush> Cache = new();

        public static readonly FontFamily FluentIconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

        public static SolidColorBrush Get(Color color)
        {
            uint key = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
            return Cache.GetOrAdd(key, static (_, c) =>
            {
                var brush = new SolidColorBrush(c);
                brush.Freeze();
                return brush;
            }, color);
        }

        public static SolidColorBrush Get(byte r, byte g, byte b) =>
            Get(Color.FromRgb(r, g, b));

        public static SolidColorBrush Get(byte a, byte r, byte g, byte b) =>
            Get(Color.FromArgb(a, r, g, b));

        public static SolidColorBrush FromHex(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return Brushes.White;
            try
            {
                object? converted = ColorConverter.ConvertFromString(hex);
                if (converted is Color c)
                    return Get(c);
            }
            catch { }
            return Brushes.White;
        }
    }
}
