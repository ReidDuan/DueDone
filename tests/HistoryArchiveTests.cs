using Rixu.Core;

namespace Rixu.Tests;

internal static class HistoryArchiveTests
{
    public static void PermanentHistory_ArchivesExpiredReviewBeforeRemovingHotCopy()
    {
        using var fixture = new ServiceFixture(new DateTime(2026, 5, 10, 8, 0, 0, DateTimeKind.Unspecified));
        var service = fixture.Service;
        var reviewDay = service.Today;
        Check.OkValue(service.AddItem(reviewDay, "五月十日永久记录"));

        fixture.Clock.Value = new DateTime(2026, 5, 11, 0, 1, 0, DateTimeKind.Unspecified);
        Check.Single(service.ProcessDueReviews());
        Check.Single(service.GetRecentReviews());
        Check.Single(service.GetHistoryReviews());

        fixture.Clock.Value = new DateTime(2026, 6, 10, 8, 0, 0, DateTimeKind.Unspecified);
        Check.Equal(0, service.ProcessDueReviews().Count);
        Check.Equal(0, service.Data.Reviews.Count, "The 30-day hot cache may remove an expired review from the main file.");
        var history = service.GetHistoryReviews();
        Check.Single(history);
        Check.Equal("2026-05-10", history[0].Date);
        Check.Equal("五月十日永久记录", history[0].Items.Single().Title);

        var reloaded = fixture.ReloadService();
        Check.Equal(0, reloaded.GetRecentReviews().Count);
        var persisted = reloaded.GetHistoryReviews();
        Check.Single(persisted);
        Check.Equal("五月十日永久记录", persisted[0].Items.Single().Title);
        Check.Single(Directory.GetFiles(Path.Combine(Path.GetDirectoryName(fixture.FilePath)!, "history"), "reviews-2026.json"));
    }

    public static void FutureEventHistory_RecordsAddUpdateDelete_AndKeepsDeletedRecord()
    {
        using var fixture = new ServiceFixture(new DateTime(2026, 5, 10, 8, 0, 0, DateTimeKind.Unspecified));
        var service = fixture.Service;
        var added = Check.OkValue(service.AddFutureReminder("旧未来事件", new DateTime(2026, 5, 12, 9, 0, 0), 30, 3));
        var history = service.GetFutureEventHistory();
        Check.Single(history);
        Check.False(history[0].IsDeleted);
        Check.Equal("旧未来事件", history[0].Title);

        Check.Ok(service.UpdateFutureReminder(added.Id, "新未来事件", new DateTime(2026, 5, 13, 10, 0, 0), 10, 2));
        history = service.GetFutureEventHistory();
        Check.Single(history);
        Check.Equal("新未来事件", history[0].Title);
        Check.Equal(new DateTime(2026, 5, 13, 10, 0, 0), history[0].RemindAt);
        Check.Equal(10, history[0].IntervalMinutes);
        Check.Equal(2, history[0].RepeatCount);

        Check.Ok(service.DeleteFutureReminder(added.Id));
        history = service.GetFutureEventHistory();
        Check.Single(history);
        Check.True(history[0].IsDeleted, "Deleting a reminder must keep it in permanent history.");
        Check.Equal("新未来事件", history[0].Title);
        Check.NotNull(history[0].DeletedAt);

        var second = Check.OkValue(service.AddFutureReminder("下一个未来事件", new DateTime(2026, 5, 14, 11, 0, 0), 0, 1));
        history = service.GetFutureEventHistory();
        Check.Equal(2, history.Count);
        Check.False(history[0].IsDeleted, "Active future events are listed before deleted history.");
        Check.Equal(second.Id, history[0].Id);
        Check.True(history[1].IsDeleted);

        var reloaded = fixture.ReloadService();
        Check.Equal(1, reloaded.GetFutureReminders().Count);
        var persisted = reloaded.GetFutureEventHistory();
        Check.Equal(2, persisted.Count);
        var deletedRecord = Check.Single(persisted.Where(record => record.IsDeleted));
        Check.Equal(added.Id, deletedRecord.Id);
        Check.Equal("新未来事件", deletedRecord.Title);
    }

    public static void ManualBackup_CarriesAllHistory_AndImportMergesWithoutOverwritingNewer()
    {
        using var sourceFixture = new ServiceFixture(new DateTime(2026, 5, 7, 8, 0, 0, DateTimeKind.Unspecified));
        var source = sourceFixture.Service;
        Check.OkValue(source.AddItem(new DateOnly(2026, 5, 7), "备份的五月七日"));
        Check.OkValue(source.AddItem(new DateOnly(2026, 5, 8), "源备份五月八日旧版"));
        sourceFixture.Clock.Value = new DateTime(2026, 5, 9, 8, 0, 0, DateTimeKind.Unspecified);
        Check.Equal(2, source.ProcessDueReviews().Count);
        Check.OkValue(source.AddFutureReminder("备份中的未来事件", new DateTime(2026, 5, 20, 9, 0, 0), 30, 3));
        sourceFixture.Clock.Value = new DateTime(2026, 6, 10, 8, 0, 0, DateTimeKind.Unspecified);
        Check.Equal(0, source.ProcessDueReviews().Count);
        Check.Equal(0, source.Data.Reviews.Count);

        var backup = Check.OkValue(source.CreateMonthlyBackup());
        Check.NotNull(backup.HistoryReviews);
        Check.Equal(2, backup.HistoryReviews!.Count);
        Check.NotNull(backup.FutureEventHistory);
        Check.Single(backup.FutureEventHistory!);
        Check.SequenceEqual(new[] { "2026-05-07", "2026-05-08" }, backup.HistoryReviews.Keys.OrderBy(key => key));

        var json = MonthlyBackupCodec.Serialize(backup);
        Check.True(json.Contains("\"HistoryReviews\"", StringComparison.Ordinal));
        Check.True(json.Contains("\"FutureEventHistory\"", StringComparison.Ordinal));
        var parsed = Check.OkValue(MonthlyBackupCodec.Parse(json));
        Check.Equal(2, parsed.HistoryReviews!.Count);
        var preview = Check.OkValue(source.InspectMonthlyBackup(parsed));
        Check.True(preview.HasHistoryArchive);
        Check.Equal(2, preview.HistoryReviewCount);
        Check.True(preview.HasFutureEventHistory);
        Check.Equal(1, preview.FutureEventHistoryCount);

        using var targetFixture = new ServiceFixture(new DateTime(2026, 5, 8, 8, 0, 0, DateTimeKind.Unspecified));
        var target = targetFixture.Service;
        Check.OkValue(target.AddItem(new DateOnly(2026, 5, 8), "本地较新版本"));
        targetFixture.Clock.Value = new DateTime(2026, 5, 9, 9, 0, 0, DateTimeKind.Unspecified);
        Check.Single(target.ProcessDueReviews());
        targetFixture.Clock.Value = new DateTime(2026, 5, 9, 9, 30, 0, DateTimeKind.Unspecified);
        Check.Ok(target.ImportMonthlyBackup(parsed));

        var merged = target.GetHistoryReviews();
        Check.Equal(2, merged.Count);
        Check.SequenceEqual(new[] { "2026-05-08", "2026-05-07" }, merged.Select(review => review.Date));
        Check.Equal("本地较新版本", merged.Single(review => review.Date == "2026-05-08").Items.Single().Title);
        Check.Equal("备份的五月七日", merged.Single(review => review.Date == "2026-05-07").Items.Single().Title);
        Check.True(target.GetFutureEventHistory().Any(record => record.Title == "备份中的未来事件" && !record.IsDeleted));
    }

    public static void AutomaticMonthlyBackup_HistoryIsLimitedToThatMonth_ManualCarriesAll()
    {
        using var fixture = new ServiceFixture(new DateTime(2026, 4, 29, 8, 0, 0, DateTimeKind.Unspecified));
        var service = fixture.Service;
        service.Data.Days["2026-04-29"] = new DayPlan
        {
            Items = new List<PlanItem> { new() { Title = "四月记录" } }
        };
        service.Data.Days["2026-05-01"] = new DayPlan
        {
            Items = new List<PlanItem> { new() { Title = "五月记录" } }
        };
        fixture.Clock.Value = new DateTime(2026, 5, 10, 8, 0, 0, DateTimeKind.Unspecified);
        Check.Equal(2, service.ProcessDueReviews().Count);
        Check.OkValue(service.AddFutureReminder("月度备份未来事件", new DateTime(2026, 5, 20, 9, 0, 0), 0, 1));

        var april = Check.OkValue(service.CreateAutomaticMonthlyBackup(new DateOnly(2026, 4, 1)));
        Check.NotNull(april.HistoryReviews);
        Check.SequenceEqual(new[] { "2026-04-29" }, april.HistoryReviews!.Keys.OrderBy(key => key));
        Check.Equal(1, april.HistoryReviews.Count);
        Check.NotNull(april.FutureEventHistory);
        Check.Single(april.FutureEventHistory!);

        var may = Check.OkValue(service.CreateAutomaticMonthlyBackup(new DateOnly(2026, 5, 1)));
        Check.NotNull(may.HistoryReviews);
        Check.SequenceEqual(new[] { "2026-05-01" }, may.HistoryReviews!.Keys.OrderBy(key => key));

        var manual = Check.OkValue(service.CreateMonthlyBackup());
        Check.NotNull(manual.HistoryReviews);
        Check.SequenceEqual(new[] { "2026-04-29", "2026-05-01" }, manual.HistoryReviews!.Keys.OrderBy(key => key));
    }
}
