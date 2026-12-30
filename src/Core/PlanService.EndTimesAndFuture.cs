// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 结束时间与未来事件提醒领域扩展（partial）：MigrateLegacyEndTimes 将旧单独 End 迁入 Deadlines，
// 并提供事项开始/结束时间规则及 FutureReminder 的增改删校验与持久化操作。
// 维护要点：旧 End 字段仅兼容保留，新数据不写旧字段；未来提醒是全局独立实体，不随日期/文本复制。
// ============================================================================
using System.Globalization;

namespace Rixu.Core;

public sealed partial class PlanService
{
    // ---- End times (the renamed completion deadlines): up to ten per item, no legacy single End ----

    public OperationResult<PlanItem> AddItem(DateOnly date, string title, TimeOnly? start, IReadOnlyList<TimeOnly>? endTimes)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var today = DateOnly.FromDateTime(now);
        var dateError = GetEditError(date, today);
        if (dateError is not null)
        {
            return OperationResult<PlanItem>.Fail(dateError);
        }

        var fieldError = ValidateEndTimesFields(title, start, endTimes, out var normalizedTitle, out var normalizedEndTimes);
        if (fieldError is not null)
        {
            return OperationResult<PlanItem>.Fail(fieldError);
        }

        var key = DateKey(date);
        if (!Data.Days.TryGetValue(key, out var day) || day is null)
        {
            day = new DayPlan();
            Data.Days[key] = day;
        }

        day.Items ??= new List<PlanItem>();
        var item = new PlanItem
        {
            Id = PlannerRules.NewId(),
            Title = normalizedTitle,
            Start = start,
            End = null,
            Deadlines = normalizedEndTimes,
            IsCompleted = false,
            CompletedAt = null
        };
        day.Items.Add(item);
        FinalizeDue(now, date);
        Repository.Save();
        return OperationResult<PlanItem>.Ok(PlannerRules.CloneItem(item));
    }

    public OperationResult UpdateItem(DateOnly date, string id, string title, TimeOnly? start, IReadOnlyList<TimeOnly>? endTimes)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var today = DateOnly.FromDateTime(now);
        var dateError = GetEditError(date, today);
        if (dateError is not null)
        {
            return OperationResult.Fail(dateError);
        }

        var fieldError = ValidateEndTimesFields(title, start, endTimes, out var normalizedTitle, out var normalizedEndTimes);
        if (fieldError is not null)
        {
            return OperationResult.Fail(fieldError);
        }

        var item = FindItem(GetDay(date), id);
        if (item is null)
        {
            return OperationResult.Fail("未找到该事项。");
        }

        item.Title = normalizedTitle;
        item.Start = start;
        item.End = null;
        item.Deadlines = normalizedEndTimes;
        FinalizeDue(now, date);
        Repository.Save();
        return OperationResult.Ok();
    }

    /// <summary>Moves a v1.5 single legacy End into the new end-times list on app start.</summary>
    public int MigrateLegacyEndTimes()
    {
        var changed = 0;
        foreach (var day in Data.Days.Values)
        {
            if (day?.Items is null)
            {
                continue;
            }

            foreach (var item in day.Items)
            {
                if (item?.End is not TimeOnly legacyEnd)
                {
                    continue;
                }

                var merged = (item.Deadlines ?? new List<TimeOnly>()).ToList();
                merged.Add(legacyEnd);
                item.Deadlines = merged.Distinct().OrderBy(time => time).Take(PlannerRules.MaxDeadlinesPerItem).ToList();
                item.End = null;
                changed++;
            }
        }

        if (changed > 0)
        {
            Repository.Save();
        }

        return changed;
    }

    private static string? ValidateEndTimesFields(
        string? title,
        TimeOnly? start,
        IReadOnlyList<TimeOnly>? endTimes,
        out string normalizedTitle,
        out List<TimeOnly> normalizedEndTimes)
    {
        normalizedTitle = string.Empty;
        normalizedEndTimes = new List<TimeOnly>();
        if (string.IsNullOrWhiteSpace(title))
        {
            return "事项标题不能为空。";
        }

        var trimmedTitle = title.Trim();
        if (new StringInfo(trimmedTitle).LengthInTextElements > PlannerRules.MaxTitleLength)
        {
            return "事项标题不能超过 80 个字。";
        }

        if (endTimes is null || endTimes.Count == 0)
        {
            normalizedTitle = trimmedTitle;
            return null;
        }

        if (endTimes.Count > PlannerRules.MaxDeadlinesPerItem)
        {
            return "每个事项最多只能设置 10 个结束时间。";
        }

        var sorted = new List<TimeOnly>(endTimes);
        sorted.Sort();
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i] == sorted[i - 1])
            {
                return "结束时间不能重复。";
            }
        }

        if (start.HasValue && sorted[0] < start.Value)
        {
            return "结束时间不能早于开始时间。";
        }

        normalizedTitle = trimmedTitle;
        normalizedEndTimes = sorted;
        return null;
    }

    // ---- Standalone future event reminders (date/time + interval minutes + repeat count) ----

    public IReadOnlyList<FutureReminder> GetFutureReminders() =>
        Data.FutureReminders
            .Where(reminder => reminder is not null)
            .OrderBy(reminder => reminder.RemindAt)
            .ThenBy(reminder => reminder.Title, StringComparer.Ordinal)
            .Select(CloneFutureReminder)
            .ToList()
            .AsReadOnly();

    /// <summary>
    /// Expands active future-event reminders into concrete occurrences for the inclusive date
    /// range. Repeating reminders contribute every occurrence that falls on those dates; the
    /// result is ordered by time so the calendar and Today page can show events before tasks.
    /// </summary>
    public IReadOnlyList<FutureReminderOccurrence> GetFutureReminderOccurrences(DateOnly fromDate, DateOnly toDate)
    {
        if (toDate < fromDate)
        {
            return Array.Empty<FutureReminderOccurrence>();
        }

        var fromAt = fromDate.ToDateTime(TimeOnly.MinValue);
        var toExclusive = toDate.DayNumber == DateOnly.MaxValue.DayNumber
            ? DateTime.MaxValue
            : toDate.AddDays(1).ToDateTime(TimeOnly.MinValue);
        return CollectFutureOccurrences(fromAt, toExclusive);
    }

    /// <summary>Occurrences for one date, used by the Today page and its conflict ordering.</summary>
    public IReadOnlyList<FutureReminderOccurrence> GetFutureReminderOccurrences(DateOnly date) =>
        GetFutureReminderOccurrences(date, date);

    /// <summary>
    /// All active future-event occurrences whose date is on or after <paramref name="fromDate"/>.
    /// Plan page uses this to show event-only dates that are farther ahead than the editable window.
    /// </summary>
    public IReadOnlyList<FutureReminderOccurrence> GetFutureReminderOccurrencesFrom(DateOnly fromDate) =>
        CollectFutureOccurrences(fromDate.ToDateTime(TimeOnly.MinValue), null);

    private IReadOnlyList<FutureReminderOccurrence> CollectFutureOccurrences(DateTime fromAt, DateTime? toExclusive)
    {
        var result = new List<FutureReminderOccurrence>();
        foreach (var reminder in Data.FutureReminders)
        {
            if (reminder is null || string.IsNullOrWhiteSpace(reminder.Title))
            {
                continue;
            }

            var repeatCount = Math.Max(1, reminder.RepeatCount);
            for (var index = 0; index < repeatCount; index++)
            {
                var at = reminder.RemindAt.AddMinutes((long)Math.Max(0, reminder.IntervalMinutes) * index);
                if (at < fromAt)
                {
                    continue;
                }

                if (toExclusive.HasValue && at >= toExclusive.Value)
                {
                    break;
                }

                result.Add(new FutureReminderOccurrence(
                    reminder.Id,
                    reminder.Title,
                    at,
                    index,
                    reminder.RepeatCount,
                    reminder.IntervalMinutes));
            }
        }

        return result
            .OrderBy(occurrence => occurrence.At)
            .ThenBy(occurrence => occurrence.Title, StringComparer.Ordinal)
            .ThenBy(occurrence => occurrence.ReminderId, StringComparer.Ordinal)
            .ThenBy(occurrence => occurrence.Index)
            .ToList()
            .AsReadOnly();
    }

    public OperationResult<FutureReminder> AddFutureReminder(string title, DateTime remindAt, int intervalMinutes, int repeatCount)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var error = ValidateFutureReminder(title, remindAt, intervalMinutes, repeatCount, now, out var normalizedTitle, out var normalizedAt);
        if (error is not null)
        {
            return OperationResult<FutureReminder>.Fail(error);
        }

        var reminder = new FutureReminder
        {
            Id = PlannerRules.NewId(),
            Title = normalizedTitle,
            RemindAt = normalizedAt,
            IntervalMinutes = intervalMinutes,
            RepeatCount = repeatCount
        };
        Data.FutureReminders.Add(reminder);
        Repository.Save();
        return OperationResult<FutureReminder>.Ok(CloneFutureReminder(reminder));
    }

    public OperationResult UpdateFutureReminder(string id, string title, DateTime remindAt, int intervalMinutes, int repeatCount)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var error = ValidateFutureReminder(title, remindAt, intervalMinutes, repeatCount, now, out var normalizedTitle, out var normalizedAt);
        if (error is not null)
        {
            return OperationResult.Fail(error);
        }

        var reminder = Data.FutureReminders.FirstOrDefault(candidate => candidate is not null && candidate.Id == id);
        if (reminder is null)
        {
            return OperationResult.Fail("未找到这个未来事件提醒。");
        }

        reminder.Title = normalizedTitle;
        reminder.RemindAt = normalizedAt;
        reminder.IntervalMinutes = intervalMinutes;
        reminder.RepeatCount = repeatCount;
        Repository.Save();
        return OperationResult.Ok();
    }

    public OperationResult DeleteFutureReminder(string id)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var reminder = Data.FutureReminders.FirstOrDefault(candidate => candidate is not null && candidate.Id == id);
        if (reminder is null)
        {
            return OperationResult.Fail("未找到这个未来事件提醒。");
        }

        // Keep the configured future event in permanent history before removing it from the
        // active list; Repository.Save below then marks the archived record as deleted.
        try
        {
            Repository.HistoryArchive.SyncFutureEvents(Data.FutureReminders, new DateTimeOffset(now));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Future-event archive capture before delete failed: {ex}");
        }

        Data.FutureReminders.Remove(reminder);
        Repository.Save();
        return OperationResult.Ok();
    }

    private string? ValidateFutureReminder(
        string? title,
        DateTime remindAt,
        int intervalMinutes,
        int repeatCount,
        DateTime now,
        out string normalizedTitle,
        out DateTime normalizedAt)
    {
        normalizedTitle = string.Empty;
        normalizedAt = default;
        if (string.IsNullOrWhiteSpace(title))
        {
            return "提醒名称不能为空。";
        }

        var trimmed = title.Trim();
        if (new StringInfo(trimmed).LengthInTextElements > PlannerRules.MaxTitleLength)
        {
            return "提醒名称不能超过 80 个字。";
        }

        if (intervalMinutes < 0 || intervalMinutes > PlannerRules.MaxFutureIntervalMinutes)
        {
            return "间隔分钟必须在 0 到 10080 之间。";
        }

        if (repeatCount < 1 || repeatCount > PlannerRules.MaxFutureRepeatCount)
        {
            return "提醒次数必须在 1 到 100 次之间。";
        }

        if (repeatCount > 1 && intervalMinutes < 1)
        {
            return "提醒次数大于 1 时，间隔分钟至少为 1。";
        }

        normalizedAt = new DateTime(remindAt.Year, remindAt.Month, remindAt.Day, remindAt.Hour, remindAt.Minute, 0, DateTimeKind.Unspecified);
        if (normalizedAt <= now)
        {
            return "提醒时间必须晚于当前时间，请选择未来的日期和时刻。";
        }

        normalizedTitle = trimmed;
        return null;
    }

    private static FutureReminder CloneFutureReminder(FutureReminder reminder) => new()
    {
        Id = reminder.Id,
        Title = reminder.Title,
        RemindAt = reminder.RemindAt,
        IntervalMinutes = reminder.IntervalMinutes,
        RepeatCount = reminder.RepeatCount
    };
}
