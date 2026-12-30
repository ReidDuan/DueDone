using Rixu.Core;

namespace Rixu.Tests;

internal static class HorizonReminderTests
{
    public static void Horizon_FollowsRemainingDaysInMonth_IncludingToday()
    {
        var cases = new (DateTime now, int expectedDays)[]
        {
            (new DateTime(2026, 2, 10, 8, 0, 0, DateTimeKind.Unspecified), 50),
            (new DateTime(2028, 2, 10, 8, 0, 0, DateTimeKind.Unspecified), 51),
            (new DateTime(2026, 4, 10, 8, 0, 0, DateTimeKind.Unspecified), 52),
            (new DateTime(2026, 5, 10, 8, 0, 0, DateTimeKind.Unspecified), 52),
            (new DateTime(2026, 5, 31, 8, 0, 0, DateTimeKind.Unspecified), 31),
            (new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Unspecified), 61)
        };

        foreach (var (now, expectedDays) in cases)
        {
            using var fixture = new ServiceFixture(now);
            var service = fixture.Service;
            Check.Equal(expectedDays, service.Data.Settings.PlanningHorizonDays,
                $"Horizon length for {now:yyyy-MM-dd} should cover today through the end of next month.");
            Check.Equal(service.Today.AddDays(expectedDays - 1), service.HorizonEnd);
            var nextMonthFirst = new DateOnly(now.Year, now.Month, 1).AddMonths(1);
            Check.True(service.IsWithinPlanningRange(nextMonthFirst), "Next month must be selectable for planning.");
            Check.OkValue(service.AddItem(nextMonthFirst, "下月提前安排"));
            Check.True(service.IsWithinPlanningRange(service.HorizonEnd));
            Check.False(service.IsWithinPlanningRange(service.HorizonEnd.AddDays(1)));
            Check.OkValue(service.AddItem(service.HorizonEnd, "下月末窗口的最后一天"));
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
        Check.Equal(29, service.Data.Settings.PlanningHorizonDays);
        Check.Equal(new DateOnly(2026, 2, 28), service.HorizonEnd);
        Check.True(service.IsWithinPlanningRange(new DateOnly(2026, 2, 1)), "On the last day of January the whole next month is editable.");
        var storedReminder = Check.OkValue(service.AddItem(new DateOnly(2026, 2, 1), "下月可安排"));
        Check.Fails(service.AddItem(new DateOnly(2026, 3, 1), "超出下月末"), "不在可安排范围");

        // Keep a next-month schedule while the calendar rolls into that month.
        var storedDate = new DateOnly(2026, 2, 1);

        fixture.Clock.Value = new DateTime(2026, 2, 1, 8, 0, 0, DateTimeKind.Unspecified);
        Check.Equal(0, service.ProcessDueReviews().Count);
        Check.Equal(59, service.Data.Settings.PlanningHorizonDays);
        Check.Equal(new DateOnly(2026, 3, 31), service.HorizonEnd);
        Check.True(service.HasItems(storedDate), "Changing month must not delete the preplanned next-month date.");
        Check.True(service.IsWithinPlanningRange(storedDate));
        Check.Equal("下月可安排", service.GetDay(storedDate)!.Items.Single().Title);
        Check.Equal(storedReminder.Id, service.GetDay(storedDate)!.Items.Single().Id);

        var reloaded = fixture.ReloadService();
        Check.Equal(59, reloaded.Data.Settings.PlanningHorizonDays);
        Check.True(reloaded.HasItems(storedDate));

        fixture.Clock.Value = new DateTime(2026, 2, 2, 8, 0, 0, DateTimeKind.Unspecified);
        var created = service.ProcessDueReviews();
        Check.Single(created);
        Check.Equal("下月可安排", created[0].Items.Single().Title);
        Check.Equal("2026-02-01", created[0].Date);
        Check.Equal(58, service.Data.Settings.PlanningHorizonDays);
        Check.Equal(new DateOnly(2026, 3, 31), service.HorizonEnd);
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
