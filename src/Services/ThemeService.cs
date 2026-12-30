// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 界面主题服务：ThemeColors 为暖阳/晴空/夜幕三套调色板；ApplyStartup 启动应用资源，ApplyLive 即时重映射
// Application 资源颜色/样式并重建 Shell，使所有页面刷新；ApplySystemBars 调整 Android 状态栏/导航栏图标对比度。
// 维护要点：新增颜色 token 需在三套主题都提供；不要绕过此服务直接改全局 ResourceDictionary。
// ============================================================================
using Rixu.Core;

namespace Rixu.Services;

/// <summary>
/// Applies the persisted global UI style (暖阳 / 晴空 / 夜幕) by remapping the loaded colour
/// resources and style setters in place, then rebuilding the Shell so every page picks up the
/// new palette. Android system bar icon contrast follows the active style.
/// </summary>
public static class ThemeService
{
    private static string _currentStyle = UiStyleIds.Warm;

    private static readonly (string Key, string Warm, string Cool, string Night)[] ThemeColors =
    {
        ("Bg", "#FAF7F2", "#F2F7FB", "#0E1418"),
        ("Surface", "#FFFFFF", "#FFFFFF", "#182126"),
        ("Ink", "#202622", "#172832", "#E8F0F2"),
        ("Muted", "#59645D", "#506471", "#AFBDC4"),
        ("Subtle", "#667169", "#617582", "#8D9DA8"),
        ("Accent", "#1F5E54", "#25628B", "#236F65"),
        ("AccentDark", "#16443D", "#173E59", "#93D9C8"),
        ("AccentSoft", "#DDEBE4", "#DCEAF6", "#1C3834"),
        ("Warm", "#E8834A", "#D27B3F", "#F0A16B"),
        ("WarmSoft", "#FCECDD", "#FFF1E4", "#3A2B20"),
        ("WarmText", "#88421D", "#8A491D", "#F3B78F"),
        ("Danger", "#92372F", "#963A33", "#FF9F94"),
        ("DangerSoft", "#F9E3E0", "#FBE6E3", "#3D2527"),
        ("Border", "#E8E2D8", "#D9E3EC", "#2E3C45"),
        ("Divider", "#EFEAE2", "#E8EFF5", "#25333B"),
        ("Completed", "#657068", "#647683", "#95A5AE"),
        ("White", "#FFFFFF", "#FFFFFF", "#FFFFFF"),
        ("NeutralPill", "#F0EDE7", "#E8EEF3", "#223039"),
        ("CompletedSurface", "#FBFDFB", "#F5F9FC", "#141E1B")
    };

    public static bool IsNightStyle => _currentStyle == UiStyleIds.Night;

    public static void ApplyStartup(Application app, string? style)
    {
        ApplyResources(app, style, rebuildShell: false);
    }

    /// <summary>Replaces the palette in place and rebuilds the Shell so every page uses it live.</summary>
    public static void ApplyLive(string? style)
    {
        if (Application.Current is not Application app)
        {
            return;
        }

        ApplyResources(app, style, rebuildShell: true);
    }

    private static string HexFor((string Key, string Warm, string Cool, string Night) entry, string style) => style switch
    {
        UiStyleIds.Cool => entry.Cool,
        UiStyleIds.Night => entry.Night,
        _ => entry.Warm
    };

    private static void ApplyResources(Application app, string? style, bool rebuildShell)
    {
        var normalized = UiStyleIds.Normalize(style);
        var oldColors = ThemeColors.ToDictionary(entry => entry.Key, entry => Color.FromArgb(HexFor(entry, _currentStyle)));
        var newColors = ThemeColors.ToDictionary(entry => entry.Key, entry => Color.FromArgb(HexFor(entry, normalized)));

        Palette.Apply(normalized);

        foreach (var dictionary in app.Resources.MergedDictionaries)
        {
            foreach (var key in dictionary.Keys.ToList())
            {
                var value = dictionary[key];
                if (value is Color color)
                {
                    // Dictionary entries have their colour key available: map by key so the two
                    // white-ish keys (Surface and White) are never confused with each other.
                    if (newColors.TryGetValue(key, out var newColor))
                    {
                        dictionary[key] = newColor;
                    }
                    else
                    {
                        var match = oldColors.FirstOrDefault(pair => color.ToArgbHex() == pair.Value.ToArgbHex());
                        if (match.Key is not null && newColors.TryGetValue(match.Key, out newColor))
                        {
                            dictionary[key] = newColor;
                        }
                    }
                }
                else if (value is SolidColorBrush brush)
                {
                    var brushColorKey = key.EndsWith("Brush", StringComparison.Ordinal) ? key[..^"Brush".Length] : key;
                    if (newColors.TryGetValue(brushColorKey, out var newColor))
                    {
                        brush.Color = newColor;
                    }
                    else
                    {
                        var match = oldColors.FirstOrDefault(pair => brush.Color.ToArgbHex() == pair.Value.ToArgbHex());
                        if (match.Key is not null && newColors.TryGetValue(match.Key, out newColor))
                        {
                            brush.Color = newColor;
                        }
                    }
                }
                else if (value is Style styleValue)
                {
                    foreach (var setter in styleValue.Setters)
                    {
                        if (setter.Value is Color setterColor)
                        {
                            var matches = oldColors
                                .Where(pair => setterColor.ToArgbHex() == pair.Value.ToArgbHex())
                                .Select(pair => pair.Key)
                                .ToList();
                            string? targetKey = matches.Count == 1 ? matches[0] : null;
                            if (matches.Count > 1)
                            {
                                // Surface and White are both #FFFFFF in the light themes. Style
                                // setters carry the property name, which disambiguates them.
                                var propertyName = setter.Property?.PropertyName ?? string.Empty;
                                var needsWhite = propertyName.Contains("Text", StringComparison.Ordinal)
                                                 || propertyName.Contains("Foreground", StringComparison.Ordinal)
                                                 || propertyName.Contains("Thumb", StringComparison.Ordinal);
                                targetKey = needsWhite ? "White" : "Surface";
                            }

                            if (targetKey is not null && newColors.TryGetValue(targetKey, out var newColor))
                            {
                                setter.Value = newColor;
                            }
                        }
                    }
                }
            }
        }

        _currentStyle = normalized;

        if (rebuildShell && app.Windows.Count > 0)
        {
            app.Windows[0].Page = new AppShell();
            ApplySystemBars();
        }
    }

    /// <summary>Keeps the Android status/navigation bar icons readable on light or dark themes.</summary>
    public static void ApplySystemBars()
    {
#if ANDROID
        try
        {
            var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
            var window = activity?.Window;
            if (window is null)
            {
                return;
            }

            var controller = AndroidX.Core.View.WindowCompat.GetInsetsController(window, window.DecorView);
            if (controller is not null)
            {
                var lightIcons = IsNightStyle;
                controller.AppearanceLightStatusBars = !lightIcons;
                controller.AppearanceLightNavigationBars = !lightIcons;
            }

        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Unable to update system bar appearance: {ex}");
        }
#endif
    }
}
