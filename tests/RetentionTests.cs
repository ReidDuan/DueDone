using Rixu.Core;

namespace Rixu.Tests;

internal static class RetentionTests
{
    public static void Retention_KeepsTodayMinus29_RemovesTodayMinus30_AndAdvancesWithToday()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 12, 0));
        var service = fixture.Service;
        var today = service.Today;
        var dayMinus28 = today.AddDays(-28);
        var dayMinus29 = today.AddDays(-29);
        var dayMinus30 = today.AddDays(-30);
        var future = today.AddDays(5);

        Check.Ok(service.UpdateReminder(false, new TimeOnly(7, 5)));

        SeedReviewedDay(service, dayMinus30, "今天减三十");
        SeedReviewedDay(service, dayMinus29, "今天减二十九");
        SeedReviewedDay(service, dayMinus28, "今天减二十八");
        SeedReviewedDay(service, today, "今天记录");
        SeedUnreviewedDay(service, future, "未来安排");

        var created = service.ProcessDueReviews();
        Check.Equal(0, created.Count, "Only already-reviewed days exist; cleanup must not create reviews.");

        Check.False(service.Data.Days.ContainsKey(PlanService.DateKey(dayMinus30)));
        Check.False(service.Data.Reviews.ContainsKey(PlanService.DateKey(dayMinus30)));
        Check.Null(service.GetReview(dayMinus30));
        Check.True(service.HasItems(dayMinus29), "Today-29 is the inclusive retention boundary.");
        Check.NotNull(service.GetReview(dayMinus29));
        Check.Equal("今天减二十九", service.GetReview(dayMinus29)!.Items.Single().Title);
        Check.True(service.HasItems(today));
        Check.NotNull(service.GetReview(today));
        Check.True(service.HasItems(future), "Cleanup must never remove future arrangements.");
        Check.Null(service.GetReview(future));

        Check.Equal(22, service.Data.Settings.PlanningHorizonDays);
        Check.False(service.Data.Settings.ReminderEnabled);
        Check.Equal("07:05", service.Data.Settings.ReminderTime);

        var reloaded = fixture.ReloadService();
        Check.False(reloaded.Data.Days.ContainsKey(PlanService.DateKey(dayMinus30)));
        Check.False(reloaded.Data.Reviews.ContainsKey(PlanService.DateKey(dayMinus30)));
        Check.NotNull(reloaded.GetReview(dayMinus29));
        Check.True(reloaded.HasItems(future));
        Check.Equal("今天减二十八", Check.NotNull(reloaded.GetReview(dayMinus28)).Items.Single().Title);

        // One calendar day later, the next-oldest record crosses the same boundary.
        fixture.Clock.Value = TestTime.At(1, 12, 0);
        var nextCreated = service.ProcessDueReviews();
        Check.Equal(0, nextCreated.Count);
        Check.False(service.Data.Days.ContainsKey(PlanService.DateKey(dayMinus29)));
        Check.False(service.Data.Reviews.ContainsKey(PlanService.DateKey(dayMinus29)));
        Check.True(service.HasItems(dayMinus28));
        Check.NotNull(service.GetReview(dayMinus28));
        Check.True(service.HasItems(today));
        Check.True(service.HasItems(future));

        var reloadedNextDay = fixture.ReloadService();
        Check.Null(reloadedNextDay.GetReview(dayMinus29));
        Check.NotNull(reloadedNextDay.GetReview(dayMinus28));
        Check.Equal("今天记录", reloadedNextDay.GetReview(today)!.Items.Single().Title);
    }

    public static void Retention_ExpiredPendingDayIsDiscarded_WhileBoundaryPendingDayIsSettled()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 12, 0));
        var service = fixture.Service;
        var today = service.Today;
        var expired = today.AddDays(-30);
        var boundary = today.AddDays(-29);
        var recentPast = today.AddDays(-28);

        SeedUnreviewedDay(service, expired, "过期未结算");
        SeedUnreviewedDay(service, boundary, "边界待结算");
        SeedUnreviewedDay(service, recentPast, "近期待结算");

        var created = service.ProcessDueReviews();
        Check.SequenceEqual(
            new[] { boundary, recentPast },
            created.Select(review => PlanService.ParseDate(review.Date)),
            "The expired day is deleted, not settled into a review that is immediately expired.");
        Check.Equal("settlement", created[0].Trigger);
        Check.Equal("settlement", created[1].Trigger);
        Check.Equal(TestTime.At(0, 12, 0), created[0].FinalizedAt.DateTime);
        Check.Equal(TestTime.At(0, 12, 0), created[1].FinalizedAt.DateTime);

        Check.False(service.Data.Days.ContainsKey(PlanService.DateKey(expired)));
        Check.False(service.Data.Reviews.ContainsKey(PlanService.DateKey(expired)));
        Check.NotNull(service.GetReview(boundary));
        Check.NotNull(service.GetReview(recentPast));
        Check.Equal(2, service.Data.Reviews.Count);
        Check.Equal(0, service.ProcessDueReviews().Count);

        var reloaded = fixture.ReloadService();
        Check.Null(reloaded.GetReview(expired));
        Check.NotNull(reloaded.GetReview(boundary));
        Check.NotNull(reloaded.GetReview(recentPast));
        Check.Equal(2, reloaded.Data.Reviews.Count);
    }

    private static void SeedReviewedDay(PlanService service, DateOnly date, string title)
    {
        var key = PlanService.DateKey(date);
        SeedUnreviewedDay(service, date, title);
        service.Data.Reviews[key] = new DayReview
        {
            Date = key,
            FinalizedAt = new DateTimeOffset(date.ToDateTime(new TimeOnly(23, 30))),
            Trigger = "settlement",
            Items = new List<ReviewItem> { new() { Title = title } }
        };
    }

    private static void SeedUnreviewedDay(PlanService service, DateOnly date, string title)
    {
        service.Data.Days[PlanService.DateKey(date)] = new DayPlan
        {
            Items = new List<PlanItem> { new() { Title = title } }
        };
    }
}
