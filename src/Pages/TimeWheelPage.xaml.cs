// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 时间选择轮页面：单例复用小时/分钟两个滚动轮与标签，TaskCompletionSource 返回 TimeOnly?；
// OnAppearing 滚动选中并设置 _closed/_result，OnDisappearing 取消并重置，支持滚动吸附与确认/取消。
// 维护要点：避免重复创建控件；每次打开必须重置关闭状态/结果，连续取消后再次打开仍可使用。
// ============================================================================
using Rixu.Services;

namespace Rixu.Pages;

public partial class TimeWheelPage : ContentPage
{
    private const int ItemHeight = 64;
    private const int WheelHeight = 320;
    private readonly List<Label> _hourLabels = new();
    private readonly List<Label> _minuteLabels = new();
    private TaskCompletionSource<TimeOnly?> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<bool> _closed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TimeWheelPage? _shared;
    private bool _inUse;

    private int _hour;
    private int _minute;
    private bool _initialized;
    private bool _suppressScroll;
    private bool _completed;
    private CancellationTokenSource? _hourSnapCts;
    private CancellationTokenSource? _minuteSnapCts;

    public TimeWheelPage(string title, TimeOnly initial)
    {
        InitializeComponent();
        BuildWheels();
        Prepare(title, initial);
    }

    private void Prepare(string title, TimeOnly initial)
    {
        _completed = false;
        _result = new TaskCompletionSource<TimeOnly?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _initialized = false;
        _suppressScroll = false;
        _hourSnapCts?.Cancel();
        _minuteSnapCts?.Cancel();
        _hourSnapCts = null;
        _minuteSnapCts = null;
        _hour = initial.Hour;
        _minute = initial.Minute;

        TitleLabel.Text = title;
        UpdateWheelAppearance(_hourLabels, _hour);
        UpdateWheelAppearance(_minuteLabels, _minute);
        UpdateSummary();
    }

    /// <summary>Shows the alarm-style numeric wheels and returns the chosen minute, or null when cancelled.</summary>
    public static async Task<TimeOnly?> PickAsync(string title, TimeOnly initial)
    {
        // The 24+60 wheel labels are costly to allocate. Keep the page's visual tree
        // after the first pick and only reset its values, so subsequent time pickers
        // open without rebuilding 84 labels before the navigation animation.
        var page = _shared;
        if (page is null || page._inUse)
        {
            page = new TimeWheelPage(title, initial);
            _shared ??= page;
        }
        else
        {
            page.Prepare(title, initial);
        }

        page._inUse = true;
        await Shell.Current.Navigation.PushAsync(page, true);
        var picked = await page._result.Task;
        await page._closed.Task;
        page._inUse = false;
        return picked;
    }

    private void BuildWheels()
    {
        for (var hour = 0; hour < 24; hour++)
        {
            var label = CreateWheelLabel(hour);
            _hourLabels.Add(label);
            HourList.Children.Add(label);
        }

        for (var minute = 0; minute < 60; minute++)
        {
            var label = CreateWheelLabel(minute);
            _minuteLabels.Add(label);
            MinuteList.Children.Add(label);
        }
    }

    private static Label CreateWheelLabel(int value)
    {
        return new Label
        {
            Text = value.ToString("00"),
            HeightRequest = ItemHeight,
            FontSize = 22,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        await Task.Delay(60);
        await ScrollToSelectedAsync(false);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (!_completed)
        {
            _completed = true;
            _result.TrySetResult(null);
        }
        _closed.TrySetResult(true);
    }

    private async Task ScrollToSelectedAsync(bool animated)
    {
        _suppressScroll = true;
        try
        {
            await HourScroll.ScrollToAsync(0, _hour * ItemHeight, animated);
            await MinuteScroll.ScrollToAsync(0, _minute * ItemHeight, animated);
        }
        finally
        {
            _suppressScroll = false;
        }
    }

    private static void UpdateWheelAppearance(List<Label> labels, int selectedIndex)
    {
        for (var i = 0; i < labels.Count; i++)
        {
            var label = labels[i];
            var selected = i == selectedIndex;
            var distance = Math.Abs(i - selectedIndex);
            label.FontSize = selected ? 32 : 22;
            label.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
            label.TextColor = selected ? Palette.Ink : Palette.Subtle;
            label.Opacity = selected ? 1 : (distance == 1 ? 0.58 : 0.3);
        }
    }

    private void UpdateSummary()
    {
        var text = $"{_hour:00}:{_minute:00}";
        SelectionSummaryLabel.Text = text;
        SemanticProperties.SetDescription(SelectionSummaryLabel, $"已选择 {_hour} 时 {_minute} 分");
    }

    private async void OnWheelScrolled(object? sender, ScrolledEventArgs e)
    {
        if (_suppressScroll || _completed)
        {
            return;
        }

        var isHour = ReferenceEquals(sender, HourScroll);
        var scroll = isHour ? HourScroll : MinuteScroll;
        var index = (int)Math.Round(e.ScrollY / ItemHeight);
        index = Math.Clamp(index, 0, isHour ? 23 : 59);
        if (isHour)
        {
            _hour = index;
            UpdateWheelAppearance(_hourLabels, _hour);
        }
        else
        {
            _minute = index;
            UpdateWheelAppearance(_minuteLabels, _minute);
        }

        UpdateSummary();

        if (isHour)
        {
            _hourSnapCts?.Cancel();
            _hourSnapCts = new CancellationTokenSource();
            await SnapAfterDelayAsync(scroll, index, _hourSnapCts.Token);
        }
        else
        {
            _minuteSnapCts?.Cancel();
            _minuteSnapCts = new CancellationTokenSource();
            await SnapAfterDelayAsync(scroll, index, _minuteSnapCts.Token);
        }
    }

    private async Task SnapAfterDelayAsync(ScrollView scroll, int index, CancellationToken token)
    {
        try
        {
            await Task.Delay(150, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_completed)
        {
            return;
        }

        _suppressScroll = true;
        try
        {
            await scroll.ScrollToAsync(0, index * ItemHeight, false);
            await Task.Delay(40, token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _suppressScroll = false;
        }
    }

    private async void OnCancelClicked(object? sender, EventArgs e)
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        _result.TrySetResult(null);
        await Navigation.PopAsync();
    }

    private async void OnConfirmClicked(object? sender, EventArgs e)
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        _result.TrySetResult(new TimeOnly(_hour, _minute));
        await Navigation.PopAsync();
    }
}
