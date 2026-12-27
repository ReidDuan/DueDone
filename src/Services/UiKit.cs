// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// UI 设计常量与展示辅助：Palette 静态画刷/颜色缓存；UiKit 提供中文星期、相对日期（今天/明天等）、
// 时长格式、每日结算显示文案、事项时间窗口摘要等无副作用格式化。
// 维护要点：仅格式化/轻量 UI 工具，不放业务规则或直接持久化；调色板值应与 Styles/ThemeService 保持一致。
// ============================================================================
using Microsoft.Maui.Controls.Shapes;
using System.Globalization;
using Rixu.Core;

namespace Rixu.Services;

public static class Palette
{
    public static Color Bg { get; private set; } = Color.FromArgb("#FAF7F2");
    public static Color Surface { get; private set; } = Color.FromArgb("#FFFFFF");
    public static Color Ink { get; private set; } = Color.FromArgb("#202622");
    public static Color Muted { get; private set; } = Color.FromArgb("#59645D");
    public static Color Subtle { get; private set; } = Color.FromArgb("#667169");
    public static Color Accent { get; private set; } = Color.FromArgb("#1F5E54");
    public static Color AccentDark { get; private set; } = Color.FromArgb("#16443D");
    public static Color AccentSoft { get; private set; } = Color.FromArgb("#DDEBE4");
    public static Color Warm { get; private set; } = Color.FromArgb("#E8834A");
    public static Color WarmSoft { get; private set; } = Color.FromArgb("#FCECDD");
    public static Color WarmText { get; private set; } = Color.FromArgb("#88421D");
    public static Color Danger { get; private set; } = Color.FromArgb("#92372F");
    public static Color DangerSoft { get; private set; } = Color.FromArgb("#F9E3E0");
    public static Color Border { get; private set; } = Color.FromArgb("#E8E2D8");
    public static Color Completed { get; private set; } = Color.FromArgb("#657068");
    public static Color NeutralPill { get; private set; } = Color.FromArgb("#F0EDE7");
    public static Color CompletedSurface { get; private set; } = Color.FromArgb("#FBFDFB");
    public static readonly Color White = Colors.White;

    internal static void Apply(string? style)
    {
        if (UiStyleIds.Normalize(style) == UiStyleIds.Night)
        {
            Bg = Color.FromArgb("#0E1418");
            Surface = Color.FromArgb("#182126");
            Ink = Color.FromArgb("#E8F0F2");
            Muted = Color.FromArgb("#AFBDC4");
            Subtle = Color.FromArgb("#8D9DA8");
            Accent = Color.FromArgb("#236F65");
            AccentDark = Color.FromArgb("#93D9C8");
            AccentSoft = Color.FromArgb("#1C3834");
            Warm = Color.FromArgb("#F0A16B");
            WarmSoft = Color.FromArgb("#3A2B20");
            WarmText = Color.FromArgb("#F3B78F");
            Danger = Color.FromArgb("#FF9F94");
            DangerSoft = Color.FromArgb("#3D2527");
            Border = Color.FromArgb("#2E3C45");
            Completed = Color.FromArgb("#95A5AE");
            NeutralPill = Color.FromArgb("#223039");
            CompletedSurface = Color.FromArgb("#141E1B");
            return;
        }

        if (UiStyleIds.Normalize(style) == UiStyleIds.Cool)
        {
            Bg = Color.FromArgb("#F2F7FB");
            Surface = Color.FromArgb("#FFFFFF");
            Ink = Color.FromArgb("#172832");
            Muted = Color.FromArgb("#506471");
            Subtle = Color.FromArgb("#617582");
            Accent = Color.FromArgb("#25628B");
            AccentDark = Color.FromArgb("#173E59");
            AccentSoft = Color.FromArgb("#DCEAF6");
            Warm = Color.FromArgb("#D27B3F");
            WarmSoft = Color.FromArgb("#FFF1E4");
            WarmText = Color.FromArgb("#8A491D");
            Danger = Color.FromArgb("#963A33");
            DangerSoft = Color.FromArgb("#FBE6E3");
            Border = Color.FromArgb("#D9E3EC");
            Completed = Color.FromArgb("#647683");
            NeutralPill = Color.FromArgb("#E8EEF3");
            CompletedSurface = Color.FromArgb("#F5F9FC");
            return;
        }

        Bg = Color.FromArgb("#FAF7F2");
        Surface = Color.FromArgb("#FFFFFF");
        Ink = Color.FromArgb("#202622");
        Muted = Color.FromArgb("#59645D");
        Subtle = Color.FromArgb("#667169");
        Accent = Color.FromArgb("#1F5E54");
        AccentDark = Color.FromArgb("#16443D");
        AccentSoft = Color.FromArgb("#DDEBE4");
        Warm = Color.FromArgb("#E8834A");
        WarmSoft = Color.FromArgb("#FCECDD");
        WarmText = Color.FromArgb("#88421D");
        Danger = Color.FromArgb("#92372F");
        DangerSoft = Color.FromArgb("#F9E3E0");
        Border = Color.FromArgb("#E8E2D8");
        Completed = Color.FromArgb("#657068");
        NeutralPill = Color.FromArgb("#F0EDE7");
        CompletedSurface = Color.FromArgb("#FBFDFB");
    }
}

public static class UiKit
{
    public static Label Text(
        string text,
        double size = 14,
        Color? color = null,
        bool bold = false,
        TextAlignment horizontal = TextAlignment.Start)
    {
        return new Label
        {
            Text = text,
            FontSize = size,
            TextColor = color ?? Palette.Ink,
            FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
            HorizontalTextAlignment = horizontal,
            VerticalTextAlignment = TextAlignment.Center
        };
    }

    public static Border Card(
        View content,
        Thickness? padding = null,
        Color? background = null,
        Color? stroke = null,
        double radius = 20)
    {
        return new Border
        {
            Content = content,
            Padding = padding ?? new Thickness(16),
            BackgroundColor = background ?? Palette.Surface,
            Stroke = stroke ?? Palette.Border,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = radius }
        };
    }

    public static Border Pill(string text, Color background, Color foreground, double fontSize = 12)
    {
        return new Border
        {
            Content = new Label
            {
                Text = text,
                FontSize = fontSize,
                FontAttributes = FontAttributes.Bold,
                TextColor = foreground,
                VerticalTextAlignment = TextAlignment.Center,
                HorizontalTextAlignment = TextAlignment.Center
            },
            BackgroundColor = background,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(9, 4),
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Center
        };
    }

    public static Button Button(string text, string styleKey, EventHandler? clicked = null)
    {
        var button = new Button
        {
            Text = text,
            Style = (Style)Application.Current!.Resources[styleKey]
        };
        if (clicked is not null)
        {
            button.Clicked += clicked;
        }

        return button;
    }

    public static string WeekdayZh(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        _ => "周日"
    };

    public static string RelativeDayName(DateOnly date, DateOnly today)
    {
        var diff = date.DayNumber - today.DayNumber;
        return diff switch
        {
            0 => "今天",
            1 => "明天",
            2 => "后天",
            -1 => "昨天",
            _ => $"{diff} 天后"
        };
    }

    public static string FormatDuration(TimeOnly start, TimeOnly end)
    {
        var minutes = Math.Max(0, (int)(end - start).TotalMinutes);
        var hours = minutes / 60;
        var rest = minutes % 60;
        if (hours > 0 && rest > 0)
        {
            return $"{hours}小时{rest}分钟";
        }

        if (hours > 0)
        {
            return $"{hours}小时";
        }

        return $"{rest}分钟";
    }

    public static TimeOnly ParseClockOr(string? value, TimeOnly fallback)
    {
        return TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : fallback;
    }

    /// <summary>00:00 is treated as the end of the day (next midnight).</summary>
    public static string SettlementDisplay(string? value)
    {
        var time = ParseClockOr(value, new TimeOnly(0, 0));
        return time == TimeOnly.MinValue ? "次日 00:00（当天结束）" : $"当天 {time:HH:mm}";
    }

    public static string TaskWindowDisplay(PlanItem item)
    {
        if (item.Start is TimeOnly start)
        {
            return $"{start:HH:mm} 开始";
        }

        return "随时开始";
    }
}
