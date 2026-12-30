// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 「记录」页面控制器：读取永久本地历史档案（全部年份）与当前未来事件历史，
// 提供固定搜索框、全部/有未完成/全部完成/未来事件筛选、月份切换、点月份弹出日历式
// 年/月/日多选面板（年份可切换、1–12 月、按当月实际天数、可多选、可切回本月全部），
// 另可切换为所选年份 1–12 月的“年度记录”（跨月查看、分页加载）；每天折叠 3 条、
// 搜索仅展示命中事项以及“加载更多”。只读页面，不修改已结算历史。
// 维护要点：查询应只在内存进行；日期解析失败时安全跳过；大结果按 _resultLimit 分页。
// ============================================================================
using System.Globalization;
using Rixu.Core;
using Rixu.Services;

namespace Rixu.Pages;

public partial class HistoryPage : ContentPage
{
    private const string FilterAll = "all";
    private const string FilterUnfinished = "unfinished";
    private const string FilterCompleted = "completed";
    private const string FilterFuture = "future";
    private const int CollapsedItemLimit = 3;
    private const int SearchPageSize = 40;
    private const int FutureCollapsedLimit = 5;

    private sealed record ReviewMatch(DayReview Review, List<ReviewItem> Rows, bool Searching);

    private string _filter = FilterAll;
    private string _searchText = string.Empty;
    private DateOnly _selectedMonth;
    private bool _isYearView;
    private bool _monthInitialized;
    private readonly HashSet<string> _expandedDates = new(StringComparer.Ordinal);
    // 已应用的“按月+多选日期”范围；_selectedDays 为空表示整月（或年度视图）。
    private readonly HashSet<int> _selectedDays = new();
    // 弹出的日历面板中的临时选择，只有点“确定”才复制到 _selectedDays。
    private readonly HashSet<int> _pickerSelectedDays = new();
    private readonly Dictionary<int, Button> _pickerMonthButtons = new();
    private readonly Dictionary<int, Button> _pickerDayButtons = new();
    // 允许选择的最早/最新月份（来自永久历史范围，并保证当前月可选）与面板当前月份。
    private DateOnly _earliestMonth;
    private DateOnly _latestMonth;
    private DateOnly _pickerMonth;
    private bool _futureExpanded;
    private int _resultLimit = SearchPageSize;

    public HistoryPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        AppServices.Initialize();
        AppServices.ProcessDueReviewsSafely();
        if (!_monthInitialized)
        {
            _selectedMonth = new DateOnly(AppServices.Planner.Today.Year, AppServices.Planner.Today.Month, 1);
            _monthInitialized = true;
        }

        Refresh();
    }

    /// <summary>离开记录页时关闭日期面板，避免遮罩残留到其他页面。</summary>
    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (DayPickerOverlay.IsVisible)
        {
            CloseDayPicker();
        }
    }

    /// <summary>日期面板打开时，系统返回键优先关闭面板而不是退出页面。</summary>
    protected override bool OnBackButtonPressed()
    {
        if (DayPickerOverlay.IsVisible)
        {
            CloseDayPicker();
            return true;
        }

        return base.OnBackButtonPressed();
    }

    private void Refresh()
    {
        var planner = AppServices.Planner;
        var today = planner.Today;
        var allReviews = planner.GetHistoryReviews();
        var futureRecords = planner.GetFutureEventHistory();
        var query = _searchText.Trim();
        var searching = query.Length > 0;
        var currentMonth = new DateOnly(today.Year, today.Month, 1);

        DateOnly earliestMonth = currentMonth;
        DateOnly latestMonth = currentMonth;
        DateOnly.TryParseExact(allReviews.LastOrDefault()?.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var oldestReviewDate);
        DateOnly.TryParseExact(allReviews.FirstOrDefault()?.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var newestReviewDate);
        if (oldestReviewDate != default)
        {
            earliestMonth = new DateOnly(oldestReviewDate.Year, oldestReviewDate.Month, 1);
        }

        if (newestReviewDate != default)
        {
            latestMonth = new DateOnly(newestReviewDate.Year, newestReviewDate.Month, 1);
            if (latestMonth < currentMonth)
            {
                latestMonth = currentMonth;
            }
        }

        _earliestMonth = earliestMonth;
        _latestMonth = latestMonth;

        if (_selectedMonth == default || _selectedMonth < earliestMonth)
        {
            _selectedMonth = earliestMonth;
        }
        else if (_selectedMonth > latestMonth)
        {
            _selectedMonth = latestMonth;
        }

        var allFutureActive = futureRecords.Count(record => !record.IsDeleted);
        var showFutureSection = _filter is FilterAll or FilterFuture;
        var futureMatches = showFutureSection
            ? futureRecords.Where(record => !searching || record.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList()
            : new List<FutureEventRecord>();

        var daysWithUnfinished = allReviews.Count(review => review.UnfinishedCount > 0);
        var totalUnfinished = allReviews.Sum(review => review.UnfinishedCount);
        HistorySummaryBorder.IsVisible = allReviews.Count > 0;
        SavedDaysLabel.Text = $"已保存 {allReviews.Count} 天";
        UnfinishedDaysLabel.Text = $"有未完成 {daysWithUnfinished} 天";
        UnfinishedTotalLabel.Text = $"共 {totalUnfinished} 项未完成";

        // Month navigation is used while browsing a month; search and the future-event filter
        // intentionally cover all archived years.
        MonthNavigationGrid.IsVisible = !searching && _filter != FilterFuture;
        // 年度视图按整年筛选；按月视图再叠加用户多选的日期（为空=整月），
        // 并把日期选择摘要和箭头语义同步给读屏与顶部标签。
        if (_isYearView)
        {
            _selectedDays.Clear();
            MonthLabel.Text = $"{_selectedMonth.Year}年";
            MonthDaySummaryLabel.Text = "年度记录 ▾";
            SemanticProperties.SetDescription(
                MonthSelectorButton,
                $"选择日期，当前{_selectedMonth.Year}年，年度记录");
            SemanticProperties.SetDescription(PreviousMonthButton, "上一年");
            SemanticProperties.SetDescription(NextMonthButton, "下一年");
            PreviousMonthButton.IsEnabled = _selectedMonth.Year > earliestMonth.Year;
            NextMonthButton.IsEnabled = _selectedMonth.Year < latestMonth.Year;
        }
        else
        {
            MonthLabel.Text = _selectedMonth.ToString("yyyy年M月", CultureInfo.InvariantCulture);
            var daysInMonth = DateTime.DaysInMonth(_selectedMonth.Year, _selectedMonth.Month);
            _selectedDays.RemoveWhere(day => day < 1 || day > daysInMonth);
            var daySelectionText = _selectedDays.Count == 0
                ? "全部日期"
                : FormatSelectedDays(_selectedDays, 3);
            MonthDaySummaryLabel.Text = $"{daySelectionText} ▾";
            SemanticProperties.SetDescription(
                MonthSelectorButton,
                $"选择日期，当前{_selectedMonth.Year}年{_selectedMonth.Month}月，{daySelectionText}");
            SemanticProperties.SetDescription(PreviousMonthButton, "上一个月");
            SemanticProperties.SetDescription(NextMonthButton, "下一个月");
            PreviousMonthButton.IsEnabled = _selectedMonth > earliestMonth;
            NextMonthButton.IsEnabled = _selectedMonth < latestMonth;
        }

        var monthScopeText = BuildMonthScopeText();
        PreviousMonthButton.Opacity = PreviousMonthButton.IsEnabled ? 1 : 0.35;
        NextMonthButton.Opacity = NextMonthButton.IsEnabled ? 1 : 0.35;

        UpdateFilterButtonStyles();

        // 未搜索时：先按年份、月份/多选日期过滤，再按完成状态筛选；
        // 搜索时跨全部年份，且只保留标题命中关键词的事项。
        var dayMatches = new List<ReviewMatch>();
        if (_filter != FilterFuture)
        {
            foreach (var review in allReviews)
            {
                if (!searching)
                {
                    if (!TryReviewDate(review, out var date) || date.Year != _selectedMonth.Year)
                    {
                        continue;
                    }

                    if (!_isYearView && date.Month != _selectedMonth.Month)
                    {
                        continue;
                    }

                    if (!_isYearView && _selectedDays.Count > 0 && !_selectedDays.Contains(date.Day))
                    {
                        continue;
                    }

                    if (_filter == FilterUnfinished && review.UnfinishedCount == 0)
                    {
                        continue;
                    }

                    if (_filter == FilterCompleted && review.UnfinishedCount > 0)
                    {
                        continue;
                    }

                    var rows = review.UnfinishedCount > 0
                        ? review.UnfinishedItems.ToList()
                        : new List<ReviewItem>();
                    dayMatches.Add(new ReviewMatch(review, rows, false));
                    continue;
                }

                if (_filter == FilterUnfinished && review.UnfinishedCount == 0)
                {
                    continue;
                }

                if (_filter == FilterCompleted && review.UnfinishedCount > 0)
                {
                    continue;
                }

                IEnumerable<ReviewItem> pool = _filter == FilterUnfinished
                    ? review.UnfinishedItems
                    : review.Items;
                var matchedRows = pool
                    .Where(item => item.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (matchedRows.Count > 0)
                {
                    dayMatches.Add(new ReviewMatch(review, matchedRows, true));
                }
            }
        }

        var matchedItemCount = dayMatches.Sum(match => match.Searching
            ? match.Rows.Count
            : (_filter == FilterCompleted ? match.Review.TotalCount : match.Rows.Count));
        // 年度视图可能包含整年记录，与搜索一样分页加载，避免一次构建过多卡片。
        var paged = searching || _isYearView;
        var displayedMatches = paged ? dayMatches.Take(_resultLimit).ToList() : dayMatches;
        var hasMore = paged && dayMatches.Count > displayedMatches.Count;

        if (searching)
        {
            ResultCountLabel.Text = $"搜索全部历史“{query}”：匹配 {dayMatches.Count} 天 / {matchedItemCount} 项" +
                                    (futureMatches.Count > 0 ? $" · 未来事件 {futureMatches.Count} 条" : "");
        }
        else if (_filter == FilterFuture)
        {
            ResultCountLabel.Text = $"未来事件历史 {futureRecords.Count} 条 · 已设定 {allFutureActive} 条 · 已删除 {futureRecords.Count - allFutureActive} 条";
        }
        else
        {
            ResultCountLabel.Text = _filter switch
            {
                FilterUnfinished => $"{monthScopeText}：{dayMatches.Count} 天有未完成 · 共 {dayMatches.Sum(match => match.Review.UnfinishedCount)} 项未完成",
                FilterCompleted => $"{monthScopeText}：{dayMatches.Count} 天全部完成",
                _ => $"{monthScopeText}：{dayMatches.Count} 天记录 · {dayMatches.Sum(match => match.Review.TotalCount)} 项事项"
            };
        }

        BuildFutureEvents(futureMatches, futureRecords.Count, allFutureActive, searching, query);

        HistorySectionLabel.IsVisible = _filter != FilterFuture;
        HistoryList.Children.Clear();
        foreach (var match in displayedMatches)
        {
            HistoryList.Children.Add(BuildReviewCard(match, planner, query));
        }

        LoadMoreButton.IsVisible = hasMore;
        LoadMoreButton.Text = $"加载更多结果（已显示 {displayedMatches.Count} / {dayMatches.Count} 天）";

        // 空态只在当前视图没有可显示内容时出现；搜索时若有未来事件命中，
        // 底部未来事件区就是结果，不再额外显示“没有找到匹配记录”的日记录空卡片。
        var showEmpty = _filter == FilterFuture
            ? futureMatches.Count == 0
            : displayedMatches.Count == 0 && (!searching || futureMatches.Count == 0);

        EmptyHistoryBorder.IsVisible = showEmpty;
        if (showEmpty)
        {
            if (searching)
            {
                EmptyHistoryTitleLabel.Text = "没有找到匹配记录";
                EmptyHistoryDetailLabel.Text = "试试更短的关键词，或切回“全部”查看所有历史。";
            }
            else if (_filter == FilterFuture)
            {
                EmptyHistoryTitleLabel.Text = "还没有未来事件记录";
                EmptyHistoryDetailLabel.Text = "在今日页“未来事件提醒…”中设置后，会永久记录在这里。";
            }
            else if (allReviews.Count == 0)
            {
                EmptyHistoryTitleLabel.Text = "还没有结算记录";
                EmptyHistoryDetailLabel.Text = "到达每日结算时间后，当天的安排会永久保存在本机这里。";
            }
            else if (_filter is FilterUnfinished or FilterCompleted)
            {
                if (_isYearView)
                {
                    EmptyHistoryTitleLabel.Text = $"{_selectedMonth.Year}年没有符合条件的记录";
                    EmptyHistoryDetailLabel.Text = "切换筛选条件，或点击年份选择其它年份。";
                }
                else
                {
                    EmptyHistoryTitleLabel.Text = _selectedDays.Count > 0 ? "所选日期没有符合条件的记录" : "这个筛选下没有记录";
                    EmptyHistoryDetailLabel.Text = _selectedDays.Count > 0
                        ? "换几天，或点月份选择“本月全部”查看整月。"
                        : "切换筛选条件，或前往其它月份查看。";
                }
            }
            else if (_isYearView)
            {
                EmptyHistoryTitleLabel.Text = $"{_selectedMonth.Year}年没有结算记录";
                EmptyHistoryDetailLabel.Text = "点击年份可选择其它年份，或点“本月全部”切回按月查看。";
            }
            else if (_selectedDays.Count > 0)
            {
                EmptyHistoryTitleLabel.Text = "所选日期没有结算记录";
                EmptyHistoryDetailLabel.Text = "点月份可以改选其它日期，或选择“本月全部”查看整月。";
            }
            else
            {
                EmptyHistoryTitleLabel.Text = "这个月没有结算记录";
                EmptyHistoryDetailLabel.Text = "用上方箭头切换月份，点月份选择日期或年度记录，或在顶部搜索全部历史。";
            }
        }

        RetentionNoteLabel.Text = "全部历史永久保存在本机 · 卸载应用或清除应用数据会删除本地记录 · 搜索只匹配事项标题和未来事件名称";
    }

    private void BuildFutureEvents(List<FutureEventRecord> matches, int totalCount, int activeCount, bool searching, string query)
    {
        FutureEventsList.Children.Clear();
        FutureEventsSection.IsVisible = matches.Count > 0;
        if (matches.Count == 0)
        {
            FutureEventsToggleButton.IsVisible = false;
            return;
        }

        FutureEventsCountLabel.Text = searching
            ? $"匹配 {matches.Count} / 共 {totalCount} 条"
            : $"已设定 {activeCount} 条 · 历史共 {totalCount} 条";
        var visible = _futureExpanded || searching ? matches : matches.Take(FutureCollapsedLimit).ToList();
        foreach (var record in visible)
        {
            FutureEventsList.Children.Add(BuildFutureEventRow(record, query));
        }

        FutureEventsToggleButton.IsVisible = !searching && matches.Count > FutureCollapsedLimit;
        FutureEventsToggleButton.Text = _futureExpanded
            ? "收起未来事件记录"
            : $"展开全部 {matches.Count} 条未来事件记录";
    }

    /// <summary>
    /// 构建未来事件历史行：显示开始/结束时间、重复规则、设置/修改时间；
    /// 删除后的记录保留并追加删除时间与“已删除”标记。
    /// </summary>
    private View BuildFutureEventRow(FutureEventRecord record, string query)
    {
        var titleColor = record.IsDeleted ? Palette.Muted : Palette.Ink;
        var title = BuildTitleLabel(record.Title, query, titleColor);
        var startText = record.RemindAt.ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);
        var endAt = record.RemindAt.AddMinutes((long)Math.Max(0, record.IntervalMinutes) * Math.Max(0, record.RepeatCount - 1));
        var endText = endAt.ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);
        var repeat = record.RepeatCount <= 1
            ? "仅提醒 1 次"
            : $"每 {record.IntervalMinutes} 分钟提醒一次，共 {record.RepeatCount} 次";
        var detailText = $"开始：{startText} · 结束：{endText}";
        var repeatText = $"重复：{repeat}";
        var recordedText = record.RecordedAt.LocalDateTime.ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);
        var updatedText = record.UpdatedAt.LocalDateTime.ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);
        var settingText = $"设置于：{recordedText}";
        if (!string.Equals(updatedText, recordedText, StringComparison.Ordinal))
        {
            settingText += $" · 修改于：{updatedText}";
        }

        if (record.DeletedAt is DateTimeOffset deletedAt)
        {
            settingText += $" · 删除于：{deletedAt.LocalDateTime.ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture)}";
        }

        var line = new VerticalStackLayout { Spacing = 3 };
        line.Children.Add(title);
        line.Children.Add(UiKit.Text(detailText, 12, Palette.Muted));
        line.Children.Add(UiKit.Text(repeatText, 12, Palette.Muted));
        line.Children.Add(UiKit.Text(settingText, 12, Palette.Subtle));
        var status = record.IsDeleted
            ? UiKit.Pill("已删除", Palette.NeutralPill, Palette.Muted, 11)
            : UiKit.Pill("已设定", Palette.AccentSoft, Palette.AccentDark, 11);
        var bullet = UiKit.Text("◆", 13, record.IsDeleted ? Palette.Muted : Palette.Warm, true);
        bullet.VerticalTextAlignment = TextAlignment.Start;
        bullet.Margin = new Thickness(0, 2, 4, 0);
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 5
        };
        row.Add(bullet, 0, 0);
        row.Add(line, 1, 0);
        row.Add(status, 2, 0);
        SemanticProperties.SetDescription(row, $"未来事件历史，{record.Title}，{detailText}，{repeatText}，{settingText}，{(record.IsDeleted ? "已删除" : "已设定")}");
        return UiKit.Card(row, new Thickness(14, 10), radius: 16);
    }

    private View BuildReviewCard(ReviewMatch match, PlanService planner, string query)
    {
        var review = match.Review;
        var date = TryReviewDate(review, out var parsed) ? parsed : planner.Today;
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
        content.Children.Add(new BoxView
        {
            HeightRequest = 1,
            Color = Palette.Border,
            Margin = new Thickness(0, 2)
        });

        if (match.Searching)
        {
            content.Children.Add(UiKit.Text($"匹配事项 {match.Rows.Count} 项（已自动展开）", 12, Palette.WarmText, true));
            foreach (var item in match.Rows)
            {
                content.Children.Add(BuildReviewItemRow(item, showStatus: true, query));
            }
        }
        else if (review.UnfinishedCount == 0)
        {
            content.Children.Add(UiKit.Text("这一天安排的每一件事都完成了，做得很好。", 13, Palette.AccentDark));
        }
        else
        {
            content.Children.Add(UiKit.Text("没有完成的事", 12, Palette.WarmText, true));
            var expanded = _expandedDates.Contains(review.Date);
            var visibleRows = expanded ? match.Rows : match.Rows.Take(CollapsedItemLimit).ToList();
            var list = new VerticalStackLayout { Spacing = 9 };
            foreach (var item in visibleRows)
            {
                list.Children.Add(BuildReviewItemRow(item, showStatus: false, query));
            }

            content.Children.Add(list);
            if (match.Rows.Count > CollapsedItemLimit)
            {
                var toggle = new Button
                {
                    Text = expanded ? "收起" : $"展开当天全部 {match.Rows.Count} 项",
                    Style = (Style)Application.Current!.Resources["SmallSecondaryButton"],
                    FontSize = 12,
                    HeightRequest = 36,
                    MinimumHeightRequest = 36,
                    Padding = new Thickness(12, 0),
                    HorizontalOptions = LayoutOptions.Start
                };
                toggle.Clicked += (_, _) =>
                {
                    if (!_expandedDates.Add(review.Date))
                    {
                        _expandedDates.Remove(review.Date);
                    }

                    Refresh();
                };
                content.Children.Add(toggle);
            }
        }

        var card = UiKit.Card(content, new Thickness(16, 14));
        SemanticProperties.SetDescription(
            card,
            $"{date.Month}月{date.Day}日，已完成 {review.CompletedCount} 项，共 {review.TotalCount} 项，未完成 {review.UnfinishedCount} 项");
        return card;
    }

    private View BuildReviewItemRow(ReviewItem item, bool showStatus, string query)
    {
        var bullet = UiKit.Text("•", 20, Palette.Warm, true);
        bullet.VerticalTextAlignment = TextAlignment.Start;
        bullet.Margin = new Thickness(0, -2, 4, 0);
        var line = new VerticalStackLayout { Spacing = 1 };
        line.Children.Add(BuildTitleLabel(item.Title, query, item.IsCompleted ? Palette.Muted : Palette.Ink));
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
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 5
        };
        row.Add(bullet, 0, 0);
        row.Add(line, 1, 0);
        if (showStatus)
        {
            var status = item.IsCompleted
                ? UiKit.Pill("已完成", Palette.AccentSoft, Palette.AccentDark, 11)
                : UiKit.Pill("未完成", Palette.WarmSoft, Palette.WarmText, 11);
            row.Add(status, 2, 0);
        }

        return row;
    }

    private static Label BuildTitleLabel(string title, string query, Color color)
    {
        var label = UiKit.Text(title, 15, color);
        if (string.IsNullOrWhiteSpace(query) || title.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
        {
            return label;
        }

        var formatted = new FormattedString();
        var position = 0;
        while (position < title.Length)
        {
            var index = title.IndexOf(query, position, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                formatted.Spans.Add(new Span { Text = title[position..], TextColor = color });
                break;
            }

            if (index > position)
            {
                formatted.Spans.Add(new Span { Text = title[position..index], TextColor = color });
            }

            formatted.Spans.Add(new Span
            {
                Text = title.Substring(index, query.Length),
                TextColor = Palette.WarmText,
                FontAttributes = FontAttributes.Bold
            });
            position = index + query.Length;
        }

        label.FormattedText = formatted;
        return label;
    }

    private void UpdateFilterButtonStyles()
    {
        foreach (var (button, filter) in new[]
                 {
                     (AllFilterButton, FilterAll),
                     (UnfinishedFilterButton, FilterUnfinished),
                     (CompletedFilterButton, FilterCompleted),
                     (FutureFilterButton, FilterFuture)
                 })
        {
            var active = _filter == filter;
            button.BackgroundColor = active ? Palette.Accent : Palette.Surface;
            button.TextColor = active ? Colors.White : Palette.Ink;
            button.BorderColor = active ? Palette.Accent : Palette.Border;
        }
    }

    private static bool TryReviewDate(DayReview review, out DateOnly date) =>
        DateOnly.TryParseExact(review.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private void OnHistorySearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        var value = e.NewTextValue?.Trim() ?? string.Empty;
        if (string.Equals(value, _searchText, StringComparison.Ordinal))
        {
            return;
        }

        _searchText = value;
        _resultLimit = SearchPageSize;
        _futureExpanded = false;
        Refresh();
    }

    private void SetFilter(string filter)
    {
        if (_filter == filter)
        {
            return;
        }

        _filter = filter;
        _resultLimit = SearchPageSize;
        _futureExpanded = false;
        Refresh();
    }

    private void OnAllFilterClicked(object? sender, EventArgs e) => SetFilter(FilterAll);
    private void OnUnfinishedFilterClicked(object? sender, EventArgs e) => SetFilter(FilterUnfinished);
    private void OnCompletedFilterClicked(object? sender, EventArgs e) => SetFilter(FilterCompleted);
    private void OnFutureFilterClicked(object? sender, EventArgs e) => SetFilter(FilterFuture);

    /// <summary>生成结果统计使用的范围文案：整年、整月或按月+所选日期。</summary>
    private string BuildMonthScopeText()
    {
        if (_isYearView)
        {
            return $"{_selectedMonth.Year}年";
        }

        var monthText = _selectedMonth.ToString("yyyy年M月", CultureInfo.InvariantCulture);
        if (_selectedDays.Count == 0)
        {
            return monthText;
        }

        if (_selectedDays.Count <= 4)
        {
            return $"{monthText} {FormatSelectedDays(_selectedDays, 4)}";
        }

        return $"{monthText} 已选 {_selectedDays.Count} 天";
    }

    /// <summary>把选中的日号升序拼接；超过 maxExplicit 时只列前几个并附带总天数。</summary>
    private static string FormatSelectedDays(IReadOnlyCollection<int> days, int maxExplicit)
    {
        var ordered = days.OrderBy(day => day).ToList();
        var shown = string.Join("、", ordered.Take(maxExplicit).Select(day => $"{day}日"));
        return ordered.Count > maxExplicit ? $"{shown} 等 {ordered.Count} 天" : shown;
    }

    private void OnMonthSelectorClicked(object? sender, EventArgs e) => OpenDayPicker();

    /// <summary>
    /// 打开日期多选面板：从当前已应用的范围复制临时选择，
    /// 弹层高度最多取页面高度的 92%（上限 760），然后按当前年月重建日历。
    /// </summary>
    private void OpenDayPicker()
    {
        _pickerMonth = _selectedMonth;
        _pickerSelectedDays.Clear();
        foreach (var day in _selectedDays)
        {
            _pickerSelectedDays.Add(day);
        }

        if (Height > 0)
        {
            DayPickerSheet.MaximumHeightRequest = Math.Min(760, Height * 0.92);
        }

        BuildDayPicker();
        DayPickerOverlay.IsVisible = true;
    }

    /// <summary>
    /// 重建日历面板：1–12 月按钮按历史范围禁用不可选月份；
    /// 日期按钮按 DateTime.DaysInMonth 生成（闰年/大小月自动正确），并考虑当月 1 日的星期偏移。
    /// </summary>
    private void BuildDayPicker()
    {
        var daysInMonth = DateTime.DaysInMonth(_pickerMonth.Year, _pickerMonth.Month);
        DayPickerYearLabel.Text = $"{_pickerMonth.Year}年";
        DayPickerMonthLabel.Text = $"{_pickerMonth.Year}年{_pickerMonth.Month}月 · 仅该月，可多选日期";
        DayPickerPreviousYearButton.IsEnabled = _pickerMonth.Year > _earliestMonth.Year;
        DayPickerNextYearButton.IsEnabled = _pickerMonth.Year < _latestMonth.Year;
        DayPickerPreviousYearButton.Opacity = DayPickerPreviousYearButton.IsEnabled ? 1 : 0.3;
        DayPickerNextYearButton.Opacity = DayPickerNextYearButton.IsEnabled ? 1 : 0.3;

        DayPickerMonthsGrid.Children.Clear();
        DayPickerMonthsGrid.RowDefinitions.Clear();
        DayPickerMonthsGrid.ColumnDefinitions.Clear();
        _pickerMonthButtons.Clear();
        for (var column = 0; column < 6; column++)
        {
            DayPickerMonthsGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        }

        for (var row = 0; row < 2; row++)
        {
            DayPickerMonthsGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        for (var month = 1; month <= 12; month++)
        {
            var monthNumber = month;
            var candidate = new DateOnly(_pickerMonth.Year, monthNumber, 1);
            var enabled = candidate >= _earliestMonth && candidate <= _latestMonth;
            var monthButton = new Button
            {
                Text = $"{monthNumber}月",
                FontSize = 13,
                FontAttributes = FontAttributes.Bold,
                CornerRadius = 12,
                Padding = new Thickness(0),
                HeightRequest = 38,
                MinimumHeightRequest = 38,
                MinimumWidthRequest = 0,
                BorderWidth = 1,
                IsEnabled = enabled
            };
            monthButton.Clicked += (_, _) => SelectPickerMonth(monthNumber);
            DayPickerMonthsGrid.Add(monthButton, (monthNumber - 1) % 6, (monthNumber - 1) / 6);
            _pickerMonthButtons[monthNumber] = monthButton;
        }

        DayPickerDaysGrid.Children.Clear();
        DayPickerDaysGrid.RowDefinitions.Clear();
        DayPickerDaysGrid.ColumnDefinitions.Clear();
        _pickerDayButtons.Clear();

        for (var column = 0; column < 7; column++)
        {
            DayPickerDaysGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        }

        var firstDay = new DateOnly(_pickerMonth.Year, _pickerMonth.Month, 1);
        var startOffset = (int)firstDay.DayOfWeek;
        var rowCount = (startOffset + daysInMonth + 6) / 7;
        for (var row = 0; row < rowCount; row++)
        {
            DayPickerDaysGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        for (var day = 1; day <= daysInMonth; day++)
        {
            var dayNumber = day;
            var button = new Button
            {
                Text = dayNumber.ToString(CultureInfo.InvariantCulture),
                FontSize = 15,
                FontAttributes = FontAttributes.Bold,
                CornerRadius = 12,
                Padding = new Thickness(0),
                HeightRequest = 38,
                MinimumHeightRequest = 38,
                MinimumWidthRequest = 0,
                BorderWidth = 1
            };
            button.Clicked += (_, _) => TogglePickerDay(dayNumber);
            SemanticProperties.SetDescription(button, $"{_pickerMonth.Month}月{dayNumber}日");
            var index = startOffset + dayNumber - 1;
            DayPickerDaysGrid.Add(button, index % 7, index / 7);
            _pickerDayButtons[dayNumber] = button;
        }

        UpdateDayPickerVisuals();
    }

    /// <summary>点选/取消某一天（仅改临时选择，未点确定不生效）。</summary>
    private void TogglePickerDay(int day)
    {
        if (!_pickerSelectedDays.Add(day))
        {
            _pickerSelectedDays.Remove(day);
        }

        UpdateDayPickerVisuals();
    }

    /// <summary>
    /// 根据临时选择刷新月/日按钮和“本月全部/年度记录”的选中态、摘要与确定按钮文案。
    /// 临时选择为空时：非年度视图表示本月全部，年度视图表示整年。
    /// </summary>
    private void UpdateDayPickerVisuals()
    {
        foreach (var (month, button) in _pickerMonthButtons)
        {
            var enabled = button.IsEnabled;
            var selected = enabled && month == _pickerMonth.Month;
            button.BackgroundColor = selected ? Palette.Accent : Palette.Surface;
            button.TextColor = selected ? Colors.White : Palette.Ink;
            button.BorderColor = selected ? Palette.Accent : Palette.Border;
            button.Opacity = enabled ? 1 : 0.3;
        }

        foreach (var (day, button) in _pickerDayButtons)
        {
            var selected = _pickerSelectedDays.Contains(day);
            button.BackgroundColor = selected ? Palette.Accent : Palette.Surface;
            button.TextColor = selected ? Colors.White : Palette.Ink;
            button.BorderColor = selected ? Palette.Accent : Palette.Border;
            SemanticProperties.SetDescription(button, $"{_pickerMonth.Month}月{day}日，{(selected ? "已选" : "未选")}");
        }

        var count = _pickerSelectedDays.Count;
        var annualSelected = count == 0 && _isYearView;
        var monthAllSelected = count == 0 && !_isYearView;
        DayPickerAllButton.Text = monthAllSelected ? "✓ 本月全部" : "本月全部";
        DayPickerAllButton.BackgroundColor = monthAllSelected ? Palette.AccentSoft : Palette.Surface;
        DayPickerAllButton.TextColor = monthAllSelected ? Palette.AccentDark : Palette.Ink;
        DayPickerAllButton.BorderColor = monthAllSelected ? Palette.Accent : Palette.Border;
        DayPickerAllButton.BorderWidth = 1;
        DayPickerYearButton.Text = annualSelected ? "✓ 年度记录" : "年度记录";
        DayPickerYearButton.BackgroundColor = annualSelected ? Palette.AccentSoft : Palette.Surface;
        DayPickerYearButton.TextColor = annualSelected ? Palette.AccentDark : Palette.Ink;
        DayPickerYearButton.BorderColor = annualSelected ? Palette.Accent : Palette.Border;
        DayPickerYearButton.BorderWidth = 1;
        DayPickerSelectionLabel.Text = annualSelected
            ? "当前：年度记录（所选年份 1–12 月）· 点日期可切回按月查看"
            : monthAllSelected
                ? "当前选择：本月全部日期 · 点日期可多选"
            : $"已选 {count} 天：{FormatSelectedDays(_pickerSelectedDays, 8)}";
        DayPickerConfirmButton.Text = annualSelected
            ? "确定（年度记录）"
            : monthAllSelected
                ? "确定（本月全部）"
            : $"确定（显示所选 {count} 天）";
    }

    /// <summary>
    /// 应用面板选择：把临时月份/日期复制为当前范围并关闭面板；
    /// 只有原本就在年度视图且未选任何日期时才保持年度视图，否则回到按月视图。
    /// </summary>
    private void ApplyDayPickerSelection()
    {
        var keepYearView = _isYearView && _pickerSelectedDays.Count == 0;
        _selectedMonth = _pickerMonth;
        _isYearView = keepYearView;
        _selectedDays.Clear();
        foreach (var day in _pickerSelectedDays)
        {
            _selectedDays.Add(day);
        }

        _resultLimit = SearchPageSize;
        CloseDayPicker();
        Refresh();
    }

    private void CloseDayPicker()
    {
        DayPickerOverlay.IsVisible = false;
    }

    private void OnDayPickerBackdropTapped(object? sender, TappedEventArgs e) => CloseDayPicker();
    private void OnDayPickerCancelClicked(object? sender, EventArgs e) => CloseDayPicker();

    /// <summary>“本月全部”：只显示面板所选月份的全部日期（不保持年度视图）。</summary>
    private void OnDayPickerAllClicked(object? sender, EventArgs e)
    {
        _pickerSelectedDays.Clear();
        _selectedDays.Clear();
        _selectedMonth = _pickerMonth;
        _isYearView = false;
        _resultLimit = SearchPageSize;
        CloseDayPicker();
        Refresh();
    }

    /// <summary>“年度记录”：显示所选年份 1–12 月的全部日记录。</summary>
    private void OnDayPickerYearClicked(object? sender, EventArgs e)
    {
        _pickerSelectedDays.Clear();
        _selectedDays.Clear();
        _selectedMonth = _pickerMonth;
        _isYearView = true;
        _resultLimit = SearchPageSize;
        CloseDayPicker();
        Refresh();
    }

    private void OnDayPickerConfirmClicked(object? sender, EventArgs e) => ApplyDayPickerSelection();

    private void OnDayPickerPreviousYearClicked(object? sender, EventArgs e) => ChangePickerYear(-1);
    private void OnDayPickerNextYearClicked(object? sender, EventArgs e) => ChangePickerYear(1);

    /// <summary>在面板中前后切换年份，结果限制在可选年份范围内，切换后清空临时日期选择。</summary>
    private void ChangePickerYear(int delta)
    {
        var targetYear = _pickerMonth.Year + delta;
        if (targetYear < _earliestMonth.Year || targetYear > _latestMonth.Year)
        {
            return;
        }

        var candidate = new DateOnly(targetYear, _pickerMonth.Month, 1);
        if (candidate < _earliestMonth)
        {
            candidate = _earliestMonth;
        }
        else if (candidate > _latestMonth)
        {
            candidate = _latestMonth;
        }

        _pickerMonth = candidate;
        _pickerSelectedDays.Clear();
        BuildDayPicker();
    }

    /// <summary>在面板中选择月份；超出历史范围或月份未变化时忽略，选择后清空临时日期。</summary>
    private void SelectPickerMonth(int month)
    {
        var candidate = new DateOnly(_pickerMonth.Year, month, 1);
        if (candidate < _earliestMonth || candidate > _latestMonth || candidate == _pickerMonth)
        {
            return;
        }

        _pickerMonth = candidate;
        _pickerSelectedDays.Clear();
        BuildDayPicker();
    }

    private void OnPreviousMonthClicked(object? sender, EventArgs e)
    {
        if (_isYearView)
        {
            MoveToYear(-1);
            return;
        }

        _selectedMonth = _selectedMonth.AddMonths(-1);
        _selectedDays.Clear();
        _resultLimit = SearchPageSize;
        Refresh();
    }

    private void OnNextMonthClicked(object? sender, EventArgs e)
    {
        if (_isYearView)
        {
            MoveToYear(1);
            return;
        }

        _selectedMonth = _selectedMonth.AddMonths(1);
        _selectedDays.Clear();
        _resultLimit = SearchPageSize;
        Refresh();
    }

    /// <summary>年度视图左右箭头按年翻页，并把年份限制在最早/最新可选年份内。</summary>
    private void MoveToYear(int delta)
    {
        var targetYear = _selectedMonth.Year + delta;
        if (targetYear < _earliestMonth.Year || targetYear > _latestMonth.Year)
        {
            return;
        }

        var candidate = new DateOnly(targetYear, _selectedMonth.Month, 1);
        if (candidate < _earliestMonth)
        {
            candidate = _earliestMonth;
        }
        else if (candidate > _latestMonth)
        {
            candidate = _latestMonth;
        }

        _selectedMonth = candidate;
        _selectedDays.Clear();
        _resultLimit = SearchPageSize;
        Refresh();
    }

    private void OnFutureEventsToggleClicked(object? sender, EventArgs e)
    {
        _futureExpanded = !_futureExpanded;
        Refresh();
    }

    private void OnLoadMoreClicked(object? sender, EventArgs e)
    {
        _resultLimit += SearchPageSize;
        Refresh();
    }
}
