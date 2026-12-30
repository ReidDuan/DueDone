// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 「计划」页面控制器：顶部“全部 / 日常任务 / 未来任务”三个切换视图。
// 全部：未来计划优先显示在最上面，日常计划显示在下面；日常任务只显示普通日程；
// 未来任务只按日期列出今天及以后的未来事件（含重复次数），与普通日程分开显示。
// 维护要点：日常任务范围由 PlanService.HorizonEnd 决定；未来事件用 GetFutureReminderOccurrencesFrom 展开。
// ============================================================================
using Rixu.Core;
using Rixu.Services;
using System.Text;

namespace Rixu.Pages;

public partial class PlanPage : ContentPage
{
    private string? _lastRenderSignature;
    private PlanViewMode _viewMode = PlanViewMode.All;

    /// <summary>计划页三种视图：全部（未来在上、日常在下）、仅日常任务、仅未来任务。</summary>
    private enum PlanViewMode
    {
        All,
        Daily,
        Future
    }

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

    /// <summary>
    /// 刷新当前视图：用签名缓存避免数据未变时重建卡片；根据视图模式切换顶部徽章、
    /// 副标题与两个列表的可见性，并保证“全部”时未来计划节点排在日常计划之前。
    /// </summary>
    private void Refresh()
    {
        var planner = AppServices.Planner;
        var today = planner.Today;
        var horizon = planner.Data.Settings.PlanningHorizonDays;
        var horizonEnd = planner.HorizonEnd;
        var allOccurrences = planner.GetFutureReminderOccurrencesFrom(today);
        var occurrencesByDate = allOccurrences
            .GroupBy(occurrence => DateOnly.FromDateTime(occurrence.At))
            .ToDictionary(group => group.Key, group => (IReadOnlyList<FutureReminderOccurrence>)group.ToList());

        var signature = new StringBuilder(horizon * 24 + allOccurrences.Count * 24);
        signature.Append(_viewMode switch { PlanViewMode.All => 'A', PlanViewMode.Daily => 'D', _ => 'F' }).Append('|')
            .Append(today.DayNumber).Append('|').Append(horizon).Append('|');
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

        foreach (var occurrence in allOccurrences)
        {
            signature.Append('F').Append(occurrence.ReminderId).Append(':')
                .Append(occurrence.At.Ticks).Append(':')
                .Append(occurrence.Title).Append(':')
                .Append(occurrence.Index).Append(':')
                .Append(occurrence.RepeatCount).Append(';');
        }

        var renderSignature = signature.ToString();
        if (string.Equals(renderSignature, _lastRenderSignature, StringComparison.Ordinal))
        {
            return;
        }

        _lastRenderSignature = renderSignature;
        UpdateTabButtonStyles();

        var showFuture = _viewMode is PlanViewMode.All or PlanViewMode.Future;
        var showDaily = _viewMode is PlanViewMode.All or PlanViewMode.Daily;
        FutureTasksSection.IsVisible = showFuture;
        DailySectionLabel.IsVisible = showDaily;
        DailySummaryBorder.IsVisible = showDaily;
        PlanHintLabel.IsVisible = showDaily;
        DaysList.IsVisible = showDaily;

        if (_viewMode == PlanViewMode.Future)
        {
            HorizonBadgeLabel.Text = $"共 {allOccurrences.Count} 条";
            PlanSubtitleLabel.Text = $"今天及以后的未来事件，共 {allOccurrences.Count} 次提醒。";
        }
        else if (_viewMode == PlanViewMode.All)
        {
            HorizonBadgeLabel.Text = $"共 {horizon} 天";
            PlanSubtitleLabel.Text = $"可安排 {horizon} 天（含今天）：今天起至 {horizonEnd:yyyy年M月d日}；未来计划优先显示在最上面，下面是日常计划。";
        }
        else
        {
            HorizonBadgeLabel.Text = $"共 {horizon} 天";
            PlanSubtitleLabel.Text = $"可安排 {horizon} 天（含今天）：今天起至 {horizonEnd:yyyy年M月d日}，包含本月剩余和全部下月日期。";
        }
        PlanHintLabel.Text = "点选某一天，即可进入当日安排。";
        FutureTasksCountLabel.Text = $"{allOccurrences.Count} 次提醒";

        DaysList.Children.Clear();
        if (showDaily)
        {
            var planned = 0;
            for (var offset = 0; offset < horizon; offset++)
            {
                var date = today.AddDays(offset);
                var items = planner.GetItemsForDisplay(date);
                if (items.Count > 0)
                {
                    planned++;
                }

                DaysList.Children.Add(BuildDayRow(date, today, items, planner.IsFinalized(date)));
            }

            PlannedDaysLabel.Text = $"已安排 {planned} 天";
            UnplannedDaysLabel.Text = $"待安排 {horizon - planned} 天";
        }

        FutureTasksList.Children.Clear();
        if (showFuture)
        {
            var futureDates = occurrencesByDate.Keys.OrderBy(date => date).ToList();
            FutureTasksEmptyLabel.IsVisible = futureDates.Count == 0;
            foreach (var date in futureDates)
            {
                FutureTasksList.Children.Add(BuildFutureTaskRow(date, occurrencesByDate[date]));
            }
        }
    }

    /// <summary>按当前视图给三个切换按钮设置选中/未选中配色。</summary>
    private void UpdateTabButtonStyles()
    {
        Apply(all: _viewMode == PlanViewMode.All, button: AllTasksButton);
        Apply(all: _viewMode == PlanViewMode.Daily, button: DailyTasksButton);
        Apply(all: _viewMode == PlanViewMode.Future, button: FutureTasksButton);

        static void Apply(bool all, Button button)
        {
            button.BackgroundColor = all ? Palette.Accent : Palette.Surface;
            button.TextColor = all ? Colors.White : Palette.Ink;
            button.BorderColor = all ? Palette.Accent : Palette.Border;
        }
    }

    /// <summary>
    /// 构建日常计划中的一天：日期、相对日名、事项统计与结算状态，点击跳到今日页对应日期。
    /// 只处理普通日程（PlanItem），未来事件不会混排进这一天。
    /// </summary>
    private View BuildDayRow(
        DateOnly date,
        DateOnly today,
        IReadOnlyList<PlanItem> items,
        bool finalized)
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
        var statusBackground = finalized || hasItems ? Palette.AccentSoft : Palette.WarmSoft;
        var statusForeground = finalized || hasItems ? Palette.AccentDark : Palette.WarmText;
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

    /// <summary>
    /// 构建未来计划中的一天：按时间列出当天所有未来事件 occurrence（含重复次数），
    /// 数据来源于 GetFutureReminderOccurrencesFrom 的展开结果。
    /// </summary>
    private View BuildFutureTaskRow(DateOnly date, IReadOnlyList<FutureReminderOccurrence> occurrences)
    {
        var header = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };
        header.Add(
            UiKit.Text($"{date.Year}年{date.Month}月{date.Day}日 {UiKit.WeekdayZh(date.DayOfWeek)}", 16, Palette.Ink, true),
            0,
            0);
        header.Add(UiKit.Pill("未来任务", Palette.WarmSoft, Palette.WarmText, 11), 1, 0);

        var content = new VerticalStackLayout { Spacing = 6, Children = { header } };
        foreach (var occurrence in occurrences)
        {
            var repeat = occurrence.RepeatCount > 1
                ? $" · 第 {occurrence.Index + 1}/{occurrence.RepeatCount} 次"
                : string.Empty;
            content.Children.Add(UiKit.Text($"{occurrence.At:HH:mm} {occurrence.Title}{repeat}", 14, Palette.WarmText, true));
        }

        var card = UiKit.Card(content, new Thickness(14, 12), Palette.Surface, Palette.Border, 18);
        card.AutomationId = $"plan_future_event_{date:yyyyMMdd}";
        SemanticProperties.SetDescription(
            card,
            $"{date.Year}年{date.Month}月{date.Day}日，未来任务 {string.Join("、", occurrences.Select(occurrence => $"{occurrence.At:HH:mm} {occurrence.Title}"))}");
        return card;
    }

    private void OnAllTasksClicked(object? sender, EventArgs e) => SetViewMode(PlanViewMode.All);
    private void OnDailyTasksClicked(object? sender, EventArgs e) => SetViewMode(PlanViewMode.Daily);
    private void OnFutureTasksClicked(object? sender, EventArgs e) => SetViewMode(PlanViewMode.Future);

    /// <summary>切换计划页视图；视图变化时清空签名缓存以强制重绘。</summary>
    private void SetViewMode(PlanViewMode mode)
    {
        if (_viewMode == mode)
        {
            return;
        }

        _viewMode = mode;
        _lastRenderSignature = null;
        Refresh();
    }

    private static async Task OpenDateAsync(DateOnly date)
    {
        AppServices.RequestedDate = date;
        await Shell.Current.GoToAsync("//today");
    }
}
