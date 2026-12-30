// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 「今日」页面控制器（应用最复杂页面）：维护 _selectedDate、当日事项/完成状态/结算卡片/进度摘要；
// 顶部日期栏显示所选日期及对应天气（当天当前天气、未来日期用预报，超出范围隐藏）；
// 选中日期先展示未来事件（冲突时标记优先），再展示普通时间安排与随时开始事项；
// OnAppearing 初始化并刷新；RenderSignature 缓存避免定时器重复重建卡片；定时器只处理到期状态与通知；
// 按钮事件负责日期切换、添加/编辑/勾选、批量文本、未来提醒、复制为下一天/复制到剩余天（含已有任务警告与确认覆盖）；
// RefreshCopyButtons 控制“时间安排”上方四个操作按钮可见性；所有写操作经 AppServices.Run 并捕获存储错误。
// 维护要点：任何会修改日程的路径都要先结算/校验；不要绕过确认对话框调用 overwriteExisting=true。
// ============================================================================
using Rixu.Core;
using Rixu.Services;
using System.Text;

namespace Rixu.Pages;

public partial class TodayPage : ContentPage
{
    private DateOnly _selectedDate;
    private DateOnly _lastToday;
    private bool _initialized;
    private IDispatcherTimer? _timer;
    private string? _lastRenderSignature;

    public TodayPage()
    {
        InitializeComponent();
        AppServices.ExternalDataChanged += OnExternalDataChanged;
    }

    private void OnExternalDataChanged()
    {
        if (!_initialized)
        {
            return;
        }

        Dispatcher.Dispatch(() =>
        {
            if (!_initialized)
            {
                return;
            }

            ClampSelectedDate();
            Refresh();
        });
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        AppServices.Initialize();
        var planner = AppServices.Planner;
        AppServices.ProcessDueReviewsSafely();

        var today = planner.Today;
        if (!_initialized)
        {
            _selectedDate = today;
            _initialized = true;
        }
        else if (_lastToday != today && _selectedDate == _lastToday)
        {
            _selectedDate = today;
        }

        _lastToday = today;

        if (AppServices.RequestedDate is DateOnly requested)
        {
            _selectedDate = requested;
            AppServices.RequestedDate = null;
        }

        ClampSelectedDate();
        Refresh();
        EnsureTimer();
        WeatherService.Initialize();
        UpdateWeatherLabel(WeatherService.Current, _selectedDate);
        _ = RefreshWeatherAsync();
        await TryPromptForNotificationsAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _timer?.Stop();
    }

    private async Task TryPromptForNotificationsAsync()
    {
        if (!AppServices.ConsumeFirstRunNotificationPrompt())
        {
            return;
        }

        if (!AppServices.Planner.Data.Settings.ReminderEnabled || AppServices.HasNotificationPermission())
        {
            return;
        }

        await Task.Delay(450);
        var enableNotifications = await DisplayAlertAsync(
            "明天的事，今天先记一下",
            "开启后，已设的开始时间、结束时间到点，以及未来事件提醒、每日结算、设定时间发现明天还没安排时，会在通知栏提醒并带提示音，可直接选择完成或未完成。日程只保存在本机，不会上传。",
            "开启通知",
            "稍后再说");
        if (enableNotifications)
        {
            await AppServices.RequestNotificationPermissionAsync();
        }

        RefreshNotificationBanner();
    }

    private void EnsureTimer()
    {
        if (_timer is null)
        {
            _timer = Dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(10);
            _timer.Tick += OnTimerTick;
        }

        if (!_timer.IsRunning)
        {
            _timer.Start();
        }
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        try
        {
            var planner = AppServices.Planner;
            var today = planner.Today;
            var dateChanged = today != _lastToday;
            if (dateChanged)
            {
                if (_selectedDate == _lastToday)
                {
                    _selectedDate = today;
                }

                _lastToday = today;
                ClampSelectedDate();
            }

            var newlyFinalized = AppServices.ProcessDueReviewsSafely();
            if (dateChanged || newlyFinalized.Count > 0)
            {
                Refresh();
            }
            else if (_selectedDate == today)
            {
                // Refresh itself compares a lightweight render signature and only touches
                // the visual tree when something on screen actually changed. Previously
                // rebuilding every card on each 10-second tick caused periodic stutter.
                Refresh();
            }

            _ = RefreshWeatherAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Planner timer failed: {ex}");
        }
    }

    private void ClampSelectedDate()
    {
        var planner = AppServices.Planner;
        if (_selectedDate < planner.Today)
        {
            _selectedDate = planner.Today;
        }
        else if (_selectedDate > planner.HorizonEnd)
        {
            _selectedDate = planner.HorizonEnd;
        }
    }

    private void Refresh()
    {
        var planner = AppServices.Planner;
        var today = planner.Today;
        var date = _selectedDate;
        var items = planner.GetItemsForDisplay(date);
        var editable = planner.CanEdit(date);
        var finalized = planner.IsFinalized(date);
        var review = planner.GetReview(date);
        var futureOccurrences = planner.GetFutureReminderOccurrences(date);

        // Most refreshes happen when returning to this tab or on a timer tick while nothing
        // changed. Building a small signature avoids rebuilding all cards and handlers in
        // that case, which keeps tab switches and scrolling smooth even with many items.
        var signature = BuildRenderSignature(planner, date, today, items, editable, finalized, futureOccurrences);
        RefreshNotificationBanner();
        if (string.Equals(signature, _lastRenderSignature, StringComparison.Ordinal))
        {
            return;
        }
        _lastRenderSignature = signature;

        DayTitleLabel.Text = $"{date.Year}年{date.Month}月{date.Day}日";
        DayBadgeLabel.Text = date == today ? "今日" : UiKit.RelativeDayName(date, today);
        DaySubLabel.Text = $"· {UiKit.WeekdayZh(date.DayOfWeek)}";
        UpdateWeatherLabel(WeatherService.Current, date);
        PrevButton.IsEnabled = date > today;
        PrevButton.Opacity = PrevButton.IsEnabled ? 1 : 0.35;
        NextButton.IsEnabled = date < planner.HorizonEnd;
        NextButton.Opacity = NextButton.IsEnabled ? 1 : 0.35;

        RefreshCopyButtons(date);
        RefreshSummary(date, items, finalized);
        RefreshFinalized(review);
        RefreshFutureEvents(items, futureOccurrences);

        var scheduledItems = items.Where(item => item.HasTime).ToList();
        var anytimeItems = items.Where(item => !item.HasTime).ToList();

        TimedSection.IsVisible = scheduledItems.Count > 0;
        TimedList.Children.Clear();
        TimedCountLabel.Text = $"{scheduledItems.Count} 项";
        foreach (var item in scheduledItems)
        {
            TimedList.Children.Add(BuildTaskCard(date, item, editable));
        }

        UntimedSection.IsVisible = anytimeItems.Count > 0;
        UntimedList.Children.Clear();
        UntimedCountLabel.Text = $"{anytimeItems.Count} 项";
        foreach (var item in anytimeItems)
        {
            UntimedList.Children.Add(BuildTaskCard(date, item, editable));
        }

        var isEmpty = items.Count == 0;
        EmptyStateBorder.IsVisible = isEmpty;
        if (isEmpty)
        {
            var previous = date.AddDays(-1);
            var previousHasItems = planner.HasItems(previous);
            EmptyTitleLabel.Text = "这一天还是空白";
            EmptyDetailLabel.Text = date == today
                ? "把今天想完成的事都写下来"
                : "把想做的事写下来，给这一天一点方向。";
            EmptyCopyButton.IsVisible = previousHasItems;
            EmptyCopyButton.Text = date == today ? "复制昨天的安排" : "复制上一天的安排";
            EmptyAddButton.IsVisible = editable;
            EmptyAddButton.Text = "添加第一件事";
        }

        AddButton.IsVisible = editable && !isEmpty;
        BulkAddButton.IsVisible = editable;
    }

    /// <summary>
    /// 更新顶部天气标签：今天显示当前天气，其他日期只显示该日期的预报；
    /// 超出接口预报范围或无缓存时不显示，避免把别的日期天气放到当前日期。
    /// </summary>
    private void UpdateWeatherLabel(WeatherSnapshot? snapshot, DateOnly date)
    {
        var weather = snapshot?.GetForDate(date, AppServices.Planner.Today);
        var visible = weather is not null && !string.IsNullOrWhiteSpace(weather.DisplayText);
        WeatherLabel.IsVisible = visible;
        WeatherLabel.Text = visible ? weather!.DisplayText : string.Empty;
        if (visible)
        {
            SemanticProperties.SetDescription(WeatherLabel, $"天气 {weather!.DisplayText}");
        }
    }

    /// <summary>
    /// 后台刷新天气并切回 UI 线程更新标签；天气只是辅助信息，失败时保留旧缓存且不影响日程。
    /// </summary>
    private async Task RefreshWeatherAsync()
    {
        try
        {
            var snapshot = await WeatherService.EnsureFreshAsync();
            Dispatcher.Dispatch(() =>
                UpdateWeatherLabel(snapshot, _selectedDate));
        }
        catch
        {
            // Weather is optional; keep any cached value and never disturb the planner.
        }
    }

    private string BuildRenderSignature(
        PlanService planner,
        DateOnly date,
        DateOnly today,
        IReadOnlyList<PlanItem> items,
        bool editable,
        bool finalized,
        IReadOnlyList<FutureReminderOccurrence> futureOccurrences)
    {
        var signature = new StringBuilder(96 + items.Count * 56);
        signature.Append(date.DayNumber).Append('|').Append(today.DayNumber).Append('|')
            .Append(editable ? '1' : '0').Append(finalized ? '1' : '0').Append('|')
            .Append(planner.Data.Settings.PlanningHorizonDays).Append('|')
            .Append(planner.HasItems(date.AddDays(-1)) ? '1' : '0')
            .Append(planner.HasItems(date.AddDays(1)) ? '1' : '0').Append('|')
            .Append(CountOverdueDeadlines(date, items)).Append('|');
        foreach (var item in items)
        {
            signature.Append(item.Id).Append('~')
                .Append(item.Title).Append('~')
                .Append(item.Start?.Ticks ?? -1).Append('~')
                .Append(item.IsCompleted ? '1' : '0').Append('~');
            foreach (var endTime in item.Deadlines)
            {
                signature.Append(endTime.Ticks).Append(',');
            }
            signature.Append(';');
        }
        // 未来事件也参与渲染签名：提醒标题、时间、次数或间隔变化时需要重建当天卡片。
        signature.Append('|').Append('F').Append('=');
        foreach (var occurrence in futureOccurrences)
        {
            signature.Append(occurrence.ReminderId).Append('~')
                .Append(occurrence.Title).Append('~')
                .Append(occurrence.At.Ticks).Append('~')
                .Append(occurrence.Index).Append('~')
                .Append(occurrence.RepeatCount).Append('~')
                .Append(occurrence.IntervalMinutes).Append(';');
        }

        return signature.ToString();
    }

    /// <summary>
    /// 在普通时间安排之前渲染当天的未来事件，并标出与普通事项时段重叠的事件；
    /// 提醒本身由独立的未来事件提醒入口维护，这里只负责展示与冲突提示。
    /// </summary>
    private void RefreshFutureEvents(IReadOnlyList<PlanItem> items, IReadOnlyList<FutureReminderOccurrence> occurrences)
    {
        FutureEventsSection.IsVisible = occurrences.Count > 0;
        FutureEventsList.Children.Clear();
        FutureEventsCountLabel.Text = $"{occurrences.Count} 条";
        foreach (var occurrence in occurrences)
        {
            var conflict = HasTaskTimeConflict(items, occurrence.At);
            FutureEventsList.Children.Add(BuildFutureEventCard(occurrence, conflict));
        }
    }

    /// <summary>
    /// 判断未来事件时刻是否落在普通事项的时间范围内：同时有开始和结束时按闭区间判断，
    /// 只设了开始或只设了结束时仅在时刻恰好相等时视为冲突。
    /// </summary>
    private static bool HasTaskTimeConflict(IReadOnlyList<PlanItem> items, DateTime occurrenceAt)
    {
        var eventTime = TimeOnly.FromDateTime(occurrenceAt);
        foreach (var item in items)
        {
            if (item is null)
            {
                continue;
            }

            var start = item.Start;
            var end = item.LatestEnd;
            if (start.HasValue && end.HasValue)
            {
                if (eventTime >= start.Value && eventTime <= end.Value)
                {
                    return true;
                }
            }
            else if (start.HasValue && eventTime == start.Value)
            {
                return true;
            }
            else if (end.HasValue && eventTime == end.Value)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 构建未来事件卡片：重复提醒显示第几次及间隔；冲突时用暖色强调并说明优先通知。
    /// </summary>
    private View BuildFutureEventCard(FutureReminderOccurrence occurrence, bool conflict)
    {
        var content = new VerticalStackLayout { Spacing = 4 };
        var header = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };
        header.Add(UiKit.Text(occurrence.Title, 16, Palette.Ink, true), 0, 0);
        header.Add(
            conflict
                ? UiKit.Pill("冲突时优先", Palette.WarmSoft, Palette.WarmText, 11)
                : UiKit.Pill("未来事件", Palette.AccentSoft, Palette.AccentDark, 11),
            1,
            0);
        content.Children.Add(header);
        var repeat = occurrence.RepeatCount > 1
            ? $"第 {occurrence.Index + 1} / {occurrence.RepeatCount} 次 · 每 {occurrence.IntervalMinutes} 分钟提醒"
            : "仅提醒 1 次";
        content.Children.Add(UiKit.Text($"{occurrence.At:HH:mm} 提醒 · {repeat}", 12, Palette.Muted));
        if (conflict)
        {
            content.Children.Add(UiKit.Text("与当天安排的时段重叠：未来事件优先显示并优先通知。", 12, Palette.WarmText));
        }

        var card = UiKit.Card(
            content,
            new Thickness(14, 10),
            conflict ? Palette.WarmSoft : Palette.Surface,
            conflict ? Palette.Warm : Palette.Border,
            18);
        card.AutomationId = $"today_future_{occurrence.ReminderId}_{occurrence.Index}";
        SemanticProperties.SetDescription(
            card,
            $"未来事件 {occurrence.Title}，{occurrence.At:yyyy年M月d日 HH:mm} 提醒，{repeat}，{(conflict ? "与安排时间冲突，优先" : "优先显示")}");
        return card;
    }

    private void RefreshNotificationBanner()
    {
        NotificationOffBorder.IsVisible = !AppServices.HasNotificationPermission();
    }

    private async void OnEnableNotificationsClicked(object? sender, EventArgs e)
    {
        var granted = await AppServices.RequestNotificationPermissionAsync();
        RefreshNotificationBanner();
        AppServices.SyncReminderSchedule();
        if (granted)
        {
            await DisplayAlertAsync(
                "通知栏声音提醒已开启",
                "到达开始时间、结束时间或未来事件提醒到点时，或到达每日结算时间、发现明天还没有安排时，DueDone会在通知栏提醒并带提示音。",
                "好");
            return;
        }

        var openSettings = await DisplayAlertAsync(
            "还没有通知权限",
            "如果系统没有弹出授权提示，请在“应用信息 → 通知”中允许DueDone发送通知。",
            "打开设置",
            "暂不");
        if (openSettings)
        {
            AppInfo.ShowSettingsUI();
        }
    }

    private void RefreshCopyButtons(DateOnly date)
    {
        var planner = AppServices.Planner;
        var next = date.AddDays(1);
        // Both actions stay visible even when today's list is empty. For an empty day,
        // tapping them opens an explicit "clear" confirmation instead of copying nothing.
        CopyNextDayButton.IsVisible = next <= planner.HorizonEnd
                                      && planner.CanEdit(next);
        CopyAllButton.IsVisible = true;
    }

    private void RefreshSummary(DateOnly date, IReadOnlyList<PlanItem> items, bool finalized)
    {
        var total = items.Count;
        var done = items.Count(item => item.IsCompleted);
        var scheduled = items.Count(item => item.HasTime);
        var anytime = total - scheduled;
        var overdueCount = CountOverdueDeadlines(date, items);
        if (total == 0)
        {
            SummaryTitleLabel.Text = "这一天还没有安排";
            SummaryDetailLabel.Text = "给这一天定个轻松的节奏";
            SummaryPercentLabel.Text = "—";
            CompletionProgress.Progress = 0;
            return;
        }

        var percent = (int)Math.Round(done * 100.0 / total);
        SummaryTitleLabel.Text = finalized && done == total
            ? "这一天的安排全部完成"
            : $"已完成 {done} / {total} 件";
        SummaryDetailLabel.Text = $"{scheduled} 项有时间要求 · {anytime} 项随时开始 · 已过 {overdueCount} 个结束时间";
        SummaryPercentLabel.Text = $"{percent}%";
        CompletionProgress.Progress = (double)done / total;
    }

    private void RefreshFinalized(DayReview? review)
    {
        FinalizedBorder.IsVisible = review is not null;
        if (review is null)
        {
            return;
        }

        FinalizedTitleLabel.Text = review.UnfinishedCount == 0
            ? "已结算 · 全部完成"
            : $"已结算 · 还有 {review.UnfinishedCount} 项未完成";

        var trigger = review.Trigger == "settlement"
            ? "每日结算时间到后已锁定"
            : review.Trigger == "last_segment"
                ? "旧版最后时间段结束后已锁定"
                : "当天结束后已锁定";
        FinalizedDetailLabel.Text = $"{trigger} · {review.FinalizedAt.LocalDateTime:HH:mm} 写入记录";
    }

    private bool IsDeadlineOverdue(DateOnly date, PlanItem item, TimeOnly deadline, DateTime now)
    {
        if (item.IsCompleted)
        {
            return false;
        }

        var today = DateOnly.FromDateTime(now);
        if (date < today)
        {
            return true;
        }

        return date == today && deadline <= TimeOnly.FromDateTime(now);
    }

    private int CountOverdueDeadlines(DateOnly date, IReadOnlyList<PlanItem> items)
    {
        var now = AppServices.Planner.Now;
        return items.Where(item => !item.IsCompleted)
            .SelectMany(item => item.Deadlines)
            .Count(deadline => IsDeadlineOverdue(date, new PlanItem { IsCompleted = false }, deadline, now));
    }

    private View BuildTaskCard(DateOnly date, PlanItem item, bool editable)
    {
        var completed = item.IsCompleted;
        var now = AppServices.Planner.Now;

        var details = new VerticalStackLayout
        {
            Spacing = 4,
            VerticalOptions = LayoutOptions.Center
        };

        var timeRow = new HorizontalStackLayout { Spacing = 7 };
        if (item.Start.HasValue)
        {
            timeRow.Children.Add(UiKit.Pill(UiKit.TaskWindowDisplay(item), Palette.AccentSoft, Palette.AccentDark));
        }
        else
        {
            timeRow.Children.Add(UiKit.Pill("随时开始", Palette.NeutralPill, Palette.Muted));
        }

        details.Children.Add(timeRow);

        var title = UiKit.Text(item.Title, 16, completed ? Palette.Completed : Palette.Ink, !completed);
        title.TextDecorations = completed ? TextDecorations.Strikethrough : TextDecorations.None;
        details.Children.Add(title);

        if (item.Deadlines.Count > 0)
        {
            var formatted = new FormattedString();
            formatted.Spans.Add(new Span
            {
                Text = "结束时间：",
                FontSize = 12,
                TextColor = Palette.Muted
            });

            for (var i = 0; i < item.Deadlines.Count; i++)
            {
                var deadline = item.Deadlines[i];
                var overdue = IsDeadlineOverdue(date, item, deadline, now);
                if (i > 0)
                {
                    formatted.Spans.Add(new Span
                    {
                        Text = "  ·  ",
                        FontSize = 12,
                        TextColor = Palette.Muted
                    });
                }

                formatted.Spans.Add(new Span
                {
                    Text = overdue ? $"{deadline:HH:mm} 已过" : $"{deadline:HH:mm}",
                    FontSize = 12,
                    FontAttributes = overdue ? FontAttributes.Bold : FontAttributes.None,
                    TextColor = overdue ? Palette.Danger : (completed ? Palette.Muted : Palette.AccentDark)
                });
            }

            var deadlineLabel = new Label
            {
                FormattedText = formatted,
                LineBreakMode = LineBreakMode.WordWrap
            };
            details.Children.Add(deadlineLabel);
        }

        if (completed)
        {
            details.Children.Add(UiKit.Text("已完成", 12, Palette.AccentDark, true));
        }

        // Explicit "完成 / 未完成" choices, also available as notification actions.
        var completeButton = UiKit.Button("完成", completed ? "PrimaryButton" : "OutlineButton");
        completeButton.FontSize = 13;
        completeButton.Padding = new Thickness(18, 6);
        completeButton.MinimumHeightRequest = 48;
        completeButton.MinimumWidthRequest = 84;
        completeButton.IsEnabled = editable;
        completeButton.Opacity = editable ? 1 : 0.55;
        completeButton.AutomationId = $"complete_{item.Id}";
        SemanticProperties.SetDescription(completeButton, $"标记为已完成：{item.Title}");
        completeButton.Clicked += async (_, _) => await SetCompletionAsync(date, item.Id, true);

        var incompleteButton = UiKit.Button("未完成", completed ? "OutlineButton" : "WarmButton");
        incompleteButton.FontSize = 13;
        incompleteButton.Padding = new Thickness(18, 6);
        incompleteButton.MinimumHeightRequest = 48;
        incompleteButton.MinimumWidthRequest = 84;
        incompleteButton.IsEnabled = editable;
        incompleteButton.Opacity = editable ? 1 : 0.55;
        incompleteButton.AutomationId = $"incomplete_{item.Id}";
        SemanticProperties.SetDescription(incompleteButton, $"标记为未完成：{item.Title}");
        incompleteButton.Clicked += async (_, _) => await SetCompletionAsync(date, item.Id, false);

        var choiceRow = new HorizontalStackLayout { Spacing = 8 };
        choiceRow.Children.Add(completeButton);
        choiceRow.Children.Add(incompleteButton);
        details.Children.Add(choiceRow);

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 10
        };
        grid.Add(details, 0, 0);

        if (editable)
        {
            var editButton = UiKit.Button("编辑", "GhostButton");
            editButton.FontSize = 13;
            editButton.Padding = new Thickness(8, 6);
            editButton.MinimumHeightRequest = 48;
            editButton.AutomationId = $"edit_{item.Id}";
            SemanticProperties.SetDescription(editButton, $"编辑事项：{item.Title}");
            editButton.Clicked += async (_, _) => await OpenEditorAsync(date, item);
            Grid.SetColumn(editButton, 1);
            grid.Add(editButton);
        }

        var card = UiKit.Card(
            grid,
            new Thickness(10, 10),
            completed ? Palette.CompletedSurface : Palette.Surface,
            Palette.Border,
            18);
        card.AutomationId = $"task_{item.Id}";

        var windowText = UiKit.TaskWindowDisplay(item);
        var overdueCount = item.Deadlines.Count(deadline => IsDeadlineOverdue(date, item, deadline, now));
        var deadlinesText = item.Deadlines.Count > 0
            ? $"，结束时间 {string.Join("、", item.Deadlines.Select(deadline => $"{deadline:HH:mm}"))}"
              + (overdueCount > 0 ? $"，其中 {overdueCount} 个结束时间已过" : "")
            : string.Empty;
        SemanticProperties.SetDescription(
            card,
            $"{windowText}{deadlinesText}，{item.Title}，{(completed ? "已完成" : "未完成")}");
        return card;
    }

    private async Task SetCompletionAsync(DateOnly date, string itemId, bool completed)
    {
        var current = AppServices.Planner.GetItemsForDisplay(date).FirstOrDefault(item => item.Id == itemId);
        if (current is null)
        {
            Refresh();
            return;
        }

        if (current.IsCompleted != completed)
        {
            var result = AppServices.Run(() => AppServices.Planner.ToggleItem(date, itemId));
            if (!result.Success)
            {
                await DisplayAlertAsync("无法修改", result.Error ?? "这一天已经不能修改了。", "好");
                Refresh();
                return;
            }
        }

        // The in-app answer replaces any actionable reminder still waiting in the shade.
        AppServices.CancelTaskAlert(date, itemId);
        Refresh();
    }

    private async Task OpenEditorAsync(DateOnly date, PlanItem? item)
    {
        AppServices.ProcessDueReviewsSafely();
        if (!AppServices.Planner.CanEdit(date))
        {
            await DisplayAlertAsync("无法修改", "这一天已结算，或已经不在可安排范围内。", "好");
            Refresh();
            return;
        }

        var editor = new ItemEditPage(date, item);
        await Shell.Current.Navigation.PushAsync(editor, true);
    }

    private async void OnBulkAddClicked(object? sender, EventArgs e)
    {
        AppServices.ProcessDueReviewsSafely();
        if (!AppServices.Planner.CanEdit(_selectedDate))
        {
            await DisplayAlertAsync("无法添加", "这一天已结算，或已经不在可安排范围内。", "好");
            Refresh();
            return;
        }

        await Shell.Current.Navigation.PushAsync(new BulkAddPage(_selectedDate), true);
        Refresh();
    }

    private async void OnFutureRemindersClicked(object? sender, EventArgs e)
    {
        await Shell.Current.Navigation.PushAsync(new FutureRemindersPage(), true);
        Refresh();
    }

    private async void OnAddClicked(object? sender, EventArgs e)
    {
        await OpenEditorAsync(_selectedDate, null);
    }

    private void OnPreviousDayClicked(object? sender, EventArgs e)
    {
        if (_selectedDate > AppServices.Planner.Today)
        {
            _selectedDate = _selectedDate.AddDays(-1);
            Refresh();
        }
    }

    private void OnNextDayClicked(object? sender, EventArgs e)
    {
        if (_selectedDate < AppServices.Planner.HorizonEnd)
        {
            _selectedDate = _selectedDate.AddDays(1);
            Refresh();
        }
    }

    private async void OnCopyToNextDayClicked(object? sender, EventArgs e)
    {
        await CopyAndGoAsync(_selectedDate, _selectedDate.AddDays(1));
    }

    private async void OnCopyAllClicked(object? sender, EventArgs e)
    {
        var planner = AppServices.Planner;
        AppServices.ProcessDueReviewsSafely();
        var source = _selectedDate;
        var sourceItems = planner.GetItemsForDisplay(source);

        // Anti-mis-touch + destructive warning. Copying always targets remaining editable
        // days AFTER the source. If any of them have tasks, the first dialog explicitly says
        // those tasks will be lost and requires "确认覆盖"; nothing is changed until then.
        var targetDays = 0;
        var occupiedDays = 0;
        var occupiedItems = 0;
        var start = source.AddDays(1);
        if (start < planner.Today)
        {
            start = planner.Today;
        }

        var monthEnd = new DateOnly(source.Year, source.Month, DateTime.DaysInMonth(source.Year, source.Month));
        for (var date = start; date <= monthEnd; date = date.AddDays(1))
        {
            if (!planner.CanEdit(date))
            {
                continue;
            }

            targetDays++;
            var existingItems = planner.GetDay(date)?.Items;
            if (existingItems is { Count: > 0 })
            {
                occupiedDays++;
                occupiedItems += existingItems.Count;
            }
        }

        if (targetDays == 0)
        {
            await DisplayAlertAsync(
                sourceItems.Count == 0 ? "没有可清空的剩余日期" : "没有可复制的剩余日期",
                "本月剩余日期里没有可处理且未结算的日期。",
                "好");
            return;
        }

        if (sourceItems.Count == 0)
        {
            // Empty source: "复制到剩余天" is deliberately converted into a confirmed
            // clear of every remaining editable date. It never clears earlier dates or
            // future event reminders, and no data changes until the user confirms.
            if (occupiedDays == 0)
            {
                await DisplayAlertAsync(
                    "没有需要清空的任务",
                    $"当天没有任务，本月剩余的 {targetDays} 天也都没有任务，不需要清空。",
                    "好");
                return;
            }

            var clearConfirmed = await DisplayAlertAsync(
                "清空剩余天任务？",
                $"当天没有任务。本月剩余的 {targetDays} 个可处理日期中，有 {occupiedDays} 天已有 {occupiedItems} 项任务。\n\n选择“确认清空”会清空这些剩余天的全部任务，不会修改之前的日期；未来事件提醒不会被清空；清空后不会自动撤销。",
                "确认清空",
                "取消");
            if (!clearConfirmed)
            {
                return;
            }

            var clearResult = AppServices.Run(() => planner.ClearRemainingDaysAfter(source));
            if (!clearResult.Success)
            {
                await DisplayAlertAsync("没有清空", clearResult.Error ?? "未能清空剩余天的任务。", "好");
                Refresh();
                return;
            }

            Refresh();
            await DisplayAlertAsync(
                "已清空剩余天",
                $"已清空 {occupiedDays} 天、共 {occupiedItems} 项任务。本月剩余日期现在都是空白；未来事件提醒没有改变。",
                "好");
            return;
        }

        bool confirmed;
        if (occupiedDays > 0)
        {
            confirmed = await DisplayAlertAsync(
                "目标日期已有任务",
                $"本月剩余的 {targetDays} 个可复制日期中，有 {occupiedDays} 天已有 {occupiedItems} 项任务。\n\n选择“确认覆盖”会先清空这些日期已有的全部任务，再把 {source.Month}月{source.Day}日 的 {sourceItems.Count} 项任务复制到这 {targetDays} 天。\n\n已有任务将丢失；未来事件提醒不会复制；复制后不会自动撤销。",
                "确认覆盖",
                "取消");
        }
        else
        {
            confirmed = await DisplayAlertAsync(
                "确认复制到剩余天？",
                $"把 {source.Month}月{source.Day}日 的 {sourceItems.Count} 项任务复制到本月剩余的 {targetDays} 个空白天（未安排、未结算）。\n\n未来事件提醒不会复制；复制后不会自动撤销。",
                "确认复制",
                "取消");
        }

        if (!confirmed)
        {
            return;
        }

        var result = AppServices.Run(() => planner.CopyDayToRemainingEmptyDays(source, overwriteExisting: true));
        if (!result.Success)
        {
            await DisplayAlertAsync("没有复制", result.Error ?? "本月剩余日期里没有可复制的日期。", "好");
            Refresh();
            return;
        }

        var copiedDays = result.Value;
        Refresh();
        var overwriteNote = occupiedDays > 0
            ? $"已清空 {occupiedDays} 天原有的 {occupiedItems} 项任务，并"
            : "已";
        await DisplayAlertAsync(
            "已复制到剩余天",
            $"{overwriteNote}把这一天的 {sourceItems.Count} 项事项复制到 {copiedDays} 天（本月剩余的日期）。未来事件提醒不会复制。",
            "好");
    }

    private async void OnCopyFromPreviousClicked(object? sender, EventArgs e)
    {
        await CopyAndGoAsync(_selectedDate.AddDays(-1), _selectedDate);
    }

    private async Task CopyAndGoAsync(DateOnly source, DateOnly target)
    {
        var planner = AppServices.Planner;
        AppServices.ProcessDueReviewsSafely();
        var sourceItems = planner.GetItemsForDisplay(source);
        var existingItems = planner.CanEdit(target) ? planner.GetDay(target)?.Items : null;
        var existingCount = existingItems?.Count ?? 0;
        if (sourceItems.Count == 0)
        {
            // Empty source -> "复制为下一天" means clearing the next day, but only after
            // an explicit confirmation that names the exact date and task count.
            if (!planner.CanEdit(target))
            {
                await DisplayAlertAsync("不能清空", "目标日期不在可编辑范围或已经结算，不能清空。", "好");
                return;
            }

            if (existingCount == 0)
            {
                await DisplayAlertAsync(
                    "没有需要清空的任务",
                    $"当天没有任务，下一天（{target.Month}月{target.Day}日）本来也没有任务，不需要清空。",
                    "好");
                return;
            }

            var clearConfirmed = await DisplayAlertAsync(
                "清空下一天任务？",
                $"当天没有任务。下一天（{target.Month}月{target.Day}日）已有 {existingCount} 项任务。\n\n选择“确认清空”会清空下一天的全部任务，不会修改其他日期；未来事件提醒不会被清空；清空后不会自动撤销。",
                "确认清空",
                "取消");
            if (!clearConfirmed)
            {
                return;
            }

            var clearResult = AppServices.Run(() => planner.ClearDay(target));
            if (!clearResult.Success)
            {
                await DisplayAlertAsync("没有清空", clearResult.Error ?? "下一天目前不能清空。", "好");
                Refresh();
                return;
            }

            _selectedDate = target;
            Refresh();
            await PageScroll.ScrollToAsync(0, 0, false);
            await DisplayAlertAsync(
                "已清空下一天",
                $"已清空 {clearResult.Value} 项任务，{target.Month}月{target.Day}日 现在是空白。未来事件提醒没有改变。",
                "好");
            return;
        }

        var overwriteExisting = false;
        if (existingCount > 0)
        {
            var confirmed = await DisplayAlertAsync(
                "目标日期已有任务",
                $"{target.Month}月{target.Day}日 已有 {existingCount} 项任务。\n\n选择“确认覆盖”会先清空这个日期已有的全部任务，再把 {source.Month}月{source.Day}日 的 {sourceItems.Count} 项任务复制进去。\n\n已有任务将丢失；未来事件提醒不会复制。",
                "确认覆盖",
                "取消");
            if (!confirmed)
            {
                return;
            }

            overwriteExisting = true;
        }

        var result = AppServices.Run(() => planner.CopyDay(source, target, overwriteExisting));
        if (!result.Success)
        {
            await DisplayAlertAsync("没有复制", result.Error ?? "目标日期目前不能复制安排。", "好");
            Refresh();
            return;
        }

        _selectedDate = target;
        Refresh();
        await PageScroll.ScrollToAsync(0, 0, false);
        var overwriteNote = overwriteExisting
            ? $"原有 {existingCount} 项任务已清空，并"
            : string.Empty;
        await DisplayAlertAsync(
            "已复制到下一天",
            $"{overwriteNote}已复制 {result.Value} 项安排，开始时间和最多 10 个结束时间也都保留了。点击事项右侧的“编辑”，即可继续修改。",
            "开始修改");
        await PageScroll.ScrollToAsync(0, 0, false);
    }

    private async void OnViewHistoryClicked(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("//history");
    }
}
