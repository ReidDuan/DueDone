using Rixu.Core;

namespace Rixu.Tests;

internal static class SettlementTests
{
    public static void DefaultSettlement_IsNextMidnight_AtExactMoment_WithAllItemStates()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var day = service.Today;
        var lateNight = TestTime.At(0, 23, 59, 59);
        var nextMidnight = TestTime.At(1, 0, 0);

        var completed = Check.OkValue(service.AddItem(
            day,
            "已完成定时",
            new TimeOnly(8, 30),
            new TimeOnly(9, 0),
            new[] { new TimeOnly(11, 0), new TimeOnly(15, 0) }));
        Check.Ok(service.AddItem(
            day,
            "未完成仅开始",
            new TimeOnly(8, 45),
            null,
            new[] { new TimeOnly(9, 30) }));
        Check.Ok(service.AddItem(
            day,
            "未完成仅结束",
            null,
            new TimeOnly(10, 0),
            new[] { new TimeOnly(7, 0) }));
        Check.Ok(service.AddItem(day, "无任何时间"));
        Check.Ok(service.ToggleItem(day, completed.Id));

        Check.Equal(nextMidnight, service.GetSettlementTime(day),
            "Default 00:00 is next midnight, never the latest End.");
        Check.True(service.CanEdit(day));

        fixture.Clock.Value = lateNight;
        Check.Equal(0, service.ProcessDueReviews().Count);
        Check.False(service.IsFinalized(day));
        Check.Null(service.GetReview(day));
        Check.True(service.CanEdit(day));

        fixture.Clock.Value = nextMidnight;
        var review = Check.Single(service.ProcessDueReviews());
        Check.Equal("settlement", review.Trigger);
        Check.Equal("2026-05-10", review.Date);
        Check.Equal(nextMidnight, review.FinalizedAt.DateTime);
        Check.Equal(4, review.TotalCount);
        Check.Equal(1, review.CompletedCount);
        Check.Equal(3, review.UnfinishedCount);
        Check.SequenceEqual(
            new[] { "未完成仅开始", "未完成仅结束", "无任何时间" },
            review.UnfinishedItems.Select(item => item.Title));
        Check.True(review.Items[0].IsCompleted);
        Check.Equal(new TimeOnly(8, 30), review.Items[0].Start);
        Check.Equal(new TimeOnly(9, 0), review.Items[0].End);
        Check.SequenceEqual(new[] { new TimeOnly(11, 0), new TimeOnly(15, 0) }, review.Items[0].Deadlines);
        Check.Equal(new TimeOnly(8, 45), review.Items[1].Start);
        Check.Null(review.Items[1].End);
        Check.SequenceEqual(new[] { new TimeOnly(9, 30) }, review.Items[1].Deadlines);
        Check.Null(review.Items[2].Start);
        Check.Equal(new TimeOnly(10, 0), review.Items[2].End);
        Check.SequenceEqual(new[] { new TimeOnly(7, 0) }, review.Items[2].Deadlines);
        Check.Equal(0, review.Items[3].Deadlines.Count);
        Check.False(review.Items[3].Start.HasValue || review.Items[3].End.HasValue ||
                    review.Items[3].Deadlines.Count > 0);

        Check.True(service.IsFinalized(day));
        Check.False(service.CanEdit(day));
        Check.Equal(4, service.GetItemsForDisplay(day).Count, "Settled plans remain readable.");
    }

    public static void SettlementTime22_UsesToday2200_NotItemEndsOrDeadlines()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var day = service.Today;
        Check.Ok(service.UpdateSettlementTime(new TimeOnly(22, 0)));
        Check.Equal("22:00", service.Data.Settings.SettlementTime);

        Check.Ok(service.AddItem(
            day,
            "早结束",
            new TimeOnly(8, 0),
            new TimeOnly(9, 0),
            new[] { new TimeOnly(9, 0) }));
        var late = Check.OkValue(service.AddItem(
            day,
            "结束晚于结算点",
            new TimeOnly(20, 0),
            new TimeOnly(23, 0),
            new[] { new TimeOnly(21, 0), new TimeOnly(23, 0) }));
        Check.Ok(service.ToggleItem(day, late.Id));

        Check.Equal(TestTime.At(0, 22, 0), service.GetSettlementTime(day));
        fixture.Clock.Value = TestTime.At(0, 21, 59, 59);
        Check.Equal(0, service.ProcessDueReviews().Count);
        Check.False(service.IsFinalized(day));
        Check.True(service.CanEdit(day));

        fixture.Clock.Value = TestTime.At(0, 22, 0);
        var review = Check.Single(service.ProcessDueReviews());
        Check.Equal("settlement", review.Trigger);
        Check.Equal(TestTime.At(0, 22, 0), review.FinalizedAt.DateTime);
        Check.Equal(2, review.TotalCount);
        Check.Equal(1, review.CompletedCount);
        Check.Equal(1, review.UnfinishedCount);
        Check.Equal("早结束", review.UnfinishedItems.Single().Title);
        Check.Equal("结束晚于结算点", review.Items[1].Title);
        Check.True(review.Items[1].IsCompleted);
        Check.Equal(new TimeOnly(23, 0), review.Items[1].End,
            "The snapshot at 22:00 must still include an item whose End is 23:00.");
        Check.False(service.CanEdit(day));
        Check.Fails(service.ToggleItem(day, late.Id), "已结算");
    }

    public static void Settlement_RequiresItems_AllCompletedSettles_EmptyDayIsRemoved()
    {
        using (var completedFixture = new ServiceFixture(TestTime.At(0, 8, 0)))
        {
            var service = completedFixture.Service;
            var day = service.Today;
            Check.Ok(service.UpdateSettlementTime(new TimeOnly(10, 0)));
            var item = Check.OkValue(service.AddItem(
                day,
                "全部完成",
                new TimeOnly(8, 30),
                new TimeOnly(9, 0),
                new[] { new TimeOnly(9, 0) }));
            Check.Ok(service.ToggleItem(day, item.Id));
            completedFixture.Clock.Value = TestTime.At(0, 10, 0);

            var review = Check.Single(service.ProcessDueReviews());
            Check.Equal("settlement", review.Trigger);
            Check.Equal(1, review.TotalCount);
            Check.Equal(1, review.CompletedCount);
            Check.Equal(0, review.UnfinishedCount);
            Check.Equal(0, review.UnfinishedItems.Count);
            Check.True(review.Items.Single().IsCompleted);
        }

        using (var emptyFixture = new ServiceFixture(TestTime.At(0, 8, 0)))
        {
            var service = emptyFixture.Service;
            service.Data.Days[PlanService.DateKey(service.Today)] = new DayPlan();

            emptyFixture.Clock.Value = TestTime.At(3, 12, 0);
            Check.Equal(0, service.ProcessDueReviews().Count);
            Check.Equal(0, service.Data.Days.Count, "Empty DayPlan entries must be discarded.");
            Check.Equal(0, service.Data.Reviews.Count, "A day without items must never be reviewed.");
            Check.Null(service.GetReview(service.Today.AddDays(-3)));
        }
    }

    public static void ProcessDueReviews_IsIdempotent_AndSavedForReload()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var day = service.Today;
        Check.Ok(service.UpdateSettlementTime(new TimeOnly(10, 0)));
        var completed = Check.OkValue(service.AddItem(
            day,
            "已完成",
            new TimeOnly(8, 30),
            new TimeOnly(9, 0),
            new[] { new TimeOnly(9, 30) }));
        Check.Ok(service.AddItem(
            day,
            "未完成",
            new TimeOnly(9, 0),
            new TimeOnly(10, 0),
            new[] { new TimeOnly(11, 0) }));
        Check.Ok(service.ToggleItem(day, completed.Id));

        fixture.Clock.Value = TestTime.At(0, 10, 0);
        var first = service.ProcessDueReviews();
        Check.Equal(1, first.Count);
        Check.Equal("settlement", first[0].Trigger);
        Check.Equal(0, service.ProcessDueReviews().Count);
        Check.Equal(0, service.ProcessDueReviews().Count);
        Check.Equal(1, service.Data.Reviews.Count);

        fixture.Clock.Advance(TimeSpan.FromDays(4));
        Check.Equal(0, service.ProcessDueReviews().Count, "An already-reviewed day must never be reviewed twice.");
        Check.Equal(1, service.Data.Reviews.Count);

        fixture.Clock.Value = TestTime.At(0, 10, 0);
        var reloaded = fixture.ReloadService();
        var stored = Check.NotNull(reloaded.GetReview(day));
        Check.Equal("settlement", stored.Trigger);
        Check.Equal(TestTime.At(0, 10, 0), stored.FinalizedAt.DateTime);
        Check.Equal(2, stored.TotalCount);
        Check.Equal(1, stored.CompletedCount);
        Check.SequenceEqual(new[] { "已完成", "未完成" }, stored.Items.Select(item => item.Title));
        Check.SequenceEqual(new[] { new TimeOnly(9, 30) }, stored.Items[0].Deadlines);
        Check.SequenceEqual(new[] { new TimeOnly(11, 0) }, stored.Items[1].Deadlines);
        Check.Equal(0, reloaded.ProcessDueReviews().Count);
        Check.Equal(1, reloaded.GetRecentReviews().Count);
    }

    public static void Mutations_AutoSettleDueDay_BeforeRejecting()
    {
        static void RunCase(
            string operationName,
            Action<PlanService, DateOnly, PlanItem, PlanItem> attemptedMutation)
        {
            using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
            var service = fixture.Service;
            var day = service.Today;
            Check.Ok(service.UpdateSettlementTime(new TimeOnly(9, 0)));
            var timed = Check.OkValue(service.AddItem(
                day,
                "到点前标题",
                new TimeOnly(8, 30),
                new TimeOnly(9, 0),
                new[] { new TimeOnly(8, 45), new TimeOnly(9, 0) }));
            var untimed = Check.OkValue(service.AddItem(day, "到点前无时间"));
            Check.Ok(service.ToggleItem(day, timed.Id));

            fixture.Clock.Value = TestTime.At(0, 9, 0);
            Check.False(service.IsFinalized(day), "Settlement must be triggered by the mutation itself.");
            attemptedMutation(service, day, timed, untimed);

            Check.True(service.IsFinalized(day), $"{operationName} must settle the due day first.");
            var review = Check.NotNull(service.GetReview(day), $"{operationName} must leave a review snapshot.");
            Check.Equal("settlement", review.Trigger);
            Check.Equal(2, review.TotalCount);
            Check.Equal(1, review.CompletedCount);
            Check.Equal(1, review.UnfinishedCount);
            Check.SequenceEqual(new[] { "到点前标题", "到点前无时间" }, review.Items.Select(item => item.Title));
            Check.True(review.Items[0].IsCompleted);
            Check.Equal(new TimeOnly(8, 30), review.Items[0].Start);
            Check.Equal(new TimeOnly(9, 0), review.Items[0].End);
            Check.SequenceEqual(
                new[] { new TimeOnly(8, 45), new TimeOnly(9, 0) },
                review.Items[0].Deadlines);
            Check.False(review.Items[1].IsCompleted);

            var stored = service.GetDay(day)!.Items;
            Check.Equal(2, stored.Count);
            Check.Equal("到点前标题", stored.Single(item => item.Id == timed.Id).Title);
            Check.True(stored.Single(item => item.Id == timed.Id).HasTime);
            Check.True(stored.Single(item => item.Id == timed.Id).IsCompleted);
            Check.False(stored.Single(item => item.Id == untimed.Id).IsCompleted);
        }

        RunCase(
            "新增",
            (service, day, _, _) => Check.Fails(service.AddItem(day, "到点后新增"), "已结算"));
        RunCase(
            "编辑",
            (service, day, timed, _) => Check.Fails(
                service.UpdateItem(day, timed.Id, "到点后编辑", null, null),
                "已结算"));
        RunCase(
            "删除",
            (service, day, timed, _) => Check.Fails(service.DeleteItem(day, timed.Id), "已结算"));
        RunCase(
            "勾选",
            (service, day, _, untimed) => Check.Fails(service.ToggleItem(day, untimed.Id), "已结算"));

        using (var copyFixture = new ServiceFixture(TestTime.At(0, 8, 0)))
        {
            var service = copyFixture.Service;
            var day = service.Today;
            var tomorrow = day.AddDays(1);
            Check.Ok(service.UpdateSettlementTime(new TimeOnly(9, 0)));
            Check.Ok(service.AddItem(day, "今天定时", new TimeOnly(8, 30), new TimeOnly(9, 0)));
            Check.Ok(service.AddItem(day, "今天无时间"));
            Check.Equal(2, Check.OkValue(service.CopyDay(day, tomorrow)));

            copyFixture.Clock.Value = TestTime.At(0, 9, 0);
            Check.False(service.IsFinalized(day));
            Check.Fails(service.CopyDay(tomorrow, day), "已结算");
            Check.True(service.IsFinalized(day));
            var review = Check.NotNull(service.GetReview(day));
            Check.Equal("settlement", review.Trigger);
            Check.Equal(2, review.TotalCount);
            Check.SequenceEqual(new[] { "今天定时", "今天无时间" }, review.Items.Select(item => item.Title));
            Check.SequenceEqual(new[] { "今天定时", "今天无时间" }, service.GetDay(day)!.Items.Select(item => item.Title));
            Check.Equal(2, service.GetDay(tomorrow)!.Items.Count);
        }
    }

    public static void CatchUp_MultipleMissedDays_ReturnsAscending_AndStampsProcessingTime()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var d0 = service.Today;
        var d1 = d0.AddDays(1);
        var d2 = d0.AddDays(2);
        var d3 = d0.AddDays(3);
        var d4 = d0.AddDays(4);

        Check.Ok(service.AddItem(d0, "第一天", new TimeOnly(8, 30), new TimeOnly(9, 0)));
        Check.Ok(service.AddItem(d1, "第二天无时间"));
        Check.Ok(service.AddItem(d2, "第三天仅期限", deadlines: new[] { new TimeOnly(9, 0) }));
        Check.Equal(0, service.Data.Reviews.Count, "Nothing should have been settled while adding future plans.");

        fixture.Clock.Value = TestTime.At(4, 12, 34, 56);
        Check.Equal(d4, service.Today);
        var created = service.ProcessDueReviews();
        Check.SequenceEqual(new[] { d0, d1, d2 }, created.Select(review => PlanService.ParseDate(review.Date)));
        Check.SequenceEqual(
            new[] { "settlement", "settlement", "settlement" },
            created.Select(review => review.Trigger));
        Check.Equal(3, created.Count);
        foreach (var review in created)
        {
            Check.Equal(TestTime.At(4, 12, 34, 56), review.FinalizedAt.DateTime);
        }

        Check.Equal(0, service.ProcessDueReviews().Count);
        Check.Equal(3, service.Data.Reviews.Count);
        Check.Equal(1, Check.NotNull(service.GetReview(d0)).TotalCount);
        Check.Equal(1, Check.NotNull(service.GetReview(d1)).TotalCount);
        Check.Equal(1, Check.NotNull(service.GetReview(d2)).TotalCount);
        Check.Null(service.GetReview(d3));
        Check.Null(service.GetReview(d4));

        var reloaded = fixture.ReloadService();
        Check.Equal(3, reloaded.GetRecentReviews().Count);
        Check.Equal(0, reloaded.ProcessDueReviews().Count);
    }

    public static void UpdateSettlementTime_Earlier_ImmediatelySettlesInSameOperation()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 10, 0));
        var service = fixture.Service;
        var day = service.Today;
        Check.Ok(service.AddItem(day, "今天无时间待办"));
        Check.Ok(service.AddItem(
            day,
            "稍后定时",
            new TimeOnly(11, 0),
            new TimeOnly(12, 0),
            new[] { new TimeOnly(11, 30) }));
        var yesterday = day.AddDays(-1);
        service.Data.Days[PlanService.DateKey(yesterday)] = new DayPlan
        {
            Items = new List<PlanItem> { new() { Title = "过去尚未结算的事项" } }
        };
        Check.False(service.IsFinalized(day));
        Check.True(service.CanEdit(day));

        // Default 00:00 would not settle until next midnight, but the new 09:00 deadline
        // has already passed at 10:00 and must be acted on inside this very operation.
        Check.Ok(service.UpdateSettlementTime(new TimeOnly(9, 0)));

        Check.Equal("09:00", service.Data.Settings.SettlementTime);
        Check.True(service.IsFinalized(day), "Moving settlement earlier must settle due days immediately.");
        Check.False(service.CanEdit(day));
        var review = Check.NotNull(service.GetReview(day));
        Check.Equal("settlement", review.Trigger);
        Check.Equal(TestTime.At(0, 10, 0), review.FinalizedAt.DateTime);
        Check.Equal(2, review.TotalCount);
        Check.Equal(2, review.UnfinishedCount);
        Check.SequenceEqual(new[] { new TimeOnly(11, 30) }, review.Items[1].Deadlines);
        var pastReview = Check.NotNull(service.GetReview(yesterday));
        Check.Equal("settlement", pastReview.Trigger);
        Check.Equal(1, pastReview.TotalCount);
        Check.Equal("过去尚未结算的事项", pastReview.Items.Single().Title);
        Check.Equal(TestTime.At(0, 10, 0), pastReview.FinalizedAt.DateTime);
        Check.Fails(service.AddItem(day, "设置后已锁定"), "已结算");

        // Reload without calling ProcessDueReviews: setting and snapshot were saved together.
        var reloaded = fixture.ReloadService();
        Check.Equal("09:00", reloaded.Data.Settings.SettlementTime);
        Check.True(reloaded.IsFinalized(day));
        Check.Equal(2, Check.NotNull(reloaded.GetReview(day)).TotalCount);
        Check.Equal(1, Check.NotNull(reloaded.GetReview(yesterday)).TotalCount);
        Check.False(reloaded.CanEdit(day));
    }

    public static void UpdateSettlementTime_LaterButNotReached_DoesNotSettle()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var day = service.Today;
        Check.Ok(service.UpdateSettlementTime(new TimeOnly(22, 0)));
        var item = Check.OkValue(service.AddItem(
            day,
            "仍在 editable 的一天",
            new TimeOnly(8, 0),
            new TimeOnly(9, 0),
            new[] { new TimeOnly(9, 0) }));
        Check.Ok(service.ToggleItem(day, item.Id));

        fixture.Clock.Value = TestTime.At(0, 21, 0);
        Check.Ok(service.UpdateSettlementTime(new TimeOnly(23, 0)));

        Check.Equal("23:00", service.Data.Settings.SettlementTime);
        Check.Equal(TestTime.At(0, 23, 0), service.GetSettlementTime(day));
        Check.False(service.IsFinalized(day), "A later settlement time not yet reached must not settle.");
        Check.Null(service.GetReview(day));
        Check.True(service.CanEdit(day));
        Check.Equal(1, service.GetDay(day)!.Items.Count);

        var reloaded = fixture.ReloadService();
        Check.Equal("23:00", reloaded.Data.Settings.SettlementTime);
        Check.False(reloaded.IsFinalized(day));
        Check.Null(reloaded.GetReview(day));
        Check.True(reloaded.CanEdit(day));

        fixture.Clock.Value = TestTime.At(0, 22, 59, 59);
        Check.Equal(0, service.ProcessDueReviews().Count);
        fixture.Clock.Value = TestTime.At(0, 23, 0);
        var review = Check.Single(service.ProcessDueReviews());
        Check.Equal("settlement", review.Trigger);
        Check.Equal(1, review.TotalCount);
        Check.Equal(1, review.CompletedCount);
        Check.Equal(0, review.UnfinishedCount);
    }

    public static void Deadlines_DoNotSettleOrLock_AndItemCompletedLateIsNotUnfinished()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var day = service.Today;
        Check.Ok(service.UpdateSettlementTime(new TimeOnly(22, 0)));
        Check.Ok(service.AddItem(
            day,
            "截止已过仍未完成",
            new TimeOnly(8, 0),
            new TimeOnly(9, 0),
            new[] { new TimeOnly(8, 30), new TimeOnly(9, 0) }));
        var completedLate = Check.OkValue(service.AddItem(
            day,
            "截止已过稍后完成",
            deadlines: new[] { new TimeOnly(9, 30) }));
        Check.Ok(service.AddItem(day, "无期限无时间"));

        fixture.Clock.Value = TestTime.At(0, 10, 0);
        Check.Equal(0, service.ProcessDueReviews().Count,
            "Reaching a deadline is not a settlement event.");
        Check.False(service.IsFinalized(day));
        Check.Null(service.GetReview(day));
        Check.True(service.CanEdit(day));
        Check.Equal(TestTime.At(0, 22, 0), service.GetSettlementTime(day),
            "Deadlines never move the global settlement time.");

        Check.Ok(service.ToggleItem(day, completedLate.Id));
        Check.True(service.GetDay(day)!.Items.Single(item => item.Id == completedLate.Id).IsCompleted);
        Check.False(service.IsFinalized(day), "Completing an item before settlement must not settle the day.");

        fixture.Clock.Value = TestTime.At(0, 21, 59, 59);
        Check.Equal(0, service.ProcessDueReviews().Count);
        fixture.Clock.Value = TestTime.At(0, 22, 0);
        var review = Check.Single(service.ProcessDueReviews());
        Check.Equal("settlement", review.Trigger);
        Check.Equal(3, review.TotalCount);
        Check.Equal(1, review.CompletedCount);
        Check.Equal(2, review.UnfinishedCount);
        Check.SequenceEqual(
            new[] { "截止已过仍未完成", "无期限无时间" },
            review.UnfinishedItems.Select(item => item.Title));
        Check.True(review.Items[1].IsCompleted);
        Check.SequenceEqual(new[] { new TimeOnly(9, 30) }, review.Items[1].Deadlines);
        Check.SequenceEqual(
            new[] { new TimeOnly(8, 30), new TimeOnly(9, 0) },
            review.Items[0].Deadlines);
    }

    public static void GetRecentReviews_IsDescending_AndReturnsIsolatedSnapshots()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = service.Today;
        for (var offset = 0; offset < 3; offset++)
        {
            var date = today.AddDays(-offset);
            var key = PlanService.DateKey(date);
            service.Data.Reviews[key] = new DayReview
            {
                Date = key,
                FinalizedAt = new DateTimeOffset(service.Now.AddHours(-offset)),
                Trigger = "settlement",
                Items = new List<ReviewItem>
                {
                    new()
                    {
                        Title = $"记录 {offset}",
                        Deadlines = new List<TimeOnly> { new(10 + offset, 0), new(18, 0) }
                    }
                }
            };
        }

        var recent = service.GetRecentReviews();
        Check.SequenceEqual(
            new[] { today, today.AddDays(-1), today.AddDays(-2) },
            recent.Select(review => PlanService.ParseDate(review.Date)));
        Check.False(recent is List<DayReview>);
        recent[0].Trigger = "被篡改";
        recent[0].Items[0].Title = "被篡改";
        recent[0].Items[0].Deadlines[0] = new TimeOnly(6, 0);
        recent[0].Items[0].Deadlines.Clear();
        var fresh = Check.NotNull(service.GetReview(today));
        Check.Equal("settlement", fresh.Trigger);
        Check.Equal("记录 0", fresh.Items.Single().Title);
        Check.SequenceEqual(
            new[] { new TimeOnly(10, 0), new TimeOnly(18, 0) },
            fresh.Items.Single().Deadlines);
    }
}
