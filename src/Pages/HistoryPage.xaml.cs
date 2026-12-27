// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 「记录」页面控制器：展示 PlanService.GetRecentReviews() 返回的最近30天结算记录（完成/未完成/触发方式等），
// 空记录有提示；只读展示，不修改已结算历史。
// 维护要点：历史数据保留/清理规则在 Core，页面不得直接改 Reviews。
// ============================================================================
using Rixu.Core;
using Rixu.Services;
using System.Text;

namespace Rixu.Pages;

public partial class HistoryPage : ContentPage
{
    private string? _lastRenderSignature;

    public HistoryPage()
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
        var reviews = planner.GetRecentReviews();
        var signature = new StringBuilder(reviews.Count * 64);
        signature.Append(planner.Data.Settings.HistoryRetentionDays).Append('|').Append(planner.Today.DayNumber).Append('|');
        foreach (var review in reviews)
        {
            signature.Append(review.Date).Append(':').Append(review.CompletedCount).Append(':')
                .Append(review.TotalCount).Append(':').Append(review.UnfinishedCount).Append(':')
                .Append(review.Trigger).Append(':').Append(review.FinalizedAt.ToUnixTimeMilliseconds()).Append('[');
            foreach (var item in review.UnfinishedItems)
            {
                signature.Append(item.Title).Append('~').Append(item.Start?.Ticks ?? -1).Append('~');
                foreach (var endTime in item.Deadlines)
                {
                    signature.Append(endTime.Ticks).Append(',');
                }
                signature.Append(';');
            }
            signature.Append(']');
        }
        var renderSignature = signature.ToString();
        if (string.Equals(renderSignature, _lastRenderSignature, StringComparison.Ordinal))
        {
            return;
        }
        _lastRenderSignature = renderSignature;
        var daysWithUnfinished = reviews.Count(review => review.UnfinishedCount > 0);
        var totalUnfinished = reviews.Sum(review => review.UnfinishedCount);

        HistorySummaryBorder.IsVisible = reviews.Count > 0;
        SavedDaysLabel.Text = $"已保存 {reviews.Count} 天";
        UnfinishedDaysLabel.Text = $"有未完成 {daysWithUnfinished} 天";
        UnfinishedTotalLabel.Text = $"共 {totalUnfinished} 项未完成";
        EmptyHistoryBorder.IsVisible = reviews.Count == 0;
        HistoryList.Children.Clear();

        foreach (var review in reviews)
        {
            HistoryList.Children.Add(BuildReviewCard(review, planner));
        }

        RetentionNoteLabel.Text = $"记录仅保存在本机 · 最多保留最近 {planner.Data.Settings.HistoryRetentionDays} 天，过期自动清理";
    }

    private static View BuildReviewCard(DayReview review, PlanService planner)
    {
        DateOnly date;
        try
        {
            date = PlanService.ParseDate(review.Date);
        }
        catch
        {
            date = planner.Today;
        }

        var heading = UiKit.Text(
            $"{date.Month}月{date.Day}日 {UiKit.WeekdayZh(date.DayOfWeek)}",
            17,
            Palette.Ink,
            true);
        var triggerLabel = review.Trigger == "settlement"
            ? "每日结算"
            : review.Trigger == "last_segment"
                ? "旧版最后时间段"
                : "当天结束";
        var meta = UiKit.Text(
            $"已完成 {review.CompletedCount} / {review.TotalCount} 项 · {review.FinalizedAt.LocalDateTime:HH:mm} 结算（{triggerLabel}）",
            12,
            Palette.Muted);
        var info = new VerticalStackLayout { Spacing = 4, Children = { heading, meta } };

        var status = review.UnfinishedCount == 0
            ? UiKit.Pill("全部完成", Palette.AccentSoft, Palette.AccentDark)
            : UiKit.Pill($"未完成 {review.UnfinishedCount} 项", Palette.WarmSoft, Palette.WarmText);

        var header = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };
        header.Add(info, 0, 0);
        header.Add(status, 1, 0);

        var content = new VerticalStackLayout { Spacing = 10 };
        content.Children.Add(header);

        if (review.UnfinishedCount == 0)
        {
            content.Children.Add(new BoxView
            {
                HeightRequest = 1,
                Color = Palette.Border,
                Margin = new Thickness(0, 2)
            });
            content.Children.Add(UiKit.Text("这一天安排的每一件事都完成了，做得很好。", 13, Palette.AccentDark));
        }
        else
        {
            content.Children.Add(new BoxView
            {
                HeightRequest = 1,
                Color = Palette.Border,
                Margin = new Thickness(0, 2)
            });
            content.Children.Add(UiKit.Text("没有完成的事", 12, Palette.WarmText, true));

            var unfinishedList = new VerticalStackLayout { Spacing = 9 };
            foreach (var item in review.UnfinishedItems)
            {
                var bullet = UiKit.Text("•", 20, Palette.Warm, true);
                bullet.VerticalTextAlignment = TextAlignment.Start;
                bullet.Margin = new Thickness(0, -2, 4, 0);
                var line = new VerticalStackLayout { Spacing = 1 };
                line.Children.Add(UiKit.Text(item.Title, 15, Palette.Ink));
                var parts = new List<string>();
                if (item.Start is TimeOnly startOnly)
                {
                    parts.Add($"{startOnly:HH:mm} 开始");
                }

                if (item.Deadlines.Count > 0)
                {
                    parts.Add($"结束时间 {string.Join("、", item.Deadlines.Select(endTime => $"{endTime:HH:mm}"))}");
                }

                if (parts.Count == 0)
                {
                    parts.Add("随时开始");
                }

                line.Children.Add(UiKit.Text(string.Join(" · ", parts), 12, Palette.Muted));

                var row = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Auto),
                        new ColumnDefinition(GridLength.Star)
                    },
                    ColumnSpacing = 4
                };
                row.Add(bullet, 0, 0);
                row.Add(line, 1, 0);
                unfinishedList.Children.Add(row);
            }

            content.Children.Add(unfinishedList);
        }

        var card = UiKit.Card(content, new Thickness(16, 14));
        SemanticProperties.SetDescription(
            card,
            $"{date.Month}月{date.Day}日，已完成 {review.CompletedCount} 项，共 {review.TotalCount} 项，未完成 {review.UnfinishedCount} 项");
        return card;
    }
}
