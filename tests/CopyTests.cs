using Rixu.Core;

namespace Rixu.Tests;

internal static class CopyTests
{
    public static void CopyDay_FromSettledPast_ClonesContentWithNewIdsAndResetCompletion()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var sourceDay = service.Today;
        var targetDay = sourceDay.AddDays(1);
        var timedSource = Check.OkValue(
            service.AddItem(sourceDay, "过去定时", new TimeOnly(8, 30), new TimeOnly(9, 0)));
        var untimedSource = Check.OkValue(service.AddItem(sourceDay, "过去无时间"));
        Check.Ok(service.ToggleItem(sourceDay, timedSource.Id));
        Check.Ok(service.ToggleItem(sourceDay, untimedSource.Id));

        fixture.Clock.Value = TestTime.At(1, 0, 0);
        Check.Single(service.ProcessDueReviews());
        fixture.Clock.Value = TestTime.At(1, 8, 0);
        Check.True(service.IsFinalized(sourceDay), "The source must be a settled past day for this test.");
        Check.False(service.IsWithinPlanningRange(sourceDay));
        Check.Null(service.GetReview(targetDay));

        var copiedCount = Check.OkValue(service.CopyDay(sourceDay, targetDay));
        Check.Equal(2, copiedCount);

        var sourceIds = service.GetDay(sourceDay)!.Items.Select(item => item.Id).ToHashSet();
        var targetItems = service.GetDay(targetDay)!.Items;
        Check.Equal(2, targetItems.Count);
        Check.SequenceEqual(new[] { "过去定时", "过去无时间" }, targetItems.Select(item => item.Title));

        foreach (var copy in targetItems)
        {
            Check.False(sourceIds.Contains(copy.Id), "Every copied item must receive a new Id.");
            Check.True(Guid.TryParseExact(copy.Id, "N", out _), "Copied Id should use the 32-digit N format.");
            Check.False(copy.IsCompleted, "Copied items must always start unfinished.");
            Check.Null(copy.CompletedAt);
        }

        Check.Equal(new TimeOnly(8, 30), targetItems[0].Start);
        Check.Equal(new TimeOnly(9, 0), targetItems[0].End);
        Check.True(targetItems[0].HasTime);
        Check.False(targetItems[1].HasTime);
        Check.NotEqual(targetItems[0].Id, targetItems[1].Id);
        Check.True(targetItems[0].Start.HasValue && targetItems[1].End is null);

        Check.Equal(2, service.GetDay(sourceDay)!.Items.Count, "Copying must not remove source items.");
        Check.True(service.GetDay(sourceDay)!.Items.All(item => item.IsCompleted));
        Check.NotNull(service.GetReview(sourceDay));
        Check.Equal(1, service.Data.Reviews.Count, "Only the settled source should have a review at this point.");
        Check.Null(service.GetReview(targetDay), "The editable target must not be reviewed early.");

        var reloaded = fixture.ReloadService();
        var persistedTarget = reloaded.GetDay(targetDay)!.Items;
        Check.SequenceEqual(new[] { "过去定时", "过去无时间" }, persistedTarget.Select(item => item.Title));
        Check.True(persistedTarget.All(item => !item.IsCompleted && item.CompletedAt is null));
        Check.Equal(new TimeOnly(8, 30), persistedTarget[0].Start);
        Check.Equal(new TimeOnly(9, 0), persistedTarget[0].End);
        Check.NotNull(reloaded.GetReview(sourceDay));
    }

    public static void CopyDay_FromFutureSource_IsAllowed()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var source = service.Today.AddDays(2);
        var target = service.Today.AddDays(3);
        var original = Check.OkValue(
            service.AddItem(source, "未来源", new TimeOnly(14, 0), new TimeOnly(15, 0)));
        Check.Ok(service.ToggleItem(source, original.Id));

        Check.Equal(1, Check.OkValue(service.CopyDay(source, target)));
        var copy = Check.Single(service.GetDay(target)!.Items);
        Check.NotEqual(original.Id, copy.Id);
        Check.Equal("未来源", copy.Title);
        Check.Equal(new TimeOnly(14, 0), copy.Start);
        Check.Equal(new TimeOnly(15, 0), copy.End);
        Check.False(copy.IsCompleted);
        Check.Null(copy.CompletedAt);
        Check.True(service.GetDay(source)!.Items.Single().IsCompleted);
    }

    public static void CopyDay_RejectsEmptySourceSameDayAndNonEmptyTarget()
    {
        using var fixture = new ServiceFixture();
        var service = fixture.Service;
        var today = service.Today;
        var tomorrow = today.AddDays(1);
        var emptyDay = today.AddDays(2);

        Check.Fails(service.CopyDay(today, tomorrow), "源日期");
        Check.Null(service.GetDay(tomorrow));

        var sourceItem = Check.OkValue(service.AddItem(today, "源事项"));
        var targetItem = Check.OkValue(service.AddItem(tomorrow, "目标原有事项"));
        Check.Fails(service.CopyDay(today, today), "不能相同");
        Check.Fails(service.CopyDay(today, tomorrow), "已有事项");

        Check.Equal(sourceItem.Id, service.GetDay(today)!.Items.Single().Id);
        Check.Equal(targetItem.Id, service.GetDay(tomorrow)!.Items.Single().Id);
        Check.Equal("目标原有事项", service.GetDay(tomorrow)!.Items.Single().Title);

        Check.Fails(service.CopyDay(emptyDay, tomorrow), "源日期");
        Check.Equal(targetItem.Id, service.GetDay(tomorrow)!.Items.Single().Id,
            "A failed copy must not modify a nonempty target.");
    }

    public static void CopyDay_RejectsPastAndOutOfRangeTargets()
    {
        using var fixture = new ServiceFixture();
        var service = fixture.Service;
        var today = service.Today;
        Check.Ok(service.AddItem(today, "源事项"));

        Check.Fails(service.CopyDay(today, today.AddDays(-1)), "过去");
        Check.Fails(service.CopyDay(today, service.HorizonEnd.AddDays(1)), "不在可安排范围");
        Check.Null(service.GetDay(today.AddDays(-1)));
        Check.Null(service.GetDay(service.HorizonEnd.AddDays(1)));
        Check.Equal(1, service.GetDay(today)!.Items.Count);
    }

    public static void CopyDay_NonEmptyTargetIsRejectedAndNeverOverwritten()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = service.Today;
        var tomorrow = today.AddDays(1);
        var emptyTarget = today.AddDays(2);

        var sourceTimed = Check.OkValue(
            service.AddItem(today, "源定时", new TimeOnly(10, 0), new TimeOnly(11, 30)));
        Check.Ok(service.AddItem(today, "源无时间"));
        Check.Ok(service.ToggleItem(today, sourceTimed.Id));

        var oldFirst = Check.OkValue(
            service.AddItem(tomorrow, "旧定时", new TimeOnly(12, 0), new TimeOnly(13, 0)));
        var oldSecond = Check.OkValue(service.AddItem(tomorrow, "旧无时间"));
        Check.Ok(service.ToggleItem(tomorrow, oldSecond.Id));

        Check.Fails(service.CopyDay(today, tomorrow), "已有事项");
        var untouched = service.GetDay(tomorrow)!.Items;
        Check.Equal(2, untouched.Count);
        Check.SequenceEqual(new[] { "旧定时", "旧无时间" }, untouched.Select(item => item.Title));
        Check.SequenceEqual(new[] { oldFirst.Id, oldSecond.Id }, untouched.Select(item => item.Id));
        Check.Equal(new TimeOnly(12, 0), untouched[0].Start);
        Check.Equal(new TimeOnly(13, 0), untouched[0].End);
        Check.False(untouched[0].IsCompleted);
        Check.True(untouched[1].IsCompleted, "Even completed target items must never be overwritten.");
        Check.NotNull(untouched[1].CompletedAt);
        Check.Equal(2, service.GetDay(today)!.Items.Count);
        Check.True(service.GetDay(today)!.Items[0].IsCompleted, "The source completion state must be preserved.");

        // The same source still copies normally into an actually empty day.
        Check.Equal(2, Check.OkValue(service.CopyDay(today, emptyTarget)));
        var copied = service.GetDay(emptyTarget)!.Items;
        Check.SequenceEqual(new[] { "源定时", "源无时间" }, copied.Select(item => item.Title));
        var oldIds = new HashSet<string> { oldFirst.Id, oldSecond.Id };
        Check.True(copied.All(item => !oldIds.Contains(item.Id)));
        Check.True(copied.All(item => !item.IsCompleted && item.CompletedAt is null));
        Check.Equal(new TimeOnly(10, 0), copied[0].Start);
        Check.Equal(new TimeOnly(11, 30), copied[0].End);
        Check.False(copied[1].HasTime);

        var reloaded = fixture.ReloadService();
        Check.SequenceEqual(new[] { "旧定时", "旧无时间" }, reloaded.GetDay(tomorrow)!.Items.Select(item => item.Title));
        Check.SequenceEqual(new[] { "源定时", "源无时间" }, reloaded.GetDay(emptyTarget)!.Items.Select(item => item.Title));
    }

    public static void CopyDay_AutoSettlesDueSource_AndStillCopiesIt()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var sourceDay = service.Today;
        var targetDay = sourceDay.AddDays(1);
        Check.Ok(service.UpdateSettlementTime(new TimeOnly(9, 0)));
        var item = Check.OkValue(
            service.AddItem(sourceDay, "到点源", new TimeOnly(8, 30), new TimeOnly(9, 0)));
        Check.Ok(service.ToggleItem(sourceDay, item.Id));

        fixture.Clock.Value = TestTime.At(0, 9, 0);
        Check.False(service.IsFinalized(sourceDay));
        Check.Equal(1, Check.OkValue(service.CopyDay(sourceDay, targetDay)));

        Check.True(service.IsFinalized(sourceDay), "CopyDay must process due reviews before copying.");
        var review = Check.NotNull(service.GetReview(sourceDay));
        Check.True(review.Items.Single().IsCompleted);
        Check.Equal("settlement", review.Trigger);

        var copy = Check.Single(service.GetDay(targetDay)!.Items);
        Check.NotEqual(item.Id, copy.Id);
        Check.Equal("到点源", copy.Title);
        Check.Equal(new TimeOnly(8, 30), copy.Start);
        Check.Equal(new TimeOnly(9, 0), copy.End);
        Check.False(copy.IsCompleted);
        Check.Null(copy.CompletedAt);
        Check.True(service.GetDay(sourceDay)!.Items.Single().IsCompleted);
    }

    public static void CopyDay_PreservesAllTimeFieldsAndDeadlines_AndResetsCompletion()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var sourceDay = service.Today;
        var targetDay = sourceDay.AddDays(1);
        var all = Check.OkValue(service.AddItem(
            sourceDay,
            "全时间字段",
            new TimeOnly(8, 0),
            new TimeOnly(12, 0),
            new[] { new TimeOnly(10, 0), new TimeOnly(9, 0), new TimeOnly(11, 0) }));
        var startOnly = Check.OkValue(service.AddItem(sourceDay, "仅开始", new TimeOnly(8, 15)));
        Check.Ok(service.AddItem(sourceDay, "仅结束", null, new TimeOnly(9, 30)));
        var deadlineOnly = Check.OkValue(service.AddItem(
            sourceDay,
            "仅期限",
            deadlines: new[] { new TimeOnly(7, 0), new TimeOnly(10, 0) }));
        Check.Ok(service.AddItem(sourceDay, "无时间", null, null, Array.Empty<TimeOnly>()));
        Check.Ok(service.ToggleItem(sourceDay, all.Id));
        Check.Ok(service.ToggleItem(sourceDay, startOnly.Id));
        Check.Ok(service.ToggleItem(sourceDay, deadlineOnly.Id));

        Check.Equal(5, Check.OkValue(service.CopyDay(sourceDay, targetDay)));
        var copied = service.GetDay(targetDay)!.Items;
        Check.Equal(5, copied.Count);
        Check.True(copied.All(item => !item.IsCompleted && item.CompletedAt is null));
        Check.Equal("全时间字段", copied[0].Title);
        Check.Equal(new TimeOnly(8, 0), copied[0].Start);
        Check.Equal(new TimeOnly(12, 0), copied[0].End);
        Check.SequenceEqual(
            new[] { new TimeOnly(9, 0), new TimeOnly(10, 0), new TimeOnly(11, 0) },
            copied[0].Deadlines);
        Check.Equal(new TimeOnly(8, 15), copied[1].Start);
        Check.Null(copied[1].End);
        Check.Equal(0, copied[1].Deadlines.Count);
        Check.Null(copied[2].Start);
        Check.Equal(new TimeOnly(9, 30), copied[2].End);
        Check.Null(copied[3].Start);
        Check.Null(copied[3].End);
        Check.SequenceEqual(new[] { new TimeOnly(7, 0), new TimeOnly(10, 0) }, copied[3].Deadlines);
        Check.False(copied[4].HasTime);
        Check.Equal(0, copied[4].Deadlines.Count);

        var sourceItems = service.GetDay(sourceDay)!.Items;
        Check.Equal(5, sourceItems.Count);
        Check.True(sourceItems[0].IsCompleted);
        Check.True(sourceItems[1].IsCompleted);
        Check.True(sourceItems[3].IsCompleted);
        Check.SequenceEqual(
            new[] { new TimeOnly(9, 0), new TimeOnly(10, 0), new TimeOnly(11, 0) },
            sourceItems[0].Deadlines);

        var reloaded = fixture.ReloadService();
        var persisted = reloaded.GetDay(targetDay)!.Items;
        Check.SequenceEqual(
            new[] { new TimeOnly(9, 0), new TimeOnly(10, 0), new TimeOnly(11, 0) },
            persisted[0].Deadlines);
        Check.Equal(new TimeOnly(8, 15), persisted[1].Start);
        Check.Equal(new TimeOnly(9, 30), persisted[2].End);
        Check.SequenceEqual(
            new[] { new TimeOnly(7, 0), new TimeOnly(10, 0) },
            persisted[3].Deadlines);
        Check.False(persisted[4].HasTime);
    }

    public static void CopyDay_CopiedItems_AreEditableWithoutAffectingSource()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var sourceDay = service.Today;
        var targetDay = sourceDay.AddDays(1);
        var sourceTimed = Check.OkValue(
            service.AddItem(sourceDay, "源定时", new TimeOnly(10, 0), new TimeOnly(11, 0)));
        Check.Ok(service.AddItem(sourceDay, "源无时间"));
        Check.Ok(service.ToggleItem(sourceDay, sourceTimed.Id));

        Check.Equal(2, Check.OkValue(service.CopyDay(sourceDay, targetDay)));
        var copied = service.GetDay(targetDay)!.Items;
        var copiedTimedId = copied[0].Id;
        var copiedUntimedId = copied[1].Id;

        Check.Ok(service.ToggleItem(targetDay, copiedTimedId));
        Check.Ok(service.UpdateItem(
            targetDay,
            copiedTimedId,
            "复制后改写",
            new TimeOnly(15, 0),
            new TimeOnly(16, 0)));
        Check.Ok(service.DeleteItem(targetDay, copiedUntimedId));

        var changed = Check.Single(service.GetDay(targetDay)!.Items);
        Check.Equal(copiedTimedId, changed.Id);
        Check.Equal("复制后改写", changed.Title);
        Check.Equal(new TimeOnly(15, 0), changed.Start);
        Check.Equal(new TimeOnly(16, 0), changed.End);
        Check.True(changed.IsCompleted);

        var source = service.GetDay(sourceDay)!.Items;
        Check.Equal(2, source.Count);
        Check.Equal("源定时", source[0].Title);
        Check.Equal(new TimeOnly(10, 0), source[0].Start);
        Check.Equal(new TimeOnly(11, 0), source[0].End);
        Check.True(source[0].IsCompleted);
        Check.Equal("源无时间", source[1].Title);
        Check.False(source[1].HasTime);
    }

    public static void CopyAll_OnlyFillsRemainingEmptyEditableDays_AndNeverCopiesFutureReminders()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0)); // 2026-05-10; bulk copy stays within May 10..31
        var service = fixture.Service;
        var source = service.Today;
        var existingDate = new DateOnly(2026, 5, 15);
        var sourceItem = Check.OkValue(service.AddItem(source, "当天任务", new TimeOnly(9, 0), new[] { new TimeOnly(18, 0) }));
        Check.Ok(service.AddItem(source, "当天无时间任务"));
        Check.Ok(service.ToggleItem(source, sourceItem.Id));
        var existing = Check.OkValue(service.AddItem(existingDate, "原本已有安排"));
        var reminder = Check.OkValue(service.AddFutureReminder("未来事件提醒不参与复制", new DateTime(2026, 5, 20, 9, 0, 0), 30, 3));

        var copiedDays = Check.OkValue(service.CopyDayToRemainingEmptyDays(source));
        Check.Equal(20, copiedDays); // 22 remaining days minus source minus one non-empty day
        var mayEnd = new DateOnly(2026, 5, 31);
        for (var date = source; date <= mayEnd; date = date.AddDays(1))
        {
            Check.True(service.HasItems(date), $"Every remaining date should now have tasks: {date:yyyy-MM-dd}");
        }
        Check.Null(service.GetDay(new DateOnly(2026, 6, 1)),
            "Bulk copy to remaining days must stay in the source month even though next month is in the planning horizon.");

        Check.Equal("原本已有安排", service.GetDay(existingDate)!.Items.Single().Title);
        Check.Equal(existing.Id, service.GetDay(existingDate)!.Items.Single().Id);
        var copiedOnNext = service.GetDay(source.AddDays(1))!.Items;
        Check.Equal(2, copiedOnNext.Count);
        Check.SequenceEqual(new[] { "当天任务", "当天无时间任务" }, copiedOnNext.Select(item => item.Title));
        Check.Equal(new TimeOnly(9, 0), copiedOnNext[0].Start);
        Check.Null(copiedOnNext[0].End);
        Check.SequenceEqual(new[] { new TimeOnly(18, 0) }, copiedOnNext[0].Deadlines);
        foreach (var copy in copiedOnNext)
        {
            Check.NotEqual(sourceItem.Id, copy.Id);
            Check.False(copy.IsCompleted, "Copies always start unfinished even when the source is completed.");
            Check.Null(copy.CompletedAt);
        }

        var remindersAfter = service.GetFutureReminders();
        Check.Equal(1, remindersAfter.Count);
        Check.Equal(reminder.Id, remindersAfter[0].Id);
        Check.Equal("未来事件提醒不参与复制", remindersAfter[0].Title);
        Check.Equal(30, remindersAfter[0].IntervalMinutes);
        Check.Equal(3, remindersAfter[0].RepeatCount);

        Check.Fails(service.CopyDayToRemainingEmptyDays(source), "没有可复制的空白天");
        Check.Equal(1, fixture.ReloadService().GetFutureReminders().Count);
    }

    public static void CopyDay_OverwriteAfterConfirmation_ReplacesExistingTargetTasks()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var source = service.Today;
        var target = source.AddDays(1);
        var sourceItem = Check.OkValue(service.AddItem(source, "当天任务", new TimeOnly(9, 0), new[] { new TimeOnly(18, 0) }));
        Check.OkValue(service.AddItem(source, "当天任务2"));
        Check.Ok(service.ToggleItem(source, sourceItem.Id));
        Check.OkValue(service.AddItem(target, "目标旧任务A"));
        Check.OkValue(service.AddItem(target, "目标旧任务B"));
        Check.Ok(service.ToggleItem(target, service.GetDay(target)!.Items[0].Id));
        var reminder = Check.OkValue(service.AddFutureReminder("复制不碰未来提醒", new DateTime(2026, 5, 20, 9, 0, 0), 30, 2));

        Check.Fails(service.CopyDay(source, target), "已有事项");
        Check.Equal(2, service.GetDay(target)!.Items.Count, "Default copy must not modify a nonempty target without confirmation.");

        Check.Equal(2, Check.OkValue(service.CopyDay(source, target, overwriteExisting: true)));
        var overwritten = service.GetDay(target)!.Items;
        Check.SequenceEqual(new[] { "当天任务", "当天任务2" }, overwritten.Select(item => item.Title));
        Check.Equal(1, overwritten.Count(item => item.HasTime));
        Check.Equal(new TimeOnly(9, 0), overwritten[0].Start);
        Check.SequenceEqual(new[] { new TimeOnly(18, 0) }, overwritten[0].Deadlines);
        Check.False(overwritten.Any(item => item.Title.StartsWith("目标旧任务", StringComparison.Ordinal)));
        Check.False(overwritten.Any(item => item.Id == sourceItem.Id));
        Check.True(overwritten.All(item => !item.IsCompleted && item.CompletedAt is null));
        Check.True(service.GetDay(source)!.Items.Single(item => item.Id == sourceItem.Id).IsCompleted, "Source tasks are unchanged.");

        var remindersAfter = service.GetFutureReminders();
        Check.Equal(1, remindersAfter.Count);
        Check.Equal(reminder.Id, remindersAfter[0].Id);
        Check.Equal("复制不碰未来提醒", remindersAfter[0].Title);
        Check.Equal(30, remindersAfter[0].IntervalMinutes);
        Check.Equal(2, remindersAfter[0].RepeatCount);
    }

    public static void CopyAll_OverwriteAfterConfirmation_ReplacesExistingTasksInAllRemainingDays()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0)); // 2026-05-10; bulk copy stays within May 10..31
        var service = fixture.Service;
        var source = service.Today;
        Check.OkValue(service.AddItem(source, "当天模板", new TimeOnly(10, 0)));
        var may15 = new DateOnly(2026, 5, 15);
        var may16 = new DateOnly(2026, 5, 16);
        Check.OkValue(service.AddItem(may15, "旧任务A"));
        Check.OkValue(service.AddItem(may15, "旧任务B"));
        Check.OkValue(service.AddItem(may16, "旧任务C"));
        var reminder = Check.OkValue(service.AddFutureReminder("剩余天覆盖不动提醒", new DateTime(2026, 5, 20, 9, 0, 0), 15, 4));

        // Default mode skips days with existing tasks.
        var copiedEmptyOnly = Check.OkValue(service.CopyDayToRemainingEmptyDays(source));
        Check.Equal(19, copiedEmptyOnly); // 21 remaining target days minus 2 nonempty (May15/16)
        Check.Equal("旧任务A", service.GetDay(may15)!.Items[0].Title);
        Check.Equal("旧任务C", service.GetDay(may16)!.Items.Single().Title);

        // After the user confirms overwrite, all remaining editable days after source are replaced.
        var overwrittenDays = Check.OkValue(service.CopyDayToRemainingEmptyDays(source, overwriteExisting: true));
        Check.Equal(21, overwrittenDays); // May 11..31 inclusive
        var mayEnd = new DateOnly(2026, 5, 31);
        for (var date = source.AddDays(1); date <= mayEnd; date = date.AddDays(1))
        {
            var titles = service.GetDay(date)!.Items.Select(item => item.Title).ToList();
            Check.SequenceEqual(new[] { "当天模板" }, titles, $"Remaining day should be overwritten: {date:yyyy-MM-dd}");
        }
        Check.Null(service.GetDay(new DateOnly(2026, 6, 1)),
            "Bulk copy to remaining days must not spill into next month.");

        Check.Equal(1, service.GetDay(may15)!.Items.Count);
        Check.Equal(1, service.GetDay(may16)!.Items.Count);
        Check.Equal(1, service.GetDay(source)!.Items.Count);
        var remindersAfter = service.GetFutureReminders();
        Check.Equal(1, remindersAfter.Count);
        Check.Equal(reminder.Id, remindersAfter[0].Id);
        Check.Equal("剩余天覆盖不动提醒", remindersAfter[0].Title);
        Check.Equal(15, remindersAfter[0].IntervalMinutes);
        Check.Equal(4, remindersAfter[0].RepeatCount);
    }

    public static void ClearDay_EmptySourceWorkflow_ClearsOnlyTargetTasksAndKeepsReminders()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var source = service.Today;
        var target = source.AddDays(1);
        var other = source.AddDays(2);
        Check.OkValue(service.AddItem(target, "下一天任务A"));
        Check.OkValue(service.AddItem(target, "下一天任务B"));
        Check.OkValue(service.AddItem(other, "其他日期任务"));
        var reminder = Check.OkValue(service.AddFutureReminder("清空任务不动未来提醒", new DateTime(2026, 5, 20, 9, 0, 0), 20, 3));
        Check.False(service.HasItems(source), "Source must be empty for this workflow.");

        var clearedItems = Check.OkValue(service.ClearDay(target));
        Check.Equal(2, clearedItems);
        Check.Null(service.GetDay(target));
        Check.Equal("其他日期任务", service.GetDay(other)!.Items.Single().Title);
        Check.Null(service.GetDay(source));
        Check.Equal(0, Check.OkValue(service.ClearDay(target)), "Clearing an already empty day is a harmless no-op.");
        var remindersAfter = service.GetFutureReminders();
        Check.Equal(1, remindersAfter.Count);
        Check.Equal(reminder.Id, remindersAfter[0].Id);
        Check.Equal("清空任务不动未来提醒", remindersAfter[0].Title);
        Check.Equal(20, remindersAfter[0].IntervalMinutes);
        Check.Equal(3, remindersAfter[0].RepeatCount);
    }

    public static void ClearRemainingDaysAfter_ClearsEditableDaysAfterSource_AndNeverTouchesLockedDays()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var source = service.Today;
        Check.OkValue(service.AddItem(source, "源日任务保留"));
        Check.OkValue(service.AddItem(source.AddDays(1), "下一天A"));
        Check.OkValue(service.AddItem(source.AddDays(1), "下一天B"));
        Check.OkValue(service.AddItem(source.AddDays(2), "再下一天"));
        Check.OkValue(service.AddItem(source.AddDays(3), "剩余天最后任务"));
        var reminder = Check.OkValue(service.AddFutureReminder("清空剩余天不动未来提醒", new DateTime(2026, 5, 20, 9, 0, 0), 25, 2));

        var clearedDays = Check.OkValue(service.ClearRemainingDaysAfter(source));
        Check.Equal(3, clearedDays);
        Check.Null(service.GetDay(source.AddDays(1)));
        Check.Null(service.GetDay(source.AddDays(2)));
        Check.Null(service.GetDay(source.AddDays(3)));
        Check.Equal("源日任务保留", service.GetDay(source)!.Items.Single().Title);
        Check.Equal(0, Check.OkValue(service.ClearRemainingDaysAfter(source)), "A second clear finds nothing to do.");
        var remindersAfter = service.GetFutureReminders();
        Check.Equal(1, remindersAfter.Count);
        Check.Equal(reminder.Id, remindersAfter[0].Id);
        Check.Equal("清空剩余天不动未来提醒", remindersAfter[0].Title);
        Check.Equal(25, remindersAfter[0].IntervalMinutes);
        Check.Equal(2, remindersAfter[0].RepeatCount);

        using var lockedFixture = new ServiceFixture(TestTime.At(0, 23, 0));
        var lockedService = lockedFixture.Service;
        var lockedSource = lockedService.Today;
        Check.OkValue(lockedService.AddItem(lockedSource, "已结算源日任务"));
        Check.OkValue(lockedService.AddItem(lockedSource.AddDays(1), "第二天仍可清空"));
        lockedFixture.Clock.Value = TestTime.At(1, 0, 1);
        Check.Single(lockedService.ProcessDueReviews());
        Check.True(lockedService.IsFinalized(lockedSource));
        Check.Fails(lockedService.ClearDay(lockedSource), "不可编辑");
        Check.Equal("已结算源日任务", lockedService.GetDay(lockedSource)!.Items.Single().Title);
        var lockedCleared = Check.OkValue(lockedService.ClearRemainingDaysAfter(lockedSource));
        Check.Equal(1, lockedCleared);
        Check.Null(lockedService.GetDay(lockedSource.AddDays(1)));
        Check.Equal("已结算源日任务", lockedService.GetDay(lockedSource)!.Items.Single().Title,
            "A finalized source date and its review must remain untouched by the empty-source clear workflow.");
        Check.NotNull(lockedService.GetReview(lockedSource));
    }
}
