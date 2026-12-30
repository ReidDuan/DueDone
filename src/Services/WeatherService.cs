// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 今日页天气服务：通过 HTTPS 请求 wttr.in 获取当前天气与网络定位坐标，再用 Open-Meteo
// 获取最多 16 天逐日预报（不申请定位权限）；把天气代码映射为中文天气词，最近一次成功结果
// 缓存到 Preferences（30 分钟内直接复用）。wttr.in 的 3 天预报作为 Open-Meteo 失败时的兜底。
// 失败/离线时保留旧缓存并吞掉异常，天气只是辅助信息，不影响日程、记录与提醒。
// 维护要点：只发送天气请求，不上传任何日程/设置；修改缓存时长或接口字段需同步更新解析。
// ============================================================================
using System.Globalization;
using System.Text.Json;
using Microsoft.Maui.Storage;

namespace Rixu.Services;

/// <summary>
/// 一次成功天气结果的内存/缓存模型：当前天气 + 以 yyyy-MM-dd 为键的逐日预报。
/// </summary>
public sealed class WeatherSnapshot
{
    public string Condition { get; set; } = string.Empty;
    public string Temperature { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; }
    public Dictionary<string, WeatherDay> Forecast { get; set; } = new(StringComparer.Ordinal);

   public string DisplayText => string.IsNullOrWhiteSpace(Temperature)
        ? Condition
        : $"{Condition} {Temperature}";

    /// <summary>
    /// 取指定日期的天气：今天直接返回当前天气；未来日期只在预报覆盖范围内有值，
    /// 超出范围（或旧缓存中没有该日预报）返回 null，由页面隐藏天气标签。
    /// </summary>
    public WeatherDay? GetForDate(DateOnly date, DateOnly today)
    {
        if (date == today)
        {
            return new WeatherDay { Condition = Condition, Temperature = Temperature };
        }

        var key = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return Forecast is not null && Forecast.TryGetValue(key, out var day) ? day : null;
    }
}

/// <summary>某一天的天气：中文天气词 + 温度（今天为单值，预报为“最高°/最低°”）。</summary>
public sealed class WeatherDay
{
    public string Condition { get; set; } = string.Empty;
    public string Temperature { get; set; } = string.Empty;

    public string DisplayText => string.IsNullOrWhiteSpace(Temperature)
        ? Condition
        : $"{Condition} {Temperature}";
}

/// <summary>
/// 天气读写入口：Preferences 缓存、30 分钟 TTL、3 分钟失败重试间隔，
/// 并发刷新共享同一个 Task，避免页面定时器重复发起请求。
/// </summary>
public static class WeatherService
{
    private const string CacheKey = "rixu.weather.cache.v3";
    private const string WeatherUrl = "https://wttr.in/?format=j1";
    private const string ForecastUrl = "https://api.open-meteo.com/v1/forecast";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(3);
    private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };

    private static bool _initialized;
    private static Task<WeatherSnapshot?>? _refreshTask;
    private static DateTimeOffset _lastAttemptUtc = DateTimeOffset.MinValue;

    public static WeatherSnapshot? Current { get; private set; }

    /// <summary>首次初始化时从 Preferences 恢复上次成功结果；缓存损坏时忽略并重新请求。</summary>
    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        try
        {
            var raw = Preferences.Default.Get(CacheKey, string.Empty);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var cached = JsonSerializer.Deserialize<WeatherSnapshot>(raw);
                if (cached is not null && !string.IsNullOrWhiteSpace(cached.Condition))
                {
                    Current = cached;
                }
            }
        }
        catch
        {
            Current = null;
        }
    }

    /// <summary>
    /// Returns the cached weather while it is fresh; otherwise starts (or joins) one background
    /// refresh. Returns the last known snapshot if the request fails, or null when none exists.
    /// </summary>
    public static Task<WeatherSnapshot?> EnsureFreshAsync()
    {
        Initialize();
        var now = DateTimeOffset.UtcNow;
        if (Current is not null && now - Current.UpdatedAt < CacheDuration)
        {
            return Task.FromResult<WeatherSnapshot?>(Current);
        }

        if (_refreshTask is not null && !_refreshTask.IsCompleted)
        {
            return _refreshTask;
        }

        if (now - _lastAttemptUtc < RetryInterval)
        {
            return Task.FromResult(Current);
        }

        _lastAttemptUtc = now;
        _refreshTask = FetchAsync();
        return _refreshTask;
    }

    /// <summary>
    /// 请求 wttr.in（当前天气+3 天兜底预报+网络定位坐标），再用坐标向 Open-Meteo
    /// 请求最多 16 天逐日预报；整个流程 10 秒超时，失败返回旧快照。
    /// </summary>
    private static async Task<WeatherSnapshot?> FetchAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Get, WeatherUrl);
            request.Headers.UserAgent.ParseAdd("DueDone/1.25");
            request.Headers.AcceptLanguage.ParseAdd("zh-CN");
            using var response = await Client.SendAsync(request, cts.Token);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(cts.Token);

            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("current_condition", out var conditions) ||
                conditions.ValueKind != JsonValueKind.Array || conditions.GetArrayLength() == 0)
            {
                return Current;
            }

            var current = conditions[0];
            var code = GetString(current, "weatherCode");
            var description = string.Empty;
            if (current.TryGetProperty("weatherDesc", out var descriptions) &&
                descriptions.ValueKind == JsonValueKind.Array && descriptions.GetArrayLength() > 0)
            {
                description = GetString(descriptions[0], "value") ?? string.Empty;
            }

            var temperature = FormatTemperature(GetString(current, "temp_C"));
            var snapshot = new WeatherSnapshot
            {
                Condition = MapCondition(code, description),
                Temperature = temperature,
                Location = ReadLocation(document.RootElement),
                UpdatedAt = DateTimeOffset.UtcNow
            };
            ReadForecast(document.RootElement, snapshot);
            if (ReadCoordinates(document.RootElement, out var latitude, out var longitude))
            {
                await ReadOpenMeteoForecastAsync(snapshot, latitude, longitude);
            }

            Current = snapshot;
            try
            {
                Preferences.Default.Set(CacheKey, JsonSerializer.Serialize(snapshot));
            }
            catch
            {
                // Weather cache is optional; failing to persist it must not break the page.
            }

            return snapshot;
        }
        catch
        {
            return Current;
        }
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>从 wttr.in 的 nearest_area 读取网络定位城市名，仅用于显示，缺失时返回空串。</summary>
    private static string ReadLocation(JsonElement root)
    {
        try
        {
            if (root.TryGetProperty("nearest_area", out var areas) &&
                areas.ValueKind == JsonValueKind.Array && areas.GetArrayLength() > 0)
            {
                var area = areas[0];
                if (area.TryGetProperty("areaName", out var names) &&
                    names.ValueKind == JsonValueKind.Array && names.GetArrayLength() > 0)
                {
                    return GetString(names[0], "value") ?? string.Empty;
                }
            }
        }
        catch
        {
            // Location display is optional.
        }

        return string.Empty;
    }

    /// <summary>读取 wttr.in 返回的网络定位经纬度；解析失败时返回 false，跳过 Open-Meteo 预报。</summary>
    private static bool ReadCoordinates(JsonElement root, out double latitude, out double longitude)
    {
        latitude = 0;
        longitude = 0;
        try
        {
            if (root.TryGetProperty("nearest_area", out var areas) &&
                areas.ValueKind == JsonValueKind.Array && areas.GetArrayLength() > 0)
            {
                var area = areas[0];
                return double.TryParse(GetString(area, "latitude"), NumberStyles.Float, CultureInfo.InvariantCulture, out latitude)
                       && double.TryParse(GetString(area, "longitude"), NumberStyles.Float, CultureInfo.InvariantCulture, out longitude);
            }
        }
        catch
        {
            // Coordinates are only needed for the extended forecast.
        }

        return false;
    }

    /// <summary>
    /// 读取 Open-Meteo 逐日预报（weather_code / 最高温 / 最低温），按接口返回的日期键写入
    /// snapshot.Forecast；非 2xx、字段缺失或 8 秒超时都直接返回，保留 wttr.in 的短预报。
    /// </summary>
    private static async Task ReadOpenMeteoForecastAsync(
        WeatherSnapshot snapshot,
        double latitude,
        double longitude)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var token = cts.Token;
            var url = string.Format(
                CultureInfo.InvariantCulture,
                "{0}?latitude={1:0.####}&longitude={2:0.####}&daily=weather_code,temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=16",
                ForecastUrl,
                latitude,
                longitude);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("DueDone/1.25");
            using var response = await Client.SendAsync(request, token);
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            var json = await response.Content.ReadAsStringAsync(token);
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("daily", out var daily) ||
                daily.ValueKind != JsonValueKind.Object ||
                !daily.TryGetProperty("time", out var times) ||
                times.ValueKind != JsonValueKind.Array ||
                !daily.TryGetProperty("weather_code", out var codes) ||
                codes.ValueKind != JsonValueKind.Array ||
                !daily.TryGetProperty("temperature_2m_max", out var maxTemps) ||
                maxTemps.ValueKind != JsonValueKind.Array ||
                !daily.TryGetProperty("temperature_2m_min", out var minTemps) ||
                minTemps.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            var count = Math.Min(times.GetArrayLength(), Math.Min(codes.GetArrayLength(), Math.Min(maxTemps.GetArrayLength(), minTemps.GetArrayLength())));
            for (var index = 0; index < count; index++)
            {
                var dateKey = times[index].ValueKind == JsonValueKind.String ? times[index].GetString() : null;
                if (string.IsNullOrWhiteSpace(dateKey) ||
                    codes[index].ValueKind != JsonValueKind.Number ||
                    maxTemps[index].ValueKind != JsonValueKind.Number ||
                    minTemps[index].ValueKind != JsonValueKind.Number)
                {
                    continue;
                }

                var max = FormatRounded(maxTemps[index].GetDouble());
                var min = FormatRounded(minTemps[index].GetDouble());
                snapshot.Forecast[dateKey] = new WeatherDay
                {
                    Condition = MapWmoCondition(codes[index].GetInt32()),
                    Temperature = $"{max}°/{min}°"
                };
            }
        }
        catch
        {
            // Keep the shorter wttr.in forecast when the extended forecast is unavailable.
        }
    }

    private static string FormatRounded(double value) =>
        Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    private static string MapWmoCondition(int code) => code switch
    {
        0 => "晴",
        1 => "晴间多云",
        2 => "多云",
        3 => "阴",
        45 or 48 => "雾",
        51 or 53 or 55 => "毛毛雨",
        56 or 57 => "冻毛毛雨",
        61 or 80 => "小雨",
        63 or 81 => "中雨",
        65 or 82 => "大雨",
        66 or 67 => "冻雨",
        71 or 85 => "小雪",
        73 => "中雪",
        75 or 86 => "大雪",
        77 => "雪粒",
        95 => "雷阵雨",
        96 or 99 => "雷雨冰雹",
        _ => "天气"
    };

    /// <summary>解析 wttr.in 的 3 天逐日预报作为兜底：优先取 12:00 的天气代码和最高温。</summary>
    private static void ReadForecast(JsonElement root, WeatherSnapshot snapshot)
    {
        try
        {
            if (!root.TryGetProperty("weather", out var days) || days.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var day in days.EnumerateArray())
            {
                var dateKey = GetString(day, "date");
                if (string.IsNullOrWhiteSpace(dateKey))
                {
                    continue;
                }

                string? code = null;
                string? description = null;
                string? noonTemp = null;
                if (day.TryGetProperty("hourly", out var hours) && hours.ValueKind == JsonValueKind.Array)
                {
                    JsonElement? selected = null;
                    foreach (var hour in hours.EnumerateArray())
                    {
                        if (string.Equals(GetString(hour, "time"), "1200", StringComparison.Ordinal))
                        {
                            selected = hour;
                            break;
                        }

                        selected ??= hour;
                    }

                    if (selected is JsonElement chosen)
                    {
                        code = GetString(chosen, "weatherCode");
                        noonTemp = GetString(chosen, "tempC");
                        if (chosen.TryGetProperty("weatherDesc", out var descriptions) &&
                            descriptions.ValueKind == JsonValueKind.Array && descriptions.GetArrayLength() > 0)
                        {
                            description = GetString(descriptions[0], "value");
                        }
                    }
                }

                var maxTemp = GetString(day, "maxtempC") ?? noonTemp;
                var condition = MapCondition(code, description ?? string.Empty);
                snapshot.Forecast[dateKey] = new WeatherDay
                {
                    Condition = condition,
                    Temperature = FormatTemperature(maxTemp)
                };
            }
        }
        catch
        {
            // Forecast is optional; keep the current-condition weather if parsing fails.
        }
    }

    private static string FormatTemperature(string? raw)
    {
        if (int.TryParse(raw, out var value))
        {
            return $"{value}°";
        }

        return string.IsNullOrWhiteSpace(raw) ? string.Empty : $"{raw.Trim()}°";
    }

    private static string MapCondition(string? code, string fallbackDescription)
    {
        return (code ?? string.Empty).Trim() switch
        {
            "113" => "晴",
            "116" => "多云",
            "119" or "122" => "阴",
            "143" or "248" or "260" => "雾",
            "149" => "霾",
            "176" or "263" or "266" or "293" or "296" => "小雨",
            "299" or "302" => "中雨",
            "305" or "308" or "359" => "大雨",
            "179" or "182" or "185" or "281" or "284" or "311" or "314" or "317" or "320" or "350" or "362" or "365" or "374" or "377" => "雨夹雪",
            "200" or "386" or "389" or "392" or "395" => "雷阵雨",
            "227" or "230" or "323" or "326" or "329" or "332" or "335" or "338" or "368" or "371" => "雪",
            _ => string.IsNullOrWhiteSpace(fallbackDescription) ? "天气" : fallbackDescription.Trim()
        };
    }
}
