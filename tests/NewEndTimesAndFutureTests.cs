using Rixu.Core;

namespace Rixu.Tests;

internal static class NewEndTimesAndFutureTests
{
    public static void NewEndTimes_AddUpdate_NoLegacyEnd_MaxTenAndStartConstraint()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var day = service.Today;

        var added = Check.OkValue(service.AddItem(day, "新模型事项", new TimeOnly(9, 0), new[] { new TimeOnly(10, 0), new TimeOnly(9, 30) }));
        Check.Null(added.End, "New API must never populate the removed legacy single End.");
        Check.SequenceEqual(new[] { new TimeOnly(9, 30), new TimeOnly(10, 0) }, added.Deadlines);

        Check.Fails(service.AddItem(day, "早于开始", new TimeOnly(9, 0), new[] { new TimeOnly(8, 59) }), "结束时间不能早于开始时间");
        Check.Fails(service.AddItem(day, "重复结束", null, new[] { new TimeOnly(10, 0), new TimeOnly(10, 0) }), "结束时间不能重复");
        var eleven = Enumerable.Range(1, 11).Select(hour => new TimeOnly(hour, 0)).ToList();
        Check.Fails(service.AddItem(day, "十一个结束", null, eleven), "最多只能设置 10 个结束时间");

        var ten = Enumerable.Range(1, 10).Select(hour => new TimeOnly(hour, 0)).Reverse().ToList();
        var boundary = Check.OkValue(service.AddItem(day, "十个结束时间", null, ten));
        Check.Equal(10, boundary.Deadlines.Count);
        Check.SequenceEqual(Enumerable.Range(1, 10).Select(hour => new TimeOnly(hour, 0)), boundary.Deadlines);

        var updated = service.UpdateItem(day, added.Id, "修改后", null, new[] { new TimeOnly(23, 0), new TimeOnly(7, 0) });
        Check.Ok(updated);
        var stored = service.GetDay(day)!.Items.Single(item => item.Id == added.Id);
        Check.Null(stored.End);
        Check.Null(stored.Start);
        Check.SequenceEqual(new[] { new TimeOnly(7, 0), new TimeOnly(23, 0) }, stored.Deadlines);

        var reloaded = fixture.ReloadService();
        var reloadedItem = reloaded.GetDay(day)!.Items.Single(item => item.Id == added.Id);
        Check.Null(reloadedItem.End);
        Check.SequenceEqual(new[] { new TimeOnly(7, 0), new TimeOnly(23, 0) }, reloadedItem.Deadlines);
        Check.Equal(0, reloaded.Data.FutureReminders.Count);
    }

    public static void LegacyEnd_MigratesIntoEndTimesWithoutLosingData()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var day = service.Today;
        Check.OkValue(service.AddItem(day, "旧模型", new TimeOnly(8, 0), new TimeOnly(11, 0), new[] { new TimeOnly(12, 0), new TimeOnly(9, 30) }));
        Check.NotNull(service.GetDay(day)!.Items.Single().End);
        service.MigrateLegacyEndTimes();
        var migrated = service.GetDay(day)!.Items.Single();
        Check.Null(migrated.End);
        Check.SequenceEqual(new[] { new TimeOnly(9, 30), new TimeOnly(11, 0), new TimeOnly(12, 0) }, migrated.Deadlines);
        var reloaded = fixture.ReloadService();
        Check.Null(reloaded.GetDay(day)!.Items.Single().End);
        Check.SequenceEqual(new[] { new TimeOnly(9, 30), new TimeOnly(11, 0), new TimeOnly(12, 0) }, reloaded.GetDay(day)!.Items.Single().Deadlines);
    }

    public static void FutureReminder_AddUpdateDelete_ValidationAndPersistence()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0)); // 2026-05-10 08:00
        var service = fixture.Service;
        var first = Check.OkValue(service.AddFutureReminder("吃药", new DateTime(2026, 5, 10, 9, 0, 0), 30, 3));
        Check.Equal("吃药", first.Title);
        Check.Equal(new DateTime(2026, 5, 10, 9, 0, 0), first.RemindAt);
        Check.Equal(30, first.IntervalMinutes);
        Check.Equal(3, first.RepeatCount);
        Check.Equal(1, service.GetFutureReminders().Count);
        var may10Occurrences = service.GetFutureReminderOccurrences(new DateOnly(2026, 5, 10));
        Check.Equal(3, may10Occurrences.Count);
        Check.SequenceEqual(
            new[]
            {
                new DateTime(2026, 5, 10, 9, 0, 0),
                new DateTime(2026, 5, 10, 9, 30, 0),
                new DateTime(2026, 5, 10, 10, 0, 0)
            },
            may10Occurrences.Select(occurrence => occurrence.At));
        Check.Equal("吃药", may10Occurrences[0].Title);
        Check.Equal(0, may10Occurrences[0].Index);
        Check.Equal(3, may10Occurrences[0].RepeatCount);
        Check.Equal(0, service.GetFutureReminderOccurrences(new DateOnly(2026, 5, 9)).Count);

        var reloaded = fixture.ReloadService();
        var persisted = Check.Single(reloaded.GetFutureReminders());
        Check.Equal(first.Id, persisted.Id);
        Check.Equal(3, persisted.RepeatCount);
        Check.Equal(30, persisted.IntervalMinutes);

        Check.Fails(service.AddFutureReminder(" ", new DateTime(2026, 5, 10, 9, 0, 0), 30, 1), "名称不能为空");
        Check.Fails(service.AddFutureReminder("过去", new DateTime(2026, 5, 10, 7, 59, 0), 30, 1), "晚于当前时间");
        Check.Fails(service.AddFutureReminder("零间隔多次", new DateTime(2026, 5, 10, 9, 0, 0), 0, 2), "至少为 1");
        Check.Fails(service.AddFutureReminder("负间隔", new DateTime(2026, 5, 10, 9, 0, 0), -1, 1), "10080");
        Check.Fails(service.AddFutureReminder("零次", new DateTime(2026, 5, 10, 9, 0, 0), 30, 0), "1 到 100");
        Check.Fails(service.AddFutureReminder("超次", new DateTime(2026, 5, 10, 9, 0, 0), 30, 101), "1 到 100");
        Check.Equal(1, service.GetFutureReminders().Count);

        Check.Ok(service.UpdateFutureReminder(first.Id, "复诊", new DateTime(2026, 5, 11, 10, 15, 0), 45, 2));
        var updated = Check.Single(service.GetFutureReminders());
        Check.Equal("复诊", updated.Title);
        Check.Equal(new DateTime(2026, 5, 11, 10, 15, 0), updated.RemindAt);
        Check.Equal(45, updated.IntervalMinutes);
        Check.Equal(2, updated.RepeatCount);
        Check.Equal(0, service.GetFutureReminderOccurrences(new DateOnly(2026, 5, 10)).Count);
        var movedOccurrences = service.GetFutureReminderOccurrences(new DateOnly(2026, 5, 11));
        Check.Equal(2, movedOccurrences.Count);
        Check.Equal(new DateTime(2026, 5, 11, 10, 15, 0), movedOccurrences[0].At);
        Check.Equal(new DateTime(2026, 5, 11, 11, 0, 0), movedOccurrences[1].At);

        var single = Check.OkValue(service.AddFutureReminder("单次", new DateTime(2026, 5, 12, 8, 0, 0), 0, 1));
        Check.Equal(2, service.GetFutureReminders().Count);
        Check.Equal(3, service.GetFutureReminderOccurrencesFrom(new DateOnly(2026, 5, 11)).Count);
        Check.Ok(service.DeleteFutureReminder(single.Id));
        Check.Equal("复诊", Check.Single(service.GetFutureReminders()).Title);
        Check.Equal(2, service.GetFutureReminderOccurrencesFrom(new DateOnly(2026, 5, 11)).Count);
        Check.Fails(service.DeleteFutureReminder(single.Id), "未找到");
    }

    public static void MonthlyBackup_IncludesFutureReminders_AndImportRestoresOnlyWhenSupported()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var reminder = Check.OkValue(service.AddFutureReminder("未来事件提醒A", new DateTime(2026, 5, 10, 9, 0, 0), 30, 3));

        var backup = Check.OkValue(service.CreateMonthlyBackup());
        Check.NotNull(backup.FutureReminders);
        var copied = Check.Single(backup.FutureReminders!);
        Check.Equal(reminder.Id, copied.Id);
        Check.Equal("未来事件提醒A", copied.Title);
        Check.Equal(30, copied.IntervalMinutes);
        Check.Equal(3, copied.RepeatCount);

        var json = MonthlyBackupCodec.Serialize(backup);
        Check.Contains("未来事件提醒A", json);
        var parsed = Check.OkValue(MonthlyBackupCodec.Parse(json));
        Check.Equal(1, parsed.FutureReminders!.Count);

        var preview = Check.OkValue(service.InspectMonthlyBackup(parsed));
        Check.Equal(1, preview.FutureReminderCount);
        Check.True(preview.ReplacesFutureReminders);

        // Change current reminders before confirming the import snapshot.
        Check.Ok(service.UpdateFutureReminder(reminder.Id, "已被修改", new DateTime(2026, 5, 11, 9, 0, 0), 10, 1));
        Check.OkValue(service.AddFutureReminder("导入前新增", new DateTime(2026, 5, 12, 9, 0, 0), 0, 1));
        Check.Equal(2, service.GetFutureReminders().Count);
        Check.OkValue(service.ImportMonthlyBackup(parsed));
        var restored = Check.Single(service.GetFutureReminders());
        Check.Equal(reminder.Id, restored.Id);
        Check.Equal("未来事件提醒A", restored.Title);
        Check.Equal(new DateTime(2026, 5, 10, 9, 0, 0), restored.RemindAt);
        Check.Equal(30, restored.IntervalMinutes);
        Check.Equal(3, restored.RepeatCount);

        // Old backups without FutureReminders (JSON field absent => null) leave current reminders intact.
        var oldBackup = new MonthlyBackupDocument { Month = "2026-05", Days = new Dictionary<string, DayPlan>(), FutureReminders = null };
        var oldPreview = Check.OkValue(service.InspectMonthlyBackup(oldBackup));
        Check.False(oldPreview.ReplacesFutureReminders);
        Check.OkValue(service.ImportMonthlyBackup(oldBackup));
        Check.Equal("未来事件提醒A", Check.Single(service.GetFutureReminders()).Title);
        Check.Equal(1, fixture.ReloadService().GetFutureReminders().Count);
        Check.Equal(3, fixture.ReloadService().GetFutureReminders()[0].RepeatCount);
    }
}
