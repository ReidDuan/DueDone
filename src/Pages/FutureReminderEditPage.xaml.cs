// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 未来事件提醒新建/编辑页面：日期（动态天数，闰年/大小月校验）、时间轮、标题、间隔分钟和重复次数输入，
// 保存经 Core 校验写入，错误内联显示；取消返回。维护要点：日期/间隔/次数边界以 Core 规则为准。
// ============================================================================
using System.Globalization;
using Rixu.Core;
using Rixu.Services;

namespace Rixu.Pages;

public partial class FutureReminderEditPage : ContentPage
{
    private readonly FutureReminder? _existing;
    private readonly List<int> _years = new();
    private readonly List<int> _months = Enumerable.Range(1, 12).ToList();
    private TimeOnly _time;
    private int _year;
    private int _month;
    private int _day;
    private bool _loading = true;

    public FutureReminderEditPage(FutureReminder? existing)
    {
        _existing = existing;
        InitializeComponent();
        HeaderTitleLabel.Text = existing is null ? "新建未来事件提醒" : "编辑未来事件提醒";

        DateTime initial;
        if (existing is not null)
        {
            initial = existing.RemindAt;
            TitleEntry.Text = existing.Title;
            IntervalEntry.Text = existing.IntervalMinutes.ToString(CultureInfo.InvariantCulture);
            CountStepper.Value = Math.Clamp(existing.RepeatCount, 1, 100);
        }
        else
        {
            var rounded = DateTime.Now.AddMinutes(5);
            initial = new DateTime(rounded.Year, rounded.Month, rounded.Day, rounded.Hour, (rounded.Minute / 5) * 5, 0, DateTimeKind.Unspecified);
            TitleEntry.Text = "未来事件提醒";
            IntervalEntry.Text = "30";
            CountStepper.Value = 1;
        }

        _year = initial.Year;
        _month = initial.Month;
        _day = initial.Day;
        _time = new TimeOnly(initial.Hour, initial.Minute);
        TimeButton.Text = $"{_time:HH:mm}";
        CountLabel.Text = $"{(int)Math.Round(CountStepper.Value)} 次";

        var currentYear = DateTime.Now.Year;
        var years = Enumerable.Range(currentYear, 11).ToList();
        if (!years.Contains(_year))
        {
            years.Insert(0, _year);
        }
        _years.AddRange(years);
        YearPicker.ItemsSource = _years.Select(year => $"{year} 年").ToList();
        MonthPicker.ItemsSource = _months.Select(month => $"{month} 月").ToList();
        YearPicker.SelectedIndex = _years.IndexOf(_year);
        MonthPicker.SelectedIndex = _months.IndexOf(_month);
        RebuildDayPicker(_day);
        _loading = false;
        UpdateTimeHint();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ThemeService.ApplySystemBars();
    }

    private void RebuildDayPicker(int requestedDay)
    {
        var days = DateTime.DaysInMonth(_year, _month);
        var selected = Math.Clamp(requestedDay, 1, days);
        var wasLoading = _loading;
        _loading = true;
        DayPicker.ItemsSource = Enumerable.Range(1, days).Select(day => $"{day} 日").ToList();
        DayPicker.SelectedIndex = selected - 1;
        _day = selected;
        _loading = wasLoading;
    }

    private void OnDatePickerChanged(object? sender, EventArgs e)
    {
        if (_loading)
        {
            return;
        }

        // 日 Picker 变化时必须先用新选中值更新 _day，再刷新时间摘要；
        // 否则会继续用旧 _day 重建列表，导致刚选的日期立刻被重置回原值。
        // 年/月变化仍走下面的路径：保留当前日并按当月实际天数自动校正。
        if (ReferenceEquals(sender, DayPicker))
        {
            if (DayPicker.SelectedIndex >= 0)
            {
                _day = Math.Clamp(DayPicker.SelectedIndex + 1, 1, DateTime.DaysInMonth(_year, _month));
            }

            UpdateTimeHint();
            return;
        }

        if (YearPicker.SelectedIndex >= 0 && YearPicker.SelectedIndex < _years.Count)
        {
            _year = _years[YearPicker.SelectedIndex];
        }

        if (MonthPicker.SelectedIndex >= 0 && MonthPicker.SelectedIndex < _months.Count)
        {
            _month = _months[MonthPicker.SelectedIndex];
        }

        var previousDay = _day;
        RebuildDayPicker(previousDay);
        UpdateTimeHint();
    }

    private async void OnTimeClicked(object? sender, EventArgs e)
    {
        var picked = await TimeWheelPage.PickAsync("选择提醒时间", _time);
        if (picked is TimeOnly selected)
        {
            _time = selected;
            TimeButton.Text = $"{selected:HH:mm}";
            UpdateTimeHint();
        }
    }

    private void UpdateTimeHint()
    {
        TimeHintLabel.Text = $"当前设定的提醒时间：{_year}年{_month}月{_day}日 {_time:HH:mm}";
    }

    private void OnCountChanged(object? sender, ValueChangedEventArgs e)
    {
        if (!_loading)
        {
            CountLabel.Text = $"{(int)Math.Round(e.NewValue)} 次";
        }
    }

    private void ShowError(string message)
    {
        ErrorLabel.Text = message;
        ErrorBorder.IsVisible = true;
        SemanticScreenReader.Announce(message);
    }

    private async void OnCancelClicked(object? sender, EventArgs e)
    {
        await Navigation.PopAsync();
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        ErrorBorder.IsVisible = false;
        if (!int.TryParse(IntervalEntry.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var intervalMinutes))
        {
            ShowError("间隔分钟请输入 0 到 10080 的整数。");
            return;
        }

        var repeatCount = (int)Math.Round(CountStepper.Value);
        var remindAt = new DateTime(_year, _month, _day, _time.Hour, _time.Minute, 0, DateTimeKind.Unspecified);
        var title = TitleEntry.Text ?? string.Empty;
        var planner = AppServices.Planner;
        OperationResult result = _existing is null
            ? AppServices.Run(() => planner.AddFutureReminder(title, remindAt, intervalMinutes, repeatCount))
            : AppServices.Run(() => planner.UpdateFutureReminder(_existing.Id, title, remindAt, intervalMinutes, repeatCount));
        if (!result.Success)
        {
            ShowError(result.Error ?? "保存失败，请检查输入。");
            return;
        }

        await Navigation.PopAsync();
    }
}
