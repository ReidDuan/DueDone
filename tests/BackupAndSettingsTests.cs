using Rixu.Core;

namespace Rixu.Tests;

internal static class BackupAndSettingsTests
{
    public static void MonthlyBackup_Create_ContainsRemainingMonthWindow_AndRoundTrips()
    {
        using var fixture = new ServiceFixture(); // 2026-05-10 08:00
        var service = fixture.Service;
        var today = service.Today;
        var may15 = new DateOnly(2026, 5, 15);
        var may31 = new DateOnly(2026, 5, 31);
        var june1 = new DateOnly(2026, 6, 1);
        var june30 = new DateOnly(2026, 6, 30);

        Check.OkValue(service.AddItem(today, "已完成事项", new TimeOnly(9, 0), new TimeOnly(10, 0)));
        Check.Ok(service.ToggleItem(today, service.GetDay(today)!.Items.Single().Id));
        Check.OkValue(service.AddItem(may15, "未来期限事项", null, null, new[] { new TimeOnly(15, 0), new TimeOnly(11, 0) }));
        Check.OkValue(service.AddItem(may31, "随时开始"));
        Check.OkValue(service.AddItem(june1, "下月提前安排"));
        Check.Fails(service.AddItem(june30.AddDays(1), "超出下月末窗口"), "不在可安排范围");
        Check.Ok(service.UpdateUiStyle(UiStyleIds.Cool));
        Check.Ok(service.UpdateBackupFolder("content://rixu.test/tree/backup"));

        var backup = Check.OkValue(service.CreateMonthlyBackup());
        Check.Equal("2026-05", backup.Month);
        Check.Equal("2026-05-10", backup.RangeStart);
        Check.Equal("2026-06-30", backup.RangeEnd);
        Check.Equal("2026-06-30", service.HorizonEnd.ToString("yyyy-MM-dd"));
        Check.SequenceEqual(new[] { "2026-05-10", "2026-05-15", "2026-05-31", "2026-06-01" }, backup.Days.Keys.OrderBy(key => key));
        Check.Equal(4, backup.Days.Values.Sum(day => day.Items.Count));
        Check.Equal(new TimeOnly(9, 0), backup.Days["2026-05-10"].Items[0].Start);
        Check.Equal(new TimeOnly(10, 0), backup.Days["2026-05-10"].Items[0].End);
        Check.True(backup.Days["2026-05-10"].Items[0].IsCompleted);
        Check.SequenceEqual(new[] { new TimeOnly(11, 0), new TimeOnly(15, 0) }, backup.Days["2026-05-15"].Items[0].Deadlines);

        var json = MonthlyBackupCodec.Serialize(backup);
        Check.Contains("\"Format\": \"rixu-monthly-backup\"", json);
        Check.False(json.Contains("SettlementTime", StringComparison.Ordinal), "Backup must not contain global settings.");
        Check.True(json.Contains("\"Reviews\"", StringComparison.Ordinal), "New backups include recent record snapshots for the history summary.");
        Check.NotNull(backup.Reviews);
        Check.Equal(0, backup.Reviews!.Count);
        var parsed = Check.OkValue(MonthlyBackupCodec.Parse(json));
        Check.Equal(backup.Month, parsed.Month);
        Check.Equal(backup.RangeStart, parsed.RangeStart);
        Check.Equal(backup.RangeEnd, parsed.RangeEnd);
        Check.SequenceEqual(new[] { "2026-05-10", "2026-05-15", "2026-05-31", "2026-06-01" }, parsed.Days.Keys.OrderBy(key => key));
        Check.Equal("未来期限事项", parsed.Days["2026-05-15"].Items[0].Title);
        Check.Equal("下月提前安排", parsed.Days["2026-06-01"].Items[0].Title);
        Check.NotNull(parsed.Reviews);
        Check.Equal(0, parsed.Reviews!.Count);
    }

    public static void MonthlyBackup_Codec_RejectsInvalidDocuments()
    {
        Check.Fails(MonthlyBackupCodec.Parse(""), "空");
        Check.Fails(MonthlyBackupCodec.Parse("{ not json"), "无法解析");
        Check.Fails(MonthlyBackupCodec.Parse("{\"Format\":\"other\",\"Version\":1,\"Month\":\"2026-05\"}"), "不是DueDone");
        Check.Fails(MonthlyBackupCodec.Parse("{\"Format\":\"rixu-monthly-backup\",\"Version\":99,\"Month\":\"2026-05\"}"), "不支持");
        Check.Fails(MonthlyBackupCodec.Parse("{\"Format\":\"rixu-monthly-backup\",\"Version\":1,\"Month\":\"2026-13\"}"), "月份");
    }

    public static void MonthlyBackup_Import_NeedsExplicitApply_AndReplacesOnlyEditableDaysOfMonth()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = service.Today;
        var oldToday = Check.OkValue(service.AddItem(today, "旧今天", new TimeOnly(8, 0), null));
        var oldFuture = Check.OkValue(service.AddItem(new DateOnly(2026, 5, 21), "旧未来不在备份中"));
        Check.Ok(service.UpdateSettlementTime(new TimeOnly(23, 0)));
        Check.Ok(service.UpdateUiStyle(UiStyleIds.Cool));
        Check.Ok(service.UpdateBackupFolder("content://rixu.test/tree/keep"));

        var backup = new MonthlyBackupDocument
        {
            Month = "2026-05",
            ExportedAt = new DateTimeOffset(2026, 5, 9, 20, 0, 0, TimeSpan.FromHours(8)),
            Days = new Dictionary<string, DayPlan>
            {
                ["2026-05-01"] = new()
                {
                    Items = new List<PlanItem>
                    {
                        new() { Id = "backup-past", Title = "备份里的过去日", Start = new TimeOnly(9, 0) }
                    }
                },
                ["2026-05-10"] = new()
                {
                    Items = new List<PlanItem>
                    {
                        new() { Id = "backup-today-a", Title = "导入今天的A", End = new TimeOnly(18, 0), Deadlines = new List<TimeOnly> { new(17, 0) }, IsCompleted = true, CompletedAt = new DateTimeOffset(2026, 5, 9, 17, 30, 0, TimeSpan.FromHours(8)) },
                        new() { Id = "backup-today-b", Title = "导入今天的B" }
                    }
                },
                ["2026-05-20"] = new()
                {
                    Items = new List<PlanItem>
                    {
                        new() { Id = "backup-future", Title = "导入的未来事项", Start = new TimeOnly(10, 0), End = new TimeOnly(11, 0) }
                    }
                }
            }
        };

        var preview = Check.OkValue(service.InspectMonthlyBackup(backup));
        Check.Equal("2026-05", preview.Month);
        Check.Equal(3, preview.BackupDayCount);
        Check.Equal(4, preview.BackupItemCount);
        Check.Equal(1, preview.CompletedItemCount);
        Check.Equal(2, preview.ImportableDayCount);
        Check.Equal(3, preview.ImportableItemCount);
        Check.Equal(1, preview.LockedOrPastDayCount);

        // Inspect alone (preview / user has not confirmed) must not mutate anything.
        Check.Equal("旧今天", service.GetDay(today)!.Items.Single().Title);
        Check.Equal("旧未来不在备份中", service.GetDay(new DateOnly(2026, 5, 21))!.Items.Single().Title);
        Check.Null(service.GetDay(new DateOnly(2026, 5, 20)));

        var imported = Check.OkValue(service.ImportMonthlyBackup(backup));
        Check.Equal(2, imported.ImportedDayCount);
        Check.Equal(3, imported.ImportedItemCount);
        Check.Equal(1, imported.SkippedLockedDayCount);
        Check.Equal(2, imported.ClearedEditableDayCount);

        var todayItems = service.GetDay(today)!.Items;
        Check.SequenceEqual(new[] { "导入今天的A", "导入今天的B" }, todayItems.Select(item => item.Title));
        Check.Equal(oldToday.Id, oldToday.Id); // keep the compiler from warning about the intentionally old fixture
        Check.NotEqual(oldToday.Id, todayItems[0].Id);
        Check.True(todayItems[0].IsCompleted);
        Check.Equal(new DateTimeOffset(2026, 5, 9, 17, 30, 0, TimeSpan.FromHours(8)), todayItems[0].CompletedAt);
        Check.Equal(new TimeOnly(18, 0), todayItems[0].End);
        Check.Equal(new TimeOnly(17, 0), todayItems[0].Deadlines.Single());
        Check.Equal("导入的未来事项", service.GetDay(new DateOnly(2026, 5, 20))!.Items.Single().Title);
        Check.Null(service.GetDay(new DateOnly(2026, 5, 21)), "Editable dates of this month missing from the backup are cleared.");
        Check.Null(service.GetDay(new DateOnly(2026, 5, 1)), "Past/finalized backup dates are not imported.");

        Check.Equal("23:00", service.Data.Settings.SettlementTime);
        Check.Equal(UiStyleIds.Cool, service.Data.Settings.UiStyle);
        Check.Equal("content://rixu.test/tree/keep", service.Data.Settings.BackupFolder);
        Check.True(service.HasItems(today));
        Check.True(service.HasItems(new DateOnly(2026, 5, 20)));
        Check.NotNull(oldFuture.Id);

        var reloaded = fixture.ReloadService();
        Check.SequenceEqual(new[] { "导入今天的A", "导入今天的B" }, reloaded.GetDay(today)!.Items.Select(item => item.Title));
        Check.Equal("导入的未来事项", reloaded.GetDay(new DateOnly(2026, 5, 20))!.Items.Single().Title);
        Check.Null(reloaded.GetDay(new DateOnly(2026, 5, 21)));
    }

    public static void MonthlyBackup_ImportValidationFailure_DoesNotMutate()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = service.Today;
        Check.OkValue(service.AddItem(today, "现有安排"));
        var before = fixture.Repository.Data.Days[today.ToString("yyyy-MM-dd")].Items.Single().Id;

        var invalid = new MonthlyBackupDocument
        {
            Month = "2026-05",
            Days = new Dictionary<string, DayPlan>
            {
                ["2026-05-11"] = new()
                {
                    Items = new List<PlanItem>
                    {
                        new() { Title = "错误时间关系", Start = new TimeOnly(10, 0), End = new TimeOnly(9, 0) }
                    }
                }
            }
        };
        Check.Fails(service.ImportMonthlyBackup(invalid), "无效");
        Check.Equal("现有安排", service.GetDay(today)!.Items.Single().Title);
        Check.Equal(before, service.GetDay(today)!.Items.Single().Id);
        Check.Null(service.GetDay(new DateOnly(2026, 5, 11)));

        var outsideMonth = new MonthlyBackupDocument
        {
            Month = "2026-05",
            Days = new Dictionary<string, DayPlan>
            {
                ["2026-06-01"] = new() { Items = new List<PlanItem> { new() { Title = "不属于该月" } } }
            }
        };
        Check.Fails(service.ImportMonthlyBackup(outsideMonth), "不在备份日期范围内");
        Check.Equal("现有安排", service.GetDay(today)!.Items.Single().Title);
    }

    public static void MonthlyBackup_Import_MatchesExactDatesInRemainingMonthWindow()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0)); // 2026-05-10, manual window ends 2026-06-30
        var service = fixture.Service;
        var may10 = service.Today;
        var may20 = new DateOnly(2026, 5, 20);
        var may31 = new DateOnly(2026, 5, 31);
        var may21 = new DateOnly(2026, 5, 21);
        var june1 = new DateOnly(2026, 6, 1);
        var june2 = new DateOnly(2026, 6, 2);

        var a = Check.OkValue(service.AddItem(may10, "窗口首日"));
        var c = Check.OkValue(service.AddItem(may20, "窗口中段"));
        var b = Check.OkValue(service.AddItem(may31, "五月末日"));
        Check.OkValue(service.AddItem(june1, "下月窗口日期"));
        var backup = Check.OkValue(service.CreateMonthlyBackup());
        Check.Equal("2026-05", backup.Month);
        Check.Equal("2026-05-10", backup.RangeStart);
        Check.Equal("2026-06-30", backup.RangeEnd);
        Check.SequenceEqual(new[] { "2026-05-10", "2026-05-20", "2026-05-31", "2026-06-01" }, backup.Days.Keys.OrderBy(key => key));

        // Change data after taking the snapshot: remove May 20, alter May 31 and add
        // an editable May 21 date that was not in the backup. Dates are matched exactly.
        Check.Ok(service.DeleteItem(may20, c.Id));
        Check.Ok(service.UpdateItem(may31, b.Id, "已修改的五月末日", null, null));
        Check.OkValue(service.AddItem(may21, "备份中没有的五月二十一日"));
        Check.OkValue(service.AddItem(june2, "备份中没有的六月二日"));

        var preview = Check.OkValue(service.InspectMonthlyBackup(backup));
        Check.Equal("2026-05-10", preview.RangeStart);
        Check.Equal("2026-06-30", preview.RangeEnd);
        Check.Equal(4, preview.BackupDayCount);
        Check.Equal(4, preview.ImportableDayCount);
        Check.Equal(4, preview.ImportableItemCount);

        var imported = Check.OkValue(service.ImportMonthlyBackup(backup));
        Check.Equal(4, imported.ImportedDayCount);
        Check.Equal(4, imported.ImportedItemCount);
        Check.Equal("窗口首日", service.GetDay(may10)!.Items.Single().Title);
        Check.Equal("窗口中段", service.GetDay(may20)!.Items.Single().Title);
        Check.Equal("五月末日", service.GetDay(may31)!.Items.Single().Title);
        Check.Equal("下月窗口日期", service.GetDay(june1)!.Items.Single().Title);
        Check.Null(service.GetDay(may21), "Editable dates inside the saved window but missing from the backup must be cleared.");
        Check.Null(service.GetDay(june2), "Next-month editable dates inside the saved window but missing from the backup must be cleared too.");

        var reloaded = fixture.ReloadService();
        Check.Equal("窗口中段", reloaded.GetDay(may20)!.Items.Single().Title);
        Check.Equal("下月窗口日期", reloaded.GetDay(june1)!.Items.Single().Title);
        Check.Null(reloaded.GetDay(may21));
        Check.Null(reloaded.GetDay(june2));
    }

    public static void Settings_UiStyle_AndBackupFolder_NormalizeAndPersist()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        Check.Equal(UiStyleIds.Warm, service.Data.Settings.UiStyle);
        Check.Equal(string.Empty, service.Data.Settings.BackupFolder);

        Check.Ok(service.UpdateUiStyle(UiStyleIds.Cool));
        Check.Ok(service.UpdateBackupFolder("  content://rixu.test/tree/my-backup  "));
        var reloaded = fixture.ReloadService();
        Check.Equal(UiStyleIds.Cool, reloaded.Data.Settings.UiStyle);
        Check.Equal("content://rixu.test/tree/my-backup", reloaded.Data.Settings.BackupFolder);

        Check.Ok(reloaded.UpdateUiStyle("not-a-style"));
        Check.Equal(UiStyleIds.Warm, reloaded.Data.Settings.UiStyle);
        Check.Ok(reloaded.UpdateBackupFolder(null));
        Check.Equal(string.Empty, reloaded.Data.Settings.BackupFolder);
        Check.Equal(UiStyleIds.Warm, UiStyleIds.Normalize(null));
        Check.Equal("晴空", UiStyleIds.DisplayName(UiStyleIds.Cool));
        Check.Equal("暖阳", UiStyleIds.DisplayName("unknown"));
    }

    public static void AutomaticMonthBackup_IncludesWholeMonth_AndHasSeparatePathSetting()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0)); // 2026-05-10, remaining manual window ends May 31
        var service = fixture.Service;
        Check.OkValue(service.AddItem(service.Today, "五月十日安排"));
        var june1 = new DateOnly(2026, 6, 1);
        Check.OkValue(service.AddItem(june1, "六月预排"));
        // Simulate a retained earlier day of the same month (already past for the manual window).
        service.Data.Days["2026-05-01"] = new DayPlan
        {
            Items = new List<PlanItem> { new() { Id = "may1", Title = "五月一日已有安排" } }
        };
        Check.Ok(service.UpdateBackupFolder("  content://rixu.test/tree/manual  "));
        Check.Ok(service.UpdateAutoBackupFolder("  content://rixu.test/tree/auto  "));
        Check.Equal("content://rixu.test/tree/manual", service.Data.Settings.BackupFolder);
        Check.Equal("content://rixu.test/tree/auto", service.Data.Settings.AutoBackupFolder);
        var reloaded = fixture.ReloadService();
        Check.Equal("content://rixu.test/tree/manual", reloaded.Data.Settings.BackupFolder);
        Check.Equal("content://rixu.test/tree/auto", reloaded.Data.Settings.AutoBackupFolder);

        var autoBackup = Check.OkValue(service.CreateAutomaticMonthlyBackup(new DateOnly(2026, 5, 1)));
        Check.Equal("2026-05", autoBackup.Month);
        Check.Equal("2026-05-01", autoBackup.RangeStart);
        Check.Equal("2026-05-31", autoBackup.RangeEnd);
        Check.SequenceEqual(new[] { "2026-05-01", "2026-05-10" }, autoBackup.Days.Keys.OrderBy(key => key));
        Check.Equal("五月一日已有安排", autoBackup.Days["2026-05-01"].Items.Single().Title);
        Check.Equal("五月十日安排", autoBackup.Days["2026-05-10"].Items.Single().Title);
        Check.False(MonthlyBackupCodec.Serialize(autoBackup).Contains("AutoBackupFolder", StringComparison.Ordinal),
            "Backup files never contain global settings/paths.");

        var manualBackup = Check.OkValue(service.CreateMonthlyBackup());
        Check.SequenceEqual(new[] { "2026-05-10", "2026-06-01" }, manualBackup.Days.Keys.OrderBy(key => key));
        Check.Equal("2026-05-10", manualBackup.RangeStart);
        Check.Equal("2026-06-30", manualBackup.RangeEnd);
        Check.Equal("六月预排", manualBackup.Days["2026-06-01"].Items.Single().Title);
    }

    public static void MonthlyBackup_IncludesRecentReviews_AndImportUpdatesRecordSummary()
    {
        using var sourceFixture = new ServiceFixture(new DateTime(2026, 5, 8, 8, 0, 0, DateTimeKind.Unspecified));
        var source = sourceFixture.Service;
        var may8 = source.Today;
        var may9 = may8.AddDays(1);
        var done = Check.OkValue(source.AddItem(may8, "五月八日已完成"));
        Check.Ok(source.ToggleItem(may8, done.Id));
        Check.OkValue(source.AddItem(may8, "五月八日未完成"));
        Check.OkValue(source.AddItem(may9, "五月九日未完成"));
        sourceFixture.Clock.Value = new DateTime(2026, 5, 10, 8, 0, 0, DateTimeKind.Unspecified);
        Check.Equal(2, source.ProcessDueReviews().Count);

        var backup = Check.OkValue(source.CreateMonthlyBackup());
        Check.NotNull(backup.Reviews);
        Check.Equal(2, backup.Reviews!.Count);
        var json = MonthlyBackupCodec.Serialize(backup);
        Check.True(json.Contains("\"Reviews\"", StringComparison.Ordinal));
        var parsed = Check.OkValue(MonthlyBackupCodec.Parse(json));
        Check.NotNull(parsed.Reviews);
        Check.Equal(2, parsed.Reviews!.Count);
        var preview = Check.OkValue(source.InspectMonthlyBackup(parsed));
        Check.True(preview.ReplacesReviews);
        Check.Equal(2, preview.ReviewCount);

        // Import into a device whose current history is different (one other review).
        using var targetFixture = new ServiceFixture(new DateTime(2026, 5, 9, 8, 0, 0, DateTimeKind.Unspecified));
        var target = targetFixture.Service;
        Check.OkValue(target.AddItem(target.Today, "目标现有未完成记录"));
        targetFixture.Clock.Value = new DateTime(2026, 5, 10, 8, 0, 0, DateTimeKind.Unspecified);
        Check.Single(target.ProcessDueReviews());
        Check.Equal("目标现有未完成记录", target.GetRecentReviews().Single().Items.Single().Title);

        Check.OkValue(target.ImportMonthlyBackup(parsed));
        var reviews = target.GetRecentReviews();
        Check.Equal(2, reviews.Count);
        Check.SequenceEqual(new[] { "2026-05-09", "2026-05-08" }, reviews.Select(review => review.Date));
        Check.Equal(1, reviews.Sum(review => review.CompletedCount));
        Check.Equal(2, reviews.Sum(review => review.UnfinishedCount));
        Check.Equal(3, reviews.Sum(review => review.TotalCount));
        Check.True(reviews.Any(review => review.Items.Any(item => item.Title == "五月八日已完成" && item.IsCompleted)));
        Check.False(reviews.Any(review => review.Items.Any(item => item.Title == "目标现有未完成记录")));

        var reloaded = targetFixture.ReloadService();
        Check.Equal(2, reloaded.GetRecentReviews().Count);
        Check.Equal(1, reloaded.GetRecentReviews().Sum(review => review.CompletedCount));
        Check.Equal(2, reloaded.GetRecentReviews().Sum(review => review.UnfinishedCount));
    }

    public static void MonthlyBackup_OldBackupWithoutReviews_LeavesCurrentRecordSummary()
    {
        using var fixture = new ServiceFixture(new DateTime(2026, 5, 9, 8, 0, 0, DateTimeKind.Unspecified));
        var service = fixture.Service;
        Check.OkValue(service.AddItem(service.Today, "当前记录保留"));
        fixture.Clock.Value = new DateTime(2026, 5, 10, 8, 0, 0, DateTimeKind.Unspecified);
        Check.Single(service.ProcessDueReviews());
        var oldBackup = new MonthlyBackupDocument
        {
            Month = "2026-05",
            RangeStart = "2026-05-10",
            RangeEnd = "2026-05-31",
            ExportedAt = new DateTimeOffset(2026, 5, 9, 20, 0, 0, TimeSpan.FromHours(8)),
            Days = new Dictionary<string, DayPlan>(),
            Reviews = null,
            FutureReminders = null
        };
        var preview = Check.OkValue(service.InspectMonthlyBackup(oldBackup));
        Check.False(preview.ReplacesReviews);
        Check.Equal(0, preview.ReviewCount);
        Check.OkValue(service.ImportMonthlyBackup(oldBackup));
        var reviews = service.GetRecentReviews();
        Check.Single(reviews);
        Check.Equal("当前记录保留", reviews[0].Items.Single().Title);
        Check.Equal(1, reviews.Sum(review => review.UnfinishedCount));
    }
}
