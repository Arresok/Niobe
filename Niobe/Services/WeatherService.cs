using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace Niobe.Services
{
    public sealed record WeatherCityOption(
        string Name,
        string Admin1,
        string Country,
        double Latitude,
        double Longitude)
    {
        public string DisplayLabel
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Admin1) && !string.Equals(Admin1, Name, StringComparison.OrdinalIgnoreCase))
                    return string.IsNullOrWhiteSpace(Country) ? $"{Name}, {Admin1}" : $"{Name}, {Admin1}, {Country}";
                return string.IsNullOrWhiteSpace(Country) ? Name : $"{Name}, {Country}";
            }
        }
    }

    public sealed record HourlyWeatherPoint(
        DateTime Time,
        double TempC,
        int WeatherCode,
        int PrecipProb,
        bool IsDay);

    public sealed record DailyWeatherPoint(
        DateTime Date,
        int WeatherCode,
        double TempMaxC,
        double TempMinC,
        int PrecipProbMax,
        string Sunrise,
        string Sunset);

    public sealed record WeatherSnapshot(
        string LocationName,
        double TempC,
        double FeelsLikeC,
        int WeatherCode,
        bool IsDay,
        int Humidity,
        double WindSpeedMs,
        double PressureMmHg,
        string Sunrise,
        string Sunset,
        List<HourlyWeatherPoint> Hourly,
        List<DailyWeatherPoint> Daily,
        DateTime UpdatedLocal);

    public sealed class WeatherService
    {
        private static readonly HttpClient Http = new()
        {
            Timeout = TimeSpan.FromSeconds(12)
        };

        public async Task<WeatherCityOption?> DetectLocationByIpAsync(CancellationToken ct = default)
        {
            // Primary: ipwho.is
            try
            {
                using var res = await Http.GetAsync("https://ipwho.is/?lang=ru", ct).ConfigureAwait(false);
                if (res.IsSuccessStatusCode)
                {
                    string json = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    bool ok = !root.TryGetProperty("success", out var sProp) || sProp.GetBoolean();
                    if (ok &&
                        root.TryGetProperty("latitude", out var latEl) &&
                        root.TryGetProperty("longitude", out var lonEl))
                    {
                        double lat = latEl.GetDouble();
                        double lon = lonEl.GetDouble();
                        string city = root.TryGetProperty("city", out var cEl) ? cEl.GetString() ?? "" : "";
                        string region = root.TryGetProperty("region", out var rEl) ? rEl.GetString() ?? "" : "";
                        string country = root.TryGetProperty("country", out var coEl) ? coEl.GetString() ?? "" : "";
                        if (!string.IsNullOrWhiteSpace(city))
                        {
                            return new WeatherCityOption(city, region, country, lat, lon);
                        }
                    }
                }
            }
            catch { }

            // Fallback: geojs.io
            try
            {
                using var res = await Http.GetAsync("https://get.geojs.io/v1/ip/geo.json", ct).ConfigureAwait(false);
                if (res.IsSuccessStatusCode)
                {
                    string json = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    string? latStr = root.TryGetProperty("latitude", out var latEl) ? latEl.GetString() : null;
                    string? lonStr = root.TryGetProperty("longitude", out var lonEl) ? lonEl.GetString() : null;
                    if (double.TryParse(latStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) &&
                        double.TryParse(lonStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                    {
                        string city = root.TryGetProperty("city", out var cEl) ? cEl.GetString() ?? "" : "";
                        string region = root.TryGetProperty("region", out var rEl) ? rEl.GetString() ?? "" : "";
                        string country = root.TryGetProperty("country", out var coEl) ? coEl.GetString() ?? "" : "";
                        if (string.IsNullOrWhiteSpace(city)) city = "Моё местоположение";
                        return new WeatherCityOption(city, region, country, lat, lon);
                    }
                }
            }
            catch { }

            return null;
        }

        public async Task<List<WeatherCityOption>> SearchCitiesAsync(string query, CancellationToken ct = default)
        {
            var list = new List<WeatherCityOption>();
            string q = (query ?? "").Trim();
            if (q.Length < 2) return list;

            string url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(q)}&count=6&language=ru&format=json";
            using var res = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return list;

            string json = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var item in results.EnumerateArray())
            {
                string name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(name)) continue;
                string admin1 = item.TryGetProperty("admin1", out var aEl) ? aEl.GetString() ?? "" : "";
                string country = item.TryGetProperty("country", out var cEl) ? cEl.GetString() ?? "" : "";
                double lat = item.TryGetProperty("latitude", out var latEl) ? latEl.GetDouble() : 0.0;
                double lon = item.TryGetProperty("longitude", out var lonEl) ? lonEl.GetDouble() : 0.0;
                list.Add(new WeatherCityOption(name, admin1, country, lat, lon));
            }
            return list;
        }

        public async Task<WeatherSnapshot> FetchWeatherAsync(
            double lat,
            double lon,
            string locationLabel,
            CancellationToken ct = default)
        {
            string latS = lat.ToString("0.####", CultureInfo.InvariantCulture);
            string lonS = lon.ToString("0.####", CultureInfo.InvariantCulture);

            string url =
                $"https://api.open-meteo.com/v1/forecast?latitude={latS}&longitude={lonS}" +
                "&current=temperature_2m,relative_humidity_2m,apparent_temperature,is_day,weather_code,surface_pressure,wind_speed_10m" +
                "&hourly=temperature_2m,weather_code,precipitation_probability,is_day" +
                "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,sunrise,sunset" +
                "&wind_speed_unit=ms&timezone=auto&forecast_days=6";

            using var res = await Http.GetAsync(url, ct).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();

            string json = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var cur = root.GetProperty("current");
            double tempC = cur.GetProperty("temperature_2m").GetDouble();
            double feelsC = cur.GetProperty("apparent_temperature").GetDouble();
            int humidity = cur.TryGetProperty("relative_humidity_2m", out var humEl) ? (int)Math.Round(humEl.GetDouble()) : 0;
            bool isDay = !cur.TryGetProperty("is_day", out var dayEl) || dayEl.GetInt32() == 1;
            int weatherCode = cur.TryGetProperty("weather_code", out var wcEl) ? wcEl.GetInt32() : 0;
            double windMs = cur.TryGetProperty("wind_speed_10m", out var wsEl) ? wsEl.GetDouble() : 0.0;
            double pressureHpa = cur.TryGetProperty("surface_pressure", out var prEl) ? prEl.GetDouble() : 1013.25;
            double pressureMmHg = pressureHpa * 0.750062;

            DateTime currentLocalTime = DateTime.Now;
            if (cur.TryGetProperty("time", out var curTimeEl) &&
                DateTime.TryParse(curTimeEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedCur))
            {
                currentLocalTime = parsedCur;
            }

            // Hourly forecast (next 24 hours starting from current hour)
            var hourlyList = new List<HourlyWeatherPoint>();
            if (root.TryGetProperty("hourly", out var hourlyEl))
            {
                var times = hourlyEl.GetProperty("time");
                var temps = hourlyEl.GetProperty("temperature_2m");
                var codes = hourlyEl.GetProperty("weather_code");
                var precips = hourlyEl.TryGetProperty("precipitation_probability", out var pEl) ? pEl : default;
                var isDays = hourlyEl.TryGetProperty("is_day", out var dEl) ? dEl : default;

                int count = times.GetArrayLength();
                DateTime floorHour = new DateTime(currentLocalTime.Year, currentLocalTime.Month, currentLocalTime.Day, currentLocalTime.Hour, 0, 0);
                for (int i = 0; i < count && hourlyList.Count < 24; i++)
                {
                    if (!DateTime.TryParse(times[i].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var ht))
                        continue;
                    if (ht < floorHour) continue;

                    double hTemp = temps[i].GetDouble();
                    int hCode = codes[i].GetInt32();
                    int hPrecip = precips.ValueKind == JsonValueKind.Array && i < precips.GetArrayLength() && precips[i].ValueKind == JsonValueKind.Number
                        ? (int)Math.Round(precips[i].GetDouble())
                        : 0;
                    bool hDay = isDays.ValueKind != JsonValueKind.Array || i >= isDays.GetArrayLength() || isDays[i].GetInt32() == 1;
                    hourlyList.Add(new HourlyWeatherPoint(ht, hTemp, hCode, hPrecip, hDay));
                }
            }

            // Daily forecast (5 days)
            var dailyList = new List<DailyWeatherPoint>();
            string todaySunrise = "—";
            string todaySunset = "—";
            if (root.TryGetProperty("daily", out var dailyEl))
            {
                var dTimes = dailyEl.GetProperty("time");
                var dCodes = dailyEl.GetProperty("weather_code");
                var dMax = dailyEl.GetProperty("temperature_2m_max");
                var dMin = dailyEl.GetProperty("temperature_2m_min");
                var dPrec = dailyEl.TryGetProperty("precipitation_probability_max", out var dpEl) ? dpEl : default;
                var dRise = dailyEl.TryGetProperty("sunrise", out var srEl) ? srEl : default;
                var dSet = dailyEl.TryGetProperty("sunset", out var ssEl) ? ssEl : default;

                int count = dTimes.GetArrayLength();
                for (int i = 0; i < count; i++)
                {
                    if (!DateTime.TryParse(dTimes[i].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                        continue;

                    string rise = ExtractTimeHHmm(dRise, i);
                    string set = ExtractTimeHHmm(dSet, i);
                    if (i == 0)
                    {
                        todaySunrise = rise;
                        todaySunset = set;
                    }

                    if (dailyList.Count >= 5) continue;

                    int dCode = dCodes[i].GetInt32();
                    double maxC = dMax[i].GetDouble();
                    double minC = dMin[i].GetDouble();
                    int precip = dPrec.ValueKind == JsonValueKind.Array && i < dPrec.GetArrayLength() && dPrec[i].ValueKind == JsonValueKind.Number
                        ? (int)Math.Round(dPrec[i].GetDouble())
                        : 0;
                    dailyList.Add(new DailyWeatherPoint(dt, dCode, maxC, minC, precip, rise, set));
                }
            }

            return new WeatherSnapshot(
                LocationName: string.IsNullOrWhiteSpace(locationLabel) ? "Погода" : locationLabel,
                TempC: tempC,
                FeelsLikeC: feelsC,
                WeatherCode: weatherCode,
                IsDay: isDay,
                Humidity: humidity,
                WindSpeedMs: windMs,
                PressureMmHg: pressureMmHg,
                Sunrise: todaySunrise,
                Sunset: todaySunset,
                Hourly: hourlyList,
                Daily: dailyList,
                UpdatedLocal: DateTime.Now);
        }

        private static string ExtractTimeHHmm(JsonElement arr, int index)
        {
            if (arr.ValueKind != JsonValueKind.Array || index >= arr.GetArrayLength()) return "—";
            string? s = arr[index].GetString();
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                return dt.ToString("HH:mm");
            return "—";
        }

        public static (string Description, string Icon, Color AccentColor) DescribeWmoCode(int code, bool isDay)
        {
            return code switch
            {
                0 => isDay ? ("Ясно", "☀", Color.FromRgb(255, 196, 61)) : ("Ясно", "☾", Color.FromRgb(160, 178, 255)),
                1 => isDay ? ("Малооблачно", "☀", Color.FromRgb(255, 204, 92)) : ("Малооблачно", "☾", Color.FromRgb(160, 178, 255)),
                2 => ("Переменная облачность", "⛅", Color.FromRgb(180, 200, 232)),
                3 => ("Пасмурно", "☁", Color.FromRgb(154, 164, 186)),
                45 or 48 => ("Туман", "☁", Color.FromRgb(154, 164, 186)),
                51 or 53 or 55 or 56 or 57 => ("Морось", "🌧", Color.FromRgb(90, 200, 250)),
                61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => ("Дождь", "🌧", Color.FromRgb(82, 172, 255)),
                71 or 73 or 75 or 77 or 85 or 86 => ("Снег", "❄", Color.FromRgb(196, 226, 255)),
                95 or 96 or 99 => ("Гроза", "⚡", Color.FromRgb(255, 159, 10)),
                _ => ("Облачно", "☁", Color.FromRgb(176, 184, 206))
            };
        }

        public static string FormatTemp(double tempC, string unit)
        {
            if (string.Equals(unit, "F", StringComparison.OrdinalIgnoreCase))
            {
                double f = tempC * 9.0 / 5.0 + 32.0;
                return $"{Math.Round(f):0}°F";
            }
            int rounded = (int)Math.Round(tempC);
            return rounded > 0 ? $"+{rounded}°" : $"{rounded}°";
        }

        public static string FormatWind(double windMs, string unit)
        {
            if (string.Equals(unit, "kmh", StringComparison.OrdinalIgnoreCase))
            {
                return $"{Math.Round(windMs * 3.6):0} км/ч";
            }
            return $"{windMs:0.#} м/с";
        }
    }
}
