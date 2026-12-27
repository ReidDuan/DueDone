// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 「计划」页面控制器：展示本月剩余可安排日期（数量/每日事项摘要/已安排/未安排状态），
// 点击某日通过 AppServices.RequestedDate 跳到今日页对应日期；OnAppearing 刷新。
// 维护要点：范围完全由 PlanService.HorizonEnd 决定，不要再按整月天数生成网格。
// ============================================================================
using Rixu.Core;
using Rixu.Services;
using System.Text;

namespace Rixu.Pages;

public partial class PlanPage : ContentPage
{
    private string? _lastRenderSignature;

    public PlanPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        AppServices.Initialize();
        AppServices.ProcessDueReviewsSafely();
        Refresh();
    }

    private void Refresh()
    {
        var planner = AppServices.Planner;
        var today = planner.Today;
        var horizon = planner.Data.Settings.PlanningHorizonDays;
        var signature = new StringBuilder(horizon * 20);
        signature.Append(today.DayNumber).Append('|').Append(horizon).Append('|');
        for (var offset = 0; offset < horizon; offset++)
        {
            var date = today.AddDays(offset);
            var items = planner.GetItemsForDisplay(date);
            signature.Append(date.DayNumber).Append(':')
                .Append(planner.IsFinalized(date) ? '1' : '0').Append(':')
                .Append(items.Count).Append(':')
                .Append(items.Count(item => item.HasTime)).Append(':')
                .Append(items.Count(item => item.IsCompleted)).Append(';');
        }
        var renderSignature = signature.ToString();
        if (string.Equals(renderSignature, _lastRenderSignature, StringComparison.Ordinal))
        {
            return;
        }
        _lastRenderSignature = renderSignature;
        HorizonBadgeLabel.Text = $"共 {horizon} 天";
        PlanSubtitleLabel.Text = $"本月剩余可安排 {horizon} 天（含今天），计划只显示本月剩余日期。";

        var planned = 0;
        DaysList.Children.Clear();
        for (var offset = 0; offset < horizon; offset++)
        {
            var date = today.AddDays(offset);
            var items = planner.GetItemsForDisplay(date);
            var hasItems = items.Count > 0;
            if (hasItems)
            {
                planned++;
            }

            DaysList.Children.Add(BuildDayRow(date, today, items, planner.IsFinalized(date)));
        }

        PlannedDaysLabel.Text = $"已安排 {planned} 天";
        UnplannedDaysLabel.Text = $"待安排 {horizon - planned} 天";
    }

    private View BuildDayRow(DateOnly date, DateOnly today, IReadOnlyList<PlanItem> items, bool finalized)
    {
        var hasItems = items.Count > 0;
        var isToday = date == today;

        var dayNumber = new Label
        {
            Text = date.Day.ToString(),
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            TextColor = isToday ? Palette.White : Palette.AccentDark,
            HorizontalTextAlignment = TextAlignment.Center
        };
        var weekday = new Label
        {
            Text = UiKit.WeekdayZh(date.DayOfWeek),
            FontSize = 10,
            FontAttributes = FontAttributes.Bold,
            TextColor = isToday ? Palette.White : Palette.AccentDark,
            HorizontalTextAlignment = TextAlignment.Center
        };
        var dateTile = new VerticalStackLayout
        {
            WidthRequest = 54,
            HeightRequest = 54,
            Spacing = 0,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Start,
            BackgroundColor = isToday ? Palette.Accent : Palette.AccentSoft,
            Children = { dayNumber, weekday }
        };
        var tileBorder = new Border
        {
            Content = dateTile,
            WidthRequest = 54,
            HeightRequest = 54,
            Padding = 0,
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
            BackgroundColor = isToday ? Palette.Accent : Palette.AccentSoft,
            VerticalOptions = LayoutOptions.Center
        };

        var relative = UiKit.RelativeDayName(date, today);
        var heading = relative is "今天" or "明天" or "后天"
            ? $"{relative} · {date.Month}月{date.Day}日 {UiKit.WeekdayZh(date.DayOfWeek)}"
            : $"{date.Month}月{date.Day}日 {UiKit.WeekdayZh(date.DayOfWeek)}";

        var title = UiKit.Text(heading, 16, Palette.Ink, true);
        string subtitleText;
        Color subtitleColor;
        if (!hasItems)
        {
            subtitleText = "还没有安排 · 点一下开始计划";
            subtitleColor = Palette.WarmText;
        }
        else
        {
            var timed = items.Count(item => item.HasTime);
            var completed = items.Count(item => item.IsCompleted);
            subtitleText = $"{items.Count} 项安排 · {timed} 项有时间要求 · 已完成 {completed} 项";
            subtitleColor = Palette.Muted;
        }

        var subtitle = UiKit.Text(subtitleText, 12, subtitleColor);
        var center = new VerticalStackLayout
        {
            Spacing = 4,
            VerticalOptions = LayoutOptions.Center,
            Children = { title, subtitle }
        };

        var statusText = finalized ? "已结算" : hasItems ? $"{items.Count} 项" : "未安排";
        var statusBackground = finalized ? Palette.AccentSoft : hasItems ? Palette.AccentSoft : Palette.WarmSoft;
        var statusForeground = finalized ? Palette.AccentDark : hasItems ? Palette.AccentDark : Palette.WarmText;
        var status = new Button
        {
            Text = statusText,
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            TextColor = statusForeground,
            BackgroundColor = statusBackground,
            BorderWidth = 0,
            CornerRadius = 16,
            Padding = new Thickness(11, 6),
            MinimumHeightRequest = 48,
            MinimumWidthRequest = 48,
            VerticalOptions = LayoutOptions.Center,
            AutomationId = $"plan_open_{date:yyyyMMdd}"
        };
        SemanticProperties.SetDescription(
            status,
            $"打开 {date.Month}月{date.Day}日 的安排，{(hasItems ? $"{items.Count} 项安排" : "还没有安排")}");
        status.Clicked += async (_, _) => await OpenDateAsync(date);

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 12
        };
        grid.Add(tileBorder, 0, 0);
        grid.Add(center, 1, 0);
        grid.Add(status, 2, 0);

        var row = UiKit.Card(grid, new Thickness(12, 10), Palette.Surface, isToday ? Palette.Accent : Palette.Border, 18);
        row.AutomationId = $"plan_day_{date:yyyyMMdd}";
        SemanticProperties.SetDescription(
            row,
            $"{date.Month}月{date.Day}日，{UiKit.WeekdayZh(date.DayOfWeek)}，{(hasItems ? $"{items.Count} 项安排" : "还没有安排")}，点击进入当日安排");

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await OpenDateAsync(date);
        row.GestureRecognizers.Add(tap);
        return row;
    }

    private static async Task OpenDateAsync(DateOnly date)
    {
        AppServices.RequestedDate = date;
        await Shell.Current.GoToAsync("//today");
    }
}
