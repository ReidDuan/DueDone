using Rixu.Core;

namespace Rixu.Tests;

internal static class HorizonReminderTests
{
    public static void Horizon_FollowsRemainingDaysInMonth_IncludingToday()
    {
        var cases = new (DateTime now, int expectedDays)[]
        {
            (new DateTime(2026, 2, 10, 8, 0, 0, DateTimeKind.Unspecified), 19),
            (new DateTime(2028, 2, 10, 8, 0, 0, DateTimeKind.Unspecified), 20),
            (new DateTime(2026, 4, 10, 8, 0, 0, DateTimeKind.Unspecified), 21),
            (new DateTime(2026, 5, 10, 8, 0, 0, DateTimeKind.Unspecified), 22),
            (new DateTime(2026, 5, 31, 8, 0, 0, DateTimeKind.Unspecified), 1),
            (new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Unspecified), 31)
        };

        foreach (var (now, expectedDays) in cases)
        {
            using var fixture = new ServiceFixture(now);
            var service = fixture.Service;
            Check.Equal(expectedDays, service.Data.Settings.PlanningHorizonDays,
                $"Horizon length for {now:yyyy-MM-dd} should be remaining days in the month including today.");
            Check.Equal(service.Today.AddDays(expectedDays - 1), service.HorizonEnd);
            Check.True(service.IsWithinPlanningRange(service.HorizonEnd));
            Check.False(service.IsWithinPlanningRange(service.HorizonEnd.AddDays(1)));
            Check.OkValue(service.AddItem(service.HorizonEnd, "本月天数窗口的最后一天"));
            Check.Fails(service.AddItem(service.HorizonEnd.AddDays(1), "范围外"), "不在可安排范围");
            var reloaded = fixture.ReloadService();
            Check.Equal(expectedDays, reloaded.Data.Settings.PlanningHorizonDays);
            Check.Equal(service.HorizonEnd, reloaded.HorizonEnd);
        }
    }

    public static void Horizon_ChangesWithMonth_AndStoredDataIsNeverDeleted()
    {
        using var fixture = new ServiceFixture(new DateTime(2026, 1, 31, 8, 0, 0, DateTimeKind.Unspecified));
        var service = fixture.Service;
        Check.Equal(1, service.Data.Settings.PlanningHorizonDays);
        Check.Equal(new DateOnly(2026, 1, 31), service.HorizonEnd);
        Check.Fails(service.AddItem(new DateOnly(2026, 2, 1), "下月不在窗口"), "不在可安排范围");

        // Simulate an already stored next-month schedule (e.g. data created by an older version).
        var storedDate = new DateOnly(2026, 2, 1);
        service.Data.Days[PlanService.DateKey(storedDate)] = new DayPlan
        {
            Items = new List<PlanItem> { new() { Id = "stored-feb1", Title = "下月已存安排" } }
        };

        fixture.Clock.Value = new DateTime(2026, 2, 1, 8, 0, 0, DateTimeKind.Unspecified);
        service.ProcessDueReviews();
        Check.Equal(28, service.Data.Settings.PlanningHorizonDays);
        Check.Equal(new DateOnly(2026, 2, 28), service.HorizonEnd);
        Check.True(service.HasItems(storedDate), "Changing month must not delete stored schedules outside the new window.");
        Check.True(service.IsWithinPlanningRange(storedDate));
        Check.Equal("stored-feb1", service.GetDay(storedDate)!.Items.Single().Id);

        var reloaded = fixture.ReloadService();
        Check.Equal(28, reloaded.Data.Settings.PlanningHorizonDays);
        Check.True(reloaded.HasItems(storedDate));

        fixture.Clock.Value = new DateTime(2026, 2, 2, 8, 0, 0, DateTimeKind.Unspecified);
        service.ProcessDueReviews();
        Check.Equal(27, service.Data.Settings.PlanningHorizonDays);
        Check.Equal(new DateOnly(2026, 2, 28), service.HorizonEnd);
        Check.True(service.HasItems(storedDate), "The stored Feb 1 schedule remains in history after being settled.");
    }

    public static void SettingsUpdates_ProcessDueReviewsBeforeChangingSettings()
    {
        using (var fixture = new ServiceFixture(TestTime.At(0, 8, 0)))
        {
            var service = fixture.Service;
            var day = service.Today;
            Check.Ok(service.UpdateSettlementTime(new TimeOnly(9, 0)));
            Check.Ok(service.AddItem(day, "到点事项", new TimeOnly(8, 30), new TimeOnly(9, 0)));
            fixture.Clock.Value = TestTime.At(0, 9, 0);

            Check.Ok(service.UpdateUiStyle(UiStyleIds.Cool));
            Check.True(service.IsFinalized(day), "Updating the UI style should settle due days first.");
            Check.NotNull(service.GetReview(day));
            Check.Equal(UiStyleIds.Cool, service.Data.Settings.UiStyle);
            Check.Ok(service.UpdateBackupFolder("  content://rixu.test/tree/backup  "));
            Check.Equal("content://rixu.test/tree/backup", service.Data.Settings.BackupFolder);
        }

        using (var fixture = new ServiceFixture(TestTime.At(0, 8, 0)))
        {
            var service = fixture.Service;
            var day = service.Today;
            Check.Ok(service.UpdateSettlementTime(new TimeOnly(9, 0)));
            Check.Ok(service.AddItem(day, "到点事项", new TimeOnly(8, 30), new TimeOnly(9, 0)));
            fixture.Clock.Value = TestTime.At(0, 9, 0);

            Check.Ok(service.UpdateReminder(false, new TimeOnly(7, 5)));
            Check.True(service.IsFinalized(day), "Updating the reminder should settle due days first.");
            Check.NotNull(service.GetReview(day));
            Check.False(service.Data.Settings.ReminderEnabled);
            Check.Equal("07:05", service.Data.Settings.ReminderTime);
        }
    }

    public static void Reminder_PersistsEnabledFlagAndZeroPaddedTime()
    {
        using var fixture = new ServiceFixture();
        var service = fixture.Service;

        Check.Ok(service.UpdateReminder(false, new TimeOnly(7, 5)));
        Check.False(service.Data.Settings.ReminderEnabled);
        Check.Equal("07:05", service.Data.Settings.ReminderTime);
        var reloaded = fixture.ReloadService();
        Check.False(reloaded.Data.Settings.ReminderEnabled);
        Check.Equal("07:05", reloaded.Data.Settings.ReminderTime);

        Check.Ok(service.UpdateReminder(true, new TimeOnly(23, 59)));
        Check.True(service.Data.Settings.ReminderEnabled);
        Check.Equal("23:59", service.Data.Settings.ReminderTime);
        reloaded = fixture.ReloadService();
        Check.True(reloaded.Data.Settings.ReminderEnabled);
        Check.Equal("23:59", reloaded.Data.Settings.ReminderTime);

        Check.Ok(service.UpdateReminder(false, new TimeOnly(0, 0)));
        Check.Equal("00:00", service.Data.Settings.ReminderTime);
        Check.Ok(service.UpdateReminder(true, new TimeOnly(6, 7, 45)));
        Check.Equal("06:07", service.Data.Settings.ReminderTime,
            "Reminder persistence has minute precision and must truncate seconds.");
    }
}
