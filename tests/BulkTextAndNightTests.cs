using Rixu.Core;

namespace Rixu.Tests;

internal static class BulkTextAndNightTests
{
    public static void BulkText_ParseExamples_ForwardSlashAndEndTimeLists()
    {
        const string text = """
            写周报 / 开始=09:00 / 结束=10:30,12:00,13:00
            买牛奶
            晨会 / 开始=08:30 / 结束=09:00
            提交报告 / 结束=18:00
            整理房间 / 开始=14:00 / 结束=15:30,16:30
            买苹果／开始＝10:00／结束＝11:00，12:00
            """;
        var result = PlanService.ParseBulkText(text);
        Check.Equal(0, result.Issues.Count);
        Check.Equal(6, result.Items.Count);

        var report = result.Items[0];
        Check.Equal(1, report.LineNumber);
        Check.Equal("写周报", report.Title);
        Check.Equal(new TimeOnly(9, 0), report.Start);
        Check.SequenceEqual(new[] { new TimeOnly(10, 30), new TimeOnly(12, 0), new TimeOnly(13, 0) }, report.EndTimes);

        var milk = result.Items[1];
        Check.Equal("买牛奶", milk.Title);
        Check.Null(milk.Start);
        Check.Equal(0, milk.EndTimes.Count);
        Check.Equal("晨会", result.Items[2].Title);
        Check.Equal(new TimeOnly(8, 30), result.Items[2].Start);
        Check.SequenceEqual(new[] { new TimeOnly(9, 0) }, result.Items[2].EndTimes);
        Check.Equal("提交报告", result.Items[3].Title);
        Check.SequenceEqual(new[] { new TimeOnly(18, 0) }, result.Items[3].EndTimes);
        Check.Equal("整理房间", result.Items[4].Title);
        Check.Equal(new TimeOnly(14, 0), result.Items[4].Start);
        Check.SequenceEqual(new[] { new TimeOnly(15, 30), new TimeOnly(16, 30) }, result.Items[4].EndTimes);
        Check.Equal("买苹果", result.Items[5].Title);
        Check.Equal(new TimeOnly(10, 0), result.Items[5].Start);
        Check.SequenceEqual(new[] { new TimeOnly(11, 0), new TimeOnly(12, 0) }, result.Items[5].EndTimes);
    }

    public static void BulkText_ParseReportsLineNumberedErrors()
    {
        var badTime = PlanService.ParseBulkText("写周报 / 开始=9:00");
        Check.Equal(1, badTime.Issues.Single().LineNumber);
        Check.Contains("格式不正确", badTime.Issues.Single().Message);
        Check.Equal(0, badTime.Items.Count);

        var legacyBackslash = PlanService.ParseBulkText("写周报 \\ 开始=09:00 \\ 结束=10:30");
        Check.Contains("使用斜杠 /", legacyBackslash.Issues.Single().Message);
        Check.Equal(0, legacyBackslash.Items.Count);

        var legacyPipe = PlanService.ParseBulkText("写周报 | 开始=09:00 | 结束=10:30");
        Check.Contains("使用斜杠 /", legacyPipe.Issues.Single().Message);
        Check.Equal(0, legacyPipe.Items.Count);

        var missingEquals = PlanService.ParseBulkText("买牛奶 / 开始 09:00");
        Check.Contains("缺少“=”", missingEquals.Issues.Single().Message);
        Check.Contains("第 1 行", $"第 {missingEquals.Issues.Single().LineNumber} 行");

        var unknownKey = PlanService.ParseBulkText("写周报 / 期限=09:00");
        Check.Contains("无法识别字段", unknownKey.Issues.Single().Message);

        var duplicateKey = PlanService.ParseBulkText("写周报 / 开始=09:00 / 开始=10:00");
        Check.Contains("只能写一次", duplicateKey.Issues.Single().Message);

        var emptyTitle = PlanService.ParseBulkText("/ 开始=09:00");
        Check.Contains("标题不能为空", emptyTitle.Issues.Single().Message);

        var emptyField = PlanService.ParseBulkText("写周报 / 开始=09:00 / ");
        Check.Contains("空的字段", emptyField.Issues.Single().Message);

        var invalidEnd = PlanService.ParseBulkText("写周报 / 开始=09:00 / 结束=10:30，bad");
        Check.Contains("格式不正确", invalidEnd.Issues.Single().Message);

        var endBeforeStart = PlanService.ParseBulkText("写周报 / 开始=10:00 / 结束=09:00,11:00");
        Check.Contains("结束时间不能早于开始时间", endBeforeStart.Issues.Single().Message);

        var duplicateEndTimes = PlanService.ParseBulkText("写周报 / 结束=12:00,12:00");
        Check.Contains("结束时间不能重复", duplicateEndTimes.Issues.Single().Message);

        var elevenEndTimes = PlanService.ParseBulkText(
            "写周报 / 结束=08:00,09:00,10:00,11:00,12:00,13:00,14:00,15:00,16:00,17:00,18:00");
        Check.Contains("最多只能设置 10 个结束时间", elevenEndTimes.Issues.Single().Message);

        var mixed = PlanService.ParseBulkText("有效的一行\n无效的一行 / 开始=25:99\n另一条有效 / 结束=18:00");
        Check.Equal(2, mixed.Items.Count);
        Check.Equal(1, mixed.Issues.Count);
        Check.Equal(2, mixed.Issues.Single().LineNumber);
    }

    public static void BulkText_AddItems_IsAllOrNothing_AndPersistsAllFields()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = service.Today;
        using (fixture.Temp)
        {
            var failed = service.AddItemsFromText(today, "有效的一行\n坏的一行 / 开始=10:00 / 结束=09:00");
            Check.Fails(failed, "第 2 行");
            Check.Null(service.GetDay(today), "Any invalid line must prevent the entire batch from being added.");
            Check.False(File.Exists(fixture.FilePath));
        }

        using var second = new ServiceFixture(TestTime.At(0, 8, 0));
        var valid = """
            写周报 / 开始=09:00 / 结束=10:30,12:00,13:00
            买牛奶
            提交报告 / 开始=16:00 / 结束=18:00
            """;
        var count = Check.OkValue(second.Service.AddItemsFromText(second.Service.Today, valid));
        Check.Equal(3, count);
        var items = second.Service.GetDay(second.Service.Today)!.Items;
        Check.Equal(3, items.Count);
        Check.Equal(3, items.Select(item => item.Id).Distinct().Count());
        Check.SequenceEqual(new[] { "写周报", "买牛奶", "提交报告" }, items.Select(item => item.Title));
        Check.Null(items[0].End, "New items no longer use the removed single End field.");
        Check.SequenceEqual(new[] { new TimeOnly(10, 30), new TimeOnly(12, 0), new TimeOnly(13, 0) }, items[0].Deadlines);
        Check.Equal(new TimeOnly(9, 0), items[0].Start);
        Check.Equal(0, items[1].Deadlines.Count);
        Check.Equal(new TimeOnly(16, 0), items[2].Start);
        Check.SequenceEqual(new[] { new TimeOnly(18, 0) }, items[2].Deadlines);
        Check.False(items.Any(item => item.IsCompleted));
        Check.True(File.Exists(second.FilePath));

        var reloaded = second.ReloadService();
        Check.Equal(3, reloaded.GetDay(reloaded.Today)!.Items.Count);
        Check.Equal("买牛奶", reloaded.GetDay(reloaded.Today)!.Items[1].Title);

        var empty = second.Service.AddItemsFromText(second.Service.Today, "  \n ");
        Check.Fails(empty, "没有可添加");
        Check.Equal(3, second.Service.GetDay(second.Service.Today)!.Items.Count);
    }

    public static void UiStyle_Night_NormalizesPersists_AndHasDisplayName()
    {
        using var fixture = new ServiceFixture();
        Check.Equal(UiStyleIds.Night, UiStyleIds.Normalize("night"));
        Check.Equal(UiStyleIds.Night, UiStyleIds.Normalize("NIGHT"));
        Check.Equal("夜幕", UiStyleIds.DisplayName(UiStyleIds.Night));
        Check.Equal("夜幕", UiStyleIds.DisplayName("night"));
        Check.Ok(fixture.Service.UpdateUiStyle(UiStyleIds.Night));
        Check.Equal(UiStyleIds.Night, fixture.ReloadService().Data.Settings.UiStyle);
    }
}
