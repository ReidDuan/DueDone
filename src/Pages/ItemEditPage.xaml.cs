// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 新增/编辑单项事项页面：标题、是否设置时间、开始时间选择（TimeWheelPage）、最多10个结束时间行（DeadlineEditor），
// 保存调用 PlanService.AddItem/UpdateItem，删除调用 DeleteItem，并处理取消/返回和错误显示。
// 维护要点：校验主要复用 Core；结束时间列表的增删/排序/上限与旧 End 兼容由 Core 保障。
// ============================================================================
using Rixu.Core;
using Rixu.Services;

namespace Rixu.Pages;

public partial class ItemEditPage : ContentPage
{
    private sealed class DeadlineEditor
    {
        public TimeOnly Time { get; set; }
        public Button ValueButton { get; init; } = null!;
        public Grid Row { get; init; } = null!;
        public Button RemoveButton { get; init; } = null!;
    }

    private readonly DateOnly _date;
    private readonly PlanItem? _existing;
    private readonly List<DeadlineEditor> _deadlineEditors = new();
    private TimeOnly _startTime;
    private bool _initializing = true;

    public bool Saved { get; private set; }

    public ItemEditPage(DateOnly date, PlanItem? existing)
    {
        _date = date;
        _existing = existing;
        InitializeComponent();

        var planner = AppServices.Planner;
        HeaderTitleLabel.Text = existing is null ? "添加事项" : "编辑事项";
        SaveButton.Text = existing is null ? "保存安排" : "保存修改";
        DeleteButton.IsVisible = existing is not null;
        DateHeadingLabel.Text = $"{date.Month}月{date.Day}日 {UiKit.RelativeDayName(date, planner.Today)}";
        DateSubheadingLabel.Text = $"{date.Year}年 · {UiKit.WeekdayZh(date.DayOfWeek)}";
        TitleEntry.Text = existing?.Title ?? string.Empty;

        var suggestedStart = SuggestInitialStart(date, planner.Today, planner.Now);
        _startTime = existing?.Start ?? suggestedStart;
        StartSwitch.IsToggled = existing?.Start is not null;

        if (existing?.Deadlines is not null)
        {
            foreach (var deadline in existing.Deadlines)
            {
                AddDeadlineRow(deadline);
            }
        }

        StartSwitch.Toggled += OnTimeSwitchToggled;

        RuleTipLabel.Text = "时间都可选。若设了开始时间，它不能晚于任一结束时间。";
        _initializing = false;
        UpdateTimeVisibility();
        UpdateDeadlineUi();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ThemeService.ApplySystemBars();
    }

    private static TimeOnly NextRoundedStart(DateTime now)
    {
        var currentMinutes = now.Hour * 60 + now.Minute;
        if (currentMinutes >= 23 * 60 + 54)
        {
            return new TimeOnly(23, 55);
        }

        var rounded = ((currentMinutes + 29) / 30) * 30;
        rounded = Math.Clamp(rounded, currentMinutes + 1, 23 * 60 + 55);
        return TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(rounded));
    }

    private static TimeOnly SuggestInitialStart(DateOnly date, DateOnly today, DateTime now)
    {
        return date == today ? NextRoundedStart(now) : new TimeOnly(9, 0);
    }

    private void OnTimeSwitchToggled(object? sender, ToggledEventArgs e)
    {
        if (_initializing)
        {
            return;
        }

        UpdateTimeVisibility();
    }

    private void UpdateTimeVisibility()
    {
        StartTimeButton.IsVisible = StartSwitch.IsToggled;
        StartTimeButton.Text = $"{_startTime:HH:mm}";

        StartHintLabel.Text = StartSwitch.IsToggled ? $"当天 {_startTime:HH:mm} 开始" : "默认：随时开始";
        StartHintLabel.TextColor = Palette.Muted;

        var hasEarlierDeadline = StartSwitch.IsToggled && _deadlineEditors.Any(editor => editor.Time < _startTime);
        if (hasEarlierDeadline)
        {
            RuleTipLabel.Text = "有结束时间早于开始时间，请调整后再保存。";
            RuleTipLabel.TextColor = Palette.Danger;
        }
        else
        {
            RuleTipLabel.Text = "时间都可选。若设了开始时间，它不能晚于任一结束时间。";
            RuleTipLabel.TextColor = Palette.Subtle;
        }
    }

    private void AddDeadlineRow(TimeOnly time)
    {
        var valueButton = new Button
        {
            Text = $"{time:HH:mm}",
            Style = (Style)Application.Current!.Resources["TimeFieldButton"],
            HorizontalOptions = LayoutOptions.Fill,
            TextColor = Palette.Ink
        };
        var remove = new Button
        {
            Text = "移除",
            Style = (Style)Application.Current!.Resources["DangerButton"],
            FontSize = 13,
            Padding = new Thickness(12, 6),
            MinimumHeightRequest = 48,
            MinimumWidthRequest = 48
        };

        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };
        row.Add(valueButton, 0, 0);
        row.Add(remove, 1, 0);

        var editor = new DeadlineEditor
        {
            Time = time,
            ValueButton = valueButton,
            Row = row,
            RemoveButton = remove
        };

        valueButton.Clicked += async (_, _) =>
        {
            var picked = await TimeWheelPage.PickAsync("选择结束时间", editor.Time);
            if (picked is TimeOnly selected)
            {
                editor.Time = selected;
                editor.ValueButton.Text = $"{selected:HH:mm}";
                UpdateTimeVisibility();
            }
        };

        remove.Clicked += (_, _) =>
        {
            DeadlinesList.Children.Remove(row);
            _deadlineEditors.Remove(editor);
            UpdateDeadlineUi();
            UpdateTimeVisibility();
        };

        _deadlineEditors.Add(editor);
        DeadlinesList.Children.Add(row);
    }

    private void UpdateDeadlineUi()
    {
        var count = _deadlineEditors.Count;
        DeadlineCountLabel.Text = $"{count} / 10";
        DeadlineCountLabel.TextColor = count >= 10 ? Palette.WarmText : Palette.AccentDark;
        NoDeadlineLabel.IsVisible = count == 0;
        AddDeadlineButton.IsEnabled = count < 10;
        AddDeadlineButton.Opacity = count < 10 ? 1 : 0.5;
        AddDeadlineButton.Text = count >= 10 ? "已达上限（10 / 10）" : "＋ 添加结束时间";

        for (var i = 0; i < count; i++)
        {
            var editor = _deadlineEditors[i];
            editor.ValueButton.Text = $"{editor.Time:HH:mm}";
            SemanticProperties.SetDescription(editor.ValueButton, $"第 {i + 1} 个结束时间，当前 {editor.Time:HH:mm}，点击选择时间");
            SemanticProperties.SetDescription(editor.RemoveButton, $"移除第 {i + 1} 个结束时间");
        }
    }

    private TimeOnly SuggestNextDeadline()
    {
        var candidates = new List<TimeOnly>();
        if (StartSwitch.IsToggled)
        {
            candidates.Add(_startTime);
        }

        candidates.AddRange(_deadlineEditors.Select(editor => editor.Time));

        var latest = candidates.Count > 0 ? candidates.Max() : TimeOnly.MinValue;
        if (latest == TimeOnly.MinValue)
        {
            latest = _date == AppServices.Planner.Today
                ? NextRoundedStart(AppServices.Planner.Now)
                : new TimeOnly(17, 0);
        }

        var next = latest.AddHours(1);
        if (next <= latest || next > new TimeOnly(23, 59))
        {
            next = latest < new TimeOnly(23, 59)
                ? latest.AddMinutes(1)
                : new TimeOnly(23, 58);
        }

        return next;
    }

    private void OnAddDeadlineClicked(object? sender, EventArgs e)
    {
        if (_deadlineEditors.Count >= 10)
        {
            return;
        }

        AddDeadlineRow(SuggestNextDeadline());
        UpdateDeadlineUi();
        UpdateTimeVisibility();
    }

    private async void OnStartTimeClicked(object? sender, EventArgs e)
    {
        var picked = await TimeWheelPage.PickAsync("选择开始时间", _startTime);
        if (picked is TimeOnly selected)
        {
            _startTime = selected;
            UpdateTimeVisibility();
        }
    }

    private void ShowError(string message)
    {
        ErrorLabel.Text = message;
        ErrorBorder.IsVisible = true;
        SemanticScreenReader.Announce(message);
    }

    private void HideError()
    {
        ErrorBorder.IsVisible = false;
        ErrorLabel.Text = string.Empty;
    }

    private async void OnCancelClicked(object? sender, EventArgs e)
    {
        await Navigation.PopAsync();
    }

    private async void OnTitleCompleted(object? sender, EventArgs e)
    {
        await SaveAsync();
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        await SaveAsync();
    }

    private async Task SaveAsync()
    {
        HideError();
        var planner = AppServices.Planner;
        AppServices.ProcessDueReviewsSafely();

        var title = TitleEntry.Text?.Trim() ?? string.Empty;
        TimeOnly? start = StartSwitch.IsToggled ? _startTime : null;
        var deadlines = _deadlineEditors.Select(editor => editor.Time).ToList();

        OperationResult result;
        if (_existing is null)
        {
            var added = AppServices.Run(() => planner.AddItem(_date, title, start, deadlines));
            result = added;
        }
        else
        {
            result = AppServices.Run(() => planner.UpdateItem(_date, _existing.Id, title, start, deadlines));
        }

        if (!result.Success)
        {
            ShowError(result.Error ?? "保存失败，请检查输入。");
            await EditorScroll.ScrollToAsync(ErrorBorder, ScrollToPosition.Center, false);
            return;
        }

        if (_existing is not null)
        {
            AppServices.CancelTaskAlert(_date, _existing.Id);
        }

        Saved = true;
        await Navigation.PopAsync();
    }

    private async void OnDeleteClicked(object? sender, EventArgs e)
    {
        if (_existing is null)
        {
            return;
        }

        var confirmed = await DisplayAlertAsync(
            "删除这件事？",
            $"“{_existing.Title}”将从这一天移除，删除后不能恢复。",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        var result = AppServices.Run(() => AppServices.Planner.DeleteItem(_date, _existing.Id));
        if (!result.Success)
        {
            ShowError(result.Error ?? "删除失败。");
            return;
        }

        AppServices.CancelTaskAlert(_date, _existing.Id);
        Saved = true;
        await Navigation.PopAsync();
    }
}
