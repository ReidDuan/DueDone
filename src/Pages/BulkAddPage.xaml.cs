// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 批量文本添加页面：输入多行文本并调用 BulkTextParser/PlanService 批量接口，实时校验显示行号错误，
// 全部合法才允许提交，成功后返回目标日期；支持清空、取消。维护要点：保持整批原子性，不在页面自行拆分写入。
// ============================================================================
using Rixu.Core;
using Rixu.Services;

namespace Rixu.Pages;

public partial class BulkAddPage : ContentPage
{
    private readonly DateOnly _date;
    private bool _saving;

    public BulkAddPage(DateOnly date)
    {
        _date = date;
        InitializeComponent();
        DateLabel.Text = $"添加到：{date.Month}月{date.Day}日 {UiKit.WeekdayZh(date.DayOfWeek)}（{date.Year}年）";
        ExamplesLabel.Text = BulkItemTextParser.SyntaxHelp;
        UpdateValidation();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ThemeService.ApplySystemBars();
    }

    private void OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        UpdateValidation();
    }

    private bool UpdateValidation()
    {
        var text = BulkEditor.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            ValidationBorder.BackgroundColor = Palette.WarmSoft;
            ValidationLabel.TextColor = Palette.WarmText;
            ValidationLabel.Text = "还没有输入。每行写一条事项；上方示例可直接照着写。";
            AddButton.IsEnabled = false;
            AddButton.Opacity = 0.5;
            return false;
        }

        var result = PlanService.ParseBulkText(text);
        if (result.Issues.Count > 0)
        {
            ValidationBorder.BackgroundColor = Palette.DangerSoft;
            ValidationLabel.TextColor = Palette.Danger;
            var lines = result.Issues.Take(8).Select(issue => $"第 {issue.LineNumber} 行：{issue.Message}");
            ValidationLabel.Text = string.Join("\n", lines)
                                   + (result.Issues.Count > 8 ? $"\n…还有 {result.Issues.Count - 8} 处错误，请修正后再试。" : "");
            AddButton.IsEnabled = false;
            AddButton.Opacity = 0.5;
            return false;
        }

        ValidationBorder.BackgroundColor = Palette.AccentSoft;
        ValidationLabel.TextColor = Palette.AccentDark;
        ValidationLabel.Text = $"格式正确：共 {result.Items.Count} 条事项，全部通过时间约束校验。点“校验并全部添加”会一次性加入这一天。";
        AddButton.IsEnabled = true;
        AddButton.Opacity = 1;
        return true;
    }

    private void OnClearClicked(object? sender, EventArgs e)
    {
        BulkEditor.Text = string.Empty;
    }

    private async void OnCancelClicked(object? sender, EventArgs e)
    {
        await Navigation.PopAsync();
    }

    private async void OnAddClicked(object? sender, EventArgs e)
    {
        if (_saving || !UpdateValidation())
        {
            return;
        }

        _saving = true;
        AddButton.IsEnabled = false;
        try
        {
            var parsed = PlanService.ParseBulkText(BulkEditor.Text);
            var count = parsed.Items.Count;
            var result = AppServices.Run(() => AppServices.Planner.AddItemsFromText(_date, BulkEditor.Text));
            if (!result.Success)
            {
                ValidationBorder.BackgroundColor = Palette.DangerSoft;
                ValidationLabel.TextColor = Palette.Danger;
                ValidationLabel.Text = result.Error ?? "添加失败，请检查输入。";
                return;
            }

            await DisplayAlertAsync("已批量添加", $"已将 {count} 条事项添加到 {_date.Month}月{_date.Day}日。", "好");
            await Navigation.PopAsync();
        }
        finally
        {
            _saving = false;
            AddButton.IsEnabled = true;
            AddButton.Opacity = 1;
        }
    }
}
