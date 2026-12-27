using Rixu.Core;

namespace Rixu.Tests;

internal static class PostWriteFinalizationTests
{
    public static void AddItem_FirstItemToEmptyDayAtSettlement_FinalizesSameWrite()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 10, 0));
        var service = fixture.Service;
        var day = service.Today;

        // At 10:00 with an empty day, changing settlement to 10:00 creates no review yet.
        Check.Ok(service.UpdateSettlementTime(new TimeOnly(10, 0)));
        Check.Equal("10:00", service.Data.Settings.SettlementTime);
        Check.False(service.IsFinalized(day));
        Check.Null(service.GetReview(day));
        Check.True(service.CanEdit(day));

        // Adding the first item makes the already-reached 10:00 deadline applicable. The write
        // itself must create and persist the snapshot; no later ProcessDueReviews call is needed.
        var added = Check.OkValue(service.AddItem(
            day,
            "结算点写入的第一项",
            new TimeOnly(8, 0),
            new TimeOnly(9, 0),
            new[] { new TimeOnly(8, 30), new TimeOnly(9, 0) }));

        Check.True(service.IsFinalized(day), "AddItem must finalize its own newly due date.");
        Check.False(service.CanEdit(day));
        var review = Check.NotNull(service.GetReview(day), "The snapshot must exist before any later service call.");
        Check.Equal("settlement", review.Trigger);
        Check.Equal(TestTime.At(0, 10, 0), review.FinalizedAt.DateTime);
        var snapshot = Check.Single(review.Items);
        Check.Equal("结算点写入的第一项", snapshot.Title);
        Check.Equal(new TimeOnly(8, 0), snapshot.Start);
        Check.Equal(new TimeOnly(9, 0), snapshot.End);
        Check.SequenceEqual(new[] { new TimeOnly(8, 30), new TimeOnly(9, 0) }, snapshot.Deadlines);
        Check.False(snapshot.IsCompleted);

        Check.Fails(service.UpdateItem(day, added.Id, "到点后改不了", null, null), "已结算");
        Check.Fails(service.ToggleItem(day, added.Id), "已结算");

        // Reload only: do not call ProcessDueReviews. Item and review must already be in one
        // complete persisted document, with no intermediate editable state left behind.
        var reloaded = fixture.ReloadService();
        Check.Equal("10:00", reloaded.Data.Settings.SettlementTime);
        Check.True(reloaded.IsFinalized(day));
        Check.False(reloaded.CanEdit(day));
        var persistedReview = Check.NotNull(reloaded.GetReview(day));
        Check.Equal(1, persistedReview.TotalCount);
        Check.Equal("settlement", persistedReview.Trigger);
        Check.SequenceEqual(
            new[] { new TimeOnly(8, 30), new TimeOnly(9, 0) },
            persistedReview.Items.Single().Deadlines);
        Check.Equal(1, reloaded.GetDay(day)!.Items.Count);
    }

    public static void ItemWritesBeforeGlobalSettlement_RemainEditable_DespitePastTimesAndDeadlines()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 10, 0));
        var service = fixture.Service;
        var day = service.Today;
        Check.Ok(service.UpdateSettlementTime(new TimeOnly(22, 0)));
        var timed = Check.OkValue(service.AddItem(
            day,
            "早段",
            new TimeOnly(8, 0),
            new TimeOnly(9, 0),
            new[] { new TimeOnly(8, 30), new TimeOnly(9, 0) }));
        var untimed = Check.OkValue(service.AddItem(day, "之后勾选的无时间项"));
        Check.False(service.IsFinalized(day));

        // Update, toggle and delete each run their post-write recheck against the global 22:00
        // settlement setting. Past item times/deadlines must not lock the day by themselves.
        Check.Ok(service.UpdateItem(
            day,
            timed.Id,
            "改早但仍未到结算",
            new TimeOnly(8, 0),
            new TimeOnly(10, 0),
            new[] { new TimeOnly(8, 30), new TimeOnly(9, 30) }));
        Check.False(service.IsFinalized(day));
        Check.Null(service.GetReview(day));
        Check.True(service.CanEdit(day));
        Check.Equal(TestTime.At(0, 22, 0), service.GetSettlementTime(day));

        Check.Ok(service.ToggleItem(day, untimed.Id));
        Check.False(service.IsFinalized(day), "ToggleItem must not settle before the global time.");
        Check.True(service.GetDay(day)!.Items.Single(item => item.Id == untimed.Id).IsCompleted);

        Check.Ok(service.DeleteItem(day, timed.Id));
        Check.False(service.IsFinalized(day), "DeleteItem must not settle before the global time.");
        Check.Null(service.GetReview(day));
        Check.True(service.CanEdit(day));
        Check.Equal(1, service.GetDay(day)!.Items.Count);
        Check.Equal(TestTime.At(0, 22, 0), service.GetSettlementTime(day));

        fixture.Clock.Value = TestTime.At(0, 22, 0);
        var review = Check.Single(service.ProcessDueReviews());
        Check.Equal("settlement", review.Trigger);
        Check.Equal(1, review.TotalCount);
        Check.Equal(1, review.CompletedCount);
        Check.Equal(0, review.UnfinishedCount);
        Check.Equal("之后勾选的无时间项", review.Items.Single().Title);
        Check.True(review.Items.Single().IsCompleted);
    }

    public static void CopyDay_IntoEmptyTodayPastSettlement_FinalizesSameWrite()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 10, 0));
        var service = fixture.Service;
        var today = service.Today;
        var sourceDay = today.AddDays(1);

        Check.Ok(service.UpdateSettlementTime(new TimeOnly(9, 0)));
        Check.False(service.IsFinalized(today), "The empty target is not reviewed before it has items.");
        var futureSource = Check.OkValue(service.AddItem(
            sourceDay,
            "明早的已结束时段",
            new TimeOnly(8, 0),
            new TimeOnly(9, 0),
            new[] { new TimeOnly(8, 30), new TimeOnly(9, 0) }));
        Check.Ok(service.AddItem(
            sourceDay,
            "明早仅期限",
            deadlines: new[] { new TimeOnly(7, 0), new TimeOnly(12, 0) }));
        Check.Ok(service.ToggleItem(sourceDay, futureSource.Id));
        Check.False(service.IsFinalized(today));
        Check.True(service.CanEdit(today));
        Check.False(service.IsFinalized(sourceDay));

        // Copy succeeds into the still-empty today. Its global 09:00 deadline has passed at 10:00,
        // so the target must be locked and reviewed inside CopyDay itself.
        Check.Equal(2, Check.OkValue(service.CopyDay(sourceDay, today)));

        Check.True(service.IsFinalized(today), "CopyDay must finalize its own newly due empty target.");
        Check.False(service.CanEdit(today));
        var review = Check.NotNull(service.GetReview(today));
        Check.Equal("settlement", review.Trigger);
        Check.Equal(TestTime.At(0, 10, 0), review.FinalizedAt.DateTime);
        Check.Equal(2, review.TotalCount);
        Check.Equal(0, review.CompletedCount, "Copied items must start unfinished, including in the immediate snapshot.");
        Check.SequenceEqual(
            new[] { "明早的已结束时段", "明早仅期限" },
            review.Items.Select(item => item.Title));
        Check.Equal(new TimeOnly(8, 0), review.Items[0].Start);
        Check.Equal(new TimeOnly(9, 0), review.Items[0].End);
        Check.SequenceEqual(
            new[] { new TimeOnly(8, 30), new TimeOnly(9, 0) },
            review.Items[0].Deadlines);
        Check.SequenceEqual(
            new[] { new TimeOnly(7, 0), new TimeOnly(12, 0) },
            review.Items[1].Deadlines);
        Check.True(review.Items.All(item => !item.IsCompleted));
        Check.True(service.GetDay(today)!.Items.All(item => item.CompletedAt is null));
        Check.Fails(service.ToggleItem(today, service.GetDay(today)!.Items[0].Id), "已结算");

        var sourceItems = service.GetDay(sourceDay)!.Items;
        Check.Equal(2, sourceItems.Count);
        Check.True(sourceItems.Single(item => item.Id == futureSource.Id).IsCompleted);
        Check.False(service.IsFinalized(sourceDay));
        Check.True(service.CanEdit(sourceDay));

        var reloaded = fixture.ReloadService();
        Check.Equal("09:00", reloaded.Data.Settings.SettlementTime);
        Check.True(reloaded.IsFinalized(today));
        var persisted = Check.NotNull(reloaded.GetReview(today));
        Check.Equal(2, persisted.TotalCount);
        Check.Equal(0, persisted.CompletedCount);
        Check.SequenceEqual(
            new[] { new TimeOnly(7, 0), new TimeOnly(12, 0) },
            persisted.Items[1].Deadlines);
        Check.Equal(2, reloaded.GetDay(today)!.Items.Count);
        Check.True(reloaded.CanEdit(sourceDay));
    }
}
