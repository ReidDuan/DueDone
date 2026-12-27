// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 「今日」页面控制器（应用最复杂页面）：维护 _selectedDate、当日事项/完成状态/结算卡片/进度摘要；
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

        // Most refreshes happen when returning to this tab or on a timer tick while nothing
        // changed. Building a small signature avoids rebuilding all cards and handlers in
        // that case, which keeps tab switches and scrolling smooth even with many items.
        var signature = BuildRenderSignature(planner, date, today, items, editable, finalized);
        RefreshNotificationBanner();
        if (string.Equals(signature, _lastRenderSignature, StringComparison.Ordinal))
        {
            return;
        }
        _lastRenderSignature = signature;

        DayTitleLabel.Text = $"{date.Month}月{date.Day}日";
        DayBadgeLabel.Text = UiKit.RelativeDayName(date, today);
        DaySubLabel.Text = $"{UiKit.WeekdayZh(date.DayOfWeek)} · {date.Year}年";
        HorizonBadgeLabel.Text = $"{planner.Data.Settings.PlanningHorizonDays} 天计划";

        var offset = Math.Max(0, date.DayNumber - today.DayNumber);
        RangeLabel.Text = $"可安排第 {offset + 1} / {planner.Data.Settings.PlanningHorizonDays} 天";
        PrevButton.IsEnabled = date > today;
        PrevButton.Opacity = PrevButton.IsEnabled ? 1 : 0.35;
        NextButton.IsEnabled = date < planner.HorizonEnd;
        NextButton.Opacity = NextButton.IsEnabled ? 1 : 0.35;

        RefreshCopyButtons(date);
        RefreshSummary(date, items, finalized);
        RefreshFinalized(review);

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

    private string BuildRenderSignature(
        PlanService planner,
        DateOnly date,
        DateOnly today,
        IReadOnlyList<PlanItem> items,
        bool editable,
        bool finalized)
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
        return signature.ToString();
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
        var horizon = AppServices.Planner.Data.Settings.PlanningHorizonDays;

        if (total == 0)
        {
            SummaryTitleLabel.Text = "这一天还没有安排";
            SummaryDetailLabel.Text = $"当前可安排未来 {horizon} 天 · 给这一天定个轻松的节奏";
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

        for (var date = start; date <= planner.HorizonEnd; date = date.AddDays(1))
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
