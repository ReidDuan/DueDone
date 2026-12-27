// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 未来事件提醒列表页面：展示独立于每日事项的 FutureReminder 列表（标题/时间/间隔/次数/下次提醒），
// 支持新增（跳转 FutureReminderEditPage）、删除（Core 校验）、返回；OnAppearing 刷新。
// 维护要点：列表数据由 PlanService 的 FutureReminder 接口维护，页面不直接改 JSON。
// ============================================================================
using Rixu.Core;
using Rixu.Services;

namespace Rixu.Pages;

public partial class FutureRemindersPage : ContentPage
{
    private string? _lastRenderSignature;

    public FutureRemindersPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ThemeService.ApplySystemBars();
        Refresh();
    }

    private void Refresh()
    {
        var reminders = AppServices.Planner.GetFutureReminders();
        var now = AppServices.Planner.Now;
        var signature = $"{now:yyyy-MM-dd HH:mm}|" + string.Join("|", reminders.Select(reminder =>
            $"{reminder.Id}:{reminder.Title}:{reminder.RemindAt.Ticks}:{reminder.IntervalMinutes}:{reminder.RepeatCount}"));
        if (string.Equals(signature, _lastRenderSignature, StringComparison.Ordinal))
        {
            return;
        }
        _lastRenderSignature = signature;
        EmptyLabel.IsVisible = reminders.Count == 0;
        CardsContainer.Children.Clear();
        foreach (var reminder in reminders)
        {
            CardsContainer.Children.Add(BuildCard(reminder));
        }
    }

    private View BuildCard(FutureReminder reminder)
    {
        var now = AppServices.Planner.Now;
        var occurrences = Enumerable.Range(0, reminder.RepeatCount)
            .Select(index => reminder.RemindAt.AddMinutes((long)reminder.IntervalMinutes * index))
            .ToList();
        var next = occurrences.FirstOrDefault(value => value > now);
        var status = next == default
            ? $"已结束 · 首次 {reminder.RemindAt:yyyy-MM-dd HH:mm}"
            : reminder.RemindAt > now
                ? $"首次提醒：{reminder.RemindAt:yyyy年M月d日 HH:mm}"
                : $"进行中 · 下次提醒：{next:yyyy年M月d日 HH:mm}";
        var repeat = reminder.RepeatCount > 1
            ? $"每 {reminder.IntervalMinutes} 分钟提醒一次，共 {reminder.RepeatCount} 次"
            : "仅提醒 1 次";

        var content = new VerticalStackLayout { Spacing = 8 };
        content.Children.Add(UiKit.Text(reminder.Title, 17, Palette.Ink, true));
        content.Children.Add(UiKit.Text(status, 13, Palette.AccentDark, true));
        content.Children.Add(UiKit.Text(repeat, 12, Palette.Muted));

        var row = new HorizontalStackLayout { Spacing = 8 };
        var edit = UiKit.Button("编辑", "SecondaryButton");
        edit.FontSize = 13;
        edit.Padding = new Thickness(18, 6);
        edit.Clicked += async (_, _) => await Navigation.PushAsync(new FutureReminderEditPage(reminder), true);
        var delete = UiKit.Button("删除", "GhostButton");
        delete.FontSize = 13;
        delete.TextColor = Palette.Danger;
        delete.Clicked += async (_, _) =>
        {
            var confirmed = await DisplayAlertAsync("删除这个未来提醒？", $"“{reminder.Title}”将不再提醒，且不能恢复。", "删除", "取消");
            if (!confirmed)
            {
                return;
            }

            var result = AppServices.Run(() => AppServices.Planner.DeleteFutureReminder(reminder.Id));
            if (!result.Success)
            {
                await DisplayAlertAsync("删除失败", result.Error ?? "请再试一次。", "好");
                return;
            }

            Refresh();
        };
        row.Children.Add(edit);
        row.Children.Add(delete);
        content.Children.Add(row);

        var card = UiKit.Card(content, new Thickness(16));
        card.AutomationId = $"future_reminder_{reminder.Id}";
        return card;
    }

    private async void OnNewClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new FutureReminderEditPage(null), true);
    }

    private async void OnBackClicked(object? sender, EventArgs e)
    {
        await Navigation.PopAsync();
    }
}
