// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 日程领域核心（partial 主文件）：持有 Repository、可注入时钟（测试用）、Today/HorizonEnd；
// HorizonEnd 为本月最后一天（剩余天数窗口含今天）；负责日视图/可编辑判定、增删改勾选、每日结算与30天清理、
// 设置更新、复制（下一天/剩余天，覆盖需显式 overwriteExisting）、保存与错误 Result。
// 维护要点：每次写操作先结算/校验再修改并 Repository.Save；已结算日锁定；页面只通过此服务改数据。
// ============================================================================
using System.Globalization;

namespace Rixu.Core;

public sealed partial class PlanService
{
    private readonly Func<DateTime> _clock;

    public PlanService(PlanRepository repository, Func<DateTime>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        Repository = repository;
        _clock = clock ?? (() => DateTime.Now);
        PlannerRules.Normalize(Repository.Data);
        SyncCurrentHorizonDays(Now);
    }

    public PlanRepository Repository { get; }

    public PlannerData Data => Repository.Data;

    public DateTime Now => _clock();

    public DateOnly Today => DateOnly.FromDateTime(Now);

    public DateOnly HorizonEnd => Today.AddDays(CurrentHorizonDays - 1);

    /// <summary>
    /// Remaining days in the current calendar month, including today. On the last day
    /// of a month the window is just that one day; it never spills into the next month.
    /// </summary>
    private int CurrentHorizonDays => DateTime.DaysInMonth(Today.Year, Today.Month) - Today.Day + 1;

    private bool SyncCurrentHorizonDays(DateTime now)
    {
        var days = DateTime.DaysInMonth(now.Year, now.Month) - now.Day + 1;
        if (Data.Settings.PlanningHorizonDays == days)
        {
            return false;
        }

        Data.Settings.PlanningHorizonDays = days;
        return true;
    }

    public static string DateKey(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateOnly ParseDate(string dateKey)
    {
        if (!PlannerRules.TryParseDateKey(dateKey, out var date))
        {
            throw new FormatException("日期必须使用 yyyy-MM-dd 格式。");
        }

        return date;
    }

    public DayPlan? GetDay(DateOnly date) =>
        Data.Days.TryGetValue(DateKey(date), out var day) ? day : null;

    /// <summary>
    /// Returns an isolated read-only snapshot. Items with any time information (Start, End, or at
    /// least one Deadline) come first, ordered stably by Start ?? End ?? first Deadline; items
    /// without any time information follow in their original order. Neither the collection nor its
    /// items can be used to mutate the plan stored in the service.
    /// </summary>
    public IReadOnlyList<PlanItem> GetItemsForDisplay(DateOnly date)
    {
        var day = GetDay(date);
        if (day?.Items is null || day.Items.Count == 0)
        {
            return Array.Empty<PlanItem>();
        }

        var timed = new List<PlanItem>();
        var untimed = new List<PlanItem>();
        foreach (var item in day.Items)
        {
            if (item is null)
            {
                continue;
            }

            if (item.HasTime)
            {
                timed.Add(PlannerRules.CloneItem(item));
            }
            else
            {
                untimed.Add(PlannerRules.CloneItem(item));
            }
        }

        // OrderBy is a stable sort, so items with equal sort keys keep their insertion order.
        var ordered = timed.OrderBy(item => item.Start ?? item.End ?? item.Deadlines[0]).ToList();
        ordered.AddRange(untimed);
        return ordered.AsReadOnly();
    }

    public bool HasItems(DateOnly date)
    {
        var day = GetDay(date);
        return day?.Items is { Count: > 0 };
    }

    public bool IsFinalized(DateOnly date) =>
        Data.Reviews.ContainsKey(DateKey(date));

    public DayReview? GetReview(DateOnly date)
    {
        return Data.Reviews.TryGetValue(DateKey(date), out var review) && review is not null
            ? PlannerRules.CloneReview(review)
            : null;
    }

    public bool IsWithinPlanningRange(DateOnly date)
    {
        var today = Today;
        return date >= today && date <= today.AddDays(CurrentHorizonDays - 1);
    }

    public bool CanEdit(DateOnly date) =>
        IsWithinPlanningRange(date) && !IsFinalized(date);

    /// <summary>
    /// The global daily settlement moment. "00:00" means the end of the date, i.e. next midnight;
    /// every other setting is that local clock time on the date itself. Item times and deadlines
    /// never move this moment.
    /// </summary>
    public DateTime GetSettlementTime(DateOnly date)
    {
        var settlementAt = GetSettlementClockTime();
        return settlementAt == TimeOnly.MinValue
            ? date.AddDays(1).ToDateTime(TimeOnly.MinValue)
            : date.ToDateTime(settlementAt);
    }

    private TimeOnly GetSettlementClockTime() =>
        PlannerRules.TryParseClockTime(Data.Settings.SettlementTime, out var settlementAt)
            ? settlementAt
            : TimeOnly.MinValue;

    /// <summary>
    /// Settles every due, non-empty, not-yet-reviewed date and enforces the 30-day retention
    /// window. Newly created reviews are returned in ascending date order. A save occurs once,
    /// and only when this call changed data; calling again is therefore idempotent.
    /// </summary>
    public IReadOnlyList<DayReview> ProcessDueReviews()
    {
        var created = SettleDueReviewsAndCleanup(Now);
        return created.AsReadOnly();
    }

    /// <summary>Recent reviews in descending date order.</summary>
    public IReadOnlyList<DayReview> GetRecentReviews()
    {
        var result = new List<DayReview>(Data.Reviews.Count);
        foreach (var pair in Data.Reviews.OrderByDescending(pair => pair.Key, StringComparer.Ordinal))
        {
            if (pair.Value is not null)
            {
                result.Add(PlannerRules.CloneReview(pair.Value));
            }
        }

        return result.AsReadOnly();
    }

    public OperationResult<PlanItem> AddItem(
        DateOnly date,
        string title,
        TimeOnly? start = null,
        TimeOnly? end = null,
        IReadOnlyList<TimeOnly>? deadlines = null)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var today = DateOnly.FromDateTime(now);

        var dateError = GetEditError(date, today);
        if (dateError is not null)
        {
            return OperationResult<PlanItem>.Fail(dateError);
        }

        var fieldError = ValidateItemFields(
            title,
            start,
            end,
            deadlines,
            out var normalizedTitle,
            out var normalizedDeadlines);
        if (fieldError is not null)
        {
            return OperationResult<PlanItem>.Fail(fieldError);
        }

        var existingDay = GetDay(date);
        var key = DateKey(date);
        if (existingDay is null)
        {
            existingDay = new DayPlan();
            Data.Days[key] = existingDay;
        }
        else if (existingDay.Items is null)
        {
            existingDay.Items = new List<PlanItem>();
        }

        var item = new PlanItem
        {
            Id = PlannerRules.NewId(),
            Title = normalizedTitle,
            Start = start,
            End = end,
            Deadlines = normalizedDeadlines,
            IsCompleted = false,
            CompletedAt = null
        };

        existingDay.Items.Add(item);
        FinalizeDue(now, date);
        Repository.Save();
        return OperationResult<PlanItem>.Ok(PlannerRules.CloneItem(item));
    }

    public OperationResult UpdateItem(
        DateOnly date,
        string id,
        string title,
        TimeOnly? start,
        TimeOnly? end,
        IReadOnlyList<TimeOnly>? deadlines = null)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var today = DateOnly.FromDateTime(now);

        var dateError = GetEditError(date, today);
        if (dateError is not null)
        {
            return OperationResult.Fail(dateError);
        }

        var fieldError = ValidateItemFields(
            title,
            start,
            end,
            deadlines,
            out var normalizedTitle,
            out var normalizedDeadlines);
        if (fieldError is not null)
        {
            return OperationResult.Fail(fieldError);
        }

        var day = GetDay(date);
        var item = FindItem(day, id);
        if (item is null)
        {
            return OperationResult.Fail("未找到该事项。");
        }

        item.Title = normalizedTitle;
        item.Start = start;
        item.End = end;
        item.Deadlines = normalizedDeadlines;
        FinalizeDue(now, date);
        Repository.Save();
        return OperationResult.Ok();
    }

    public OperationResult DeleteItem(DateOnly date, string id)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var today = DateOnly.FromDateTime(now);

        var dateError = GetEditError(date, today);
        if (dateError is not null)
        {
            return OperationResult.Fail(dateError);
        }

        var day = GetDay(date);
        var item = FindItem(day, id);
        if (item is null)
        {
            return OperationResult.Fail("未找到该事项。");
        }

        day!.Items.Remove(item);
        if (day.Items.Count == 0)
        {
            Data.Days.Remove(DateKey(date));
        }

        FinalizeDue(now, date);
        Repository.Save();
        return OperationResult.Ok();
    }

    public OperationResult ToggleItem(DateOnly date, string id)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var today = DateOnly.FromDateTime(now);

        var dateError = GetEditError(date, today);
        if (dateError is not null)
        {
            return OperationResult.Fail(dateError);
        }

        var item = FindItem(GetDay(date), id);
        if (item is null)
        {
            return OperationResult.Fail("未找到该事项。");
        }

        if (item.IsCompleted)
        {
            item.IsCompleted = false;
            item.CompletedAt = null;
        }
        else
        {
            item.IsCompleted = true;
            item.CompletedAt = new DateTimeOffset(now);
        }

        FinalizeDue(now, date);
        Repository.Save();
        return OperationResult.Ok();
    }

    /// <summary>
    /// Copies every item from source to an editable target. By default a non-empty target is
    /// rejected; overwriteExisting=true (used only after the user confirms the "existing tasks
    /// will be cleared" warning) replaces the target day's tasks. Every clone gets a new Id
    /// and starts unfinished. The source may be a settled past day.
    /// </summary>
    public OperationResult<int> CopyDay(DateOnly source, DateOnly target, bool overwriteExisting = false)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var today = DateOnly.FromDateTime(now);

        var targetError = GetEditError(target, today);
        if (targetError is not null)
        {
            return OperationResult<int>.Fail(targetError);
        }

        if (source == target)
        {
            return OperationResult<int>.Fail("源日期和目标日期不能相同。");
        }

        var sourceDay = GetDay(source);
        if (sourceDay?.Items is null || sourceDay.Items.Count == 0 ||
            !sourceDay.Items.Any(item => item is not null))
        {
            return OperationResult<int>.Fail("源日期没有可复制的事项。");
        }

        var targetDay = GetDay(target);
        if (targetDay?.Items is { Count: > 0 } && !overwriteExisting)
        {
            return OperationResult<int>.Fail("目标日期已有事项，只能复制到空的目标日。");
        }

        var copies = new List<PlanItem>(sourceDay.Items.Count);
        foreach (var item in sourceDay.Items)
        {
            if (item is not null)
            {
                copies.Add(PlannerRules.CloneItemForCopy(item));
            }
        }

        Data.Days[DateKey(target)] = new DayPlan { Items = copies };
        FinalizeDue(now, target);
        Repository.Save();
        return OperationResult<int>.Ok(copies.Count);
    }

    /// <summary>
    /// Copies the source day's tasks into every remaining editable, unsettled day after
    /// the source within [today, HorizonEnd]. By default existing non-empty days are
    /// skipped; with overwriteExisting=true (only after the UI's explicit confirmation)
    /// existing tasks in those target days are replaced. Finalized days are never changed.
    /// Future event reminders are global and never copied. Returns copied target-day count.
    /// </summary>
    public OperationResult<int> CopyDayToRemainingEmptyDays(DateOnly source, bool overwriteExisting = false)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var today = DateOnly.FromDateTime(now);
        var sourceDay = GetDay(source);
        if (sourceDay?.Items is null || sourceDay.Items.Count == 0 ||
            !sourceDay.Items.Any(item => item is not null))
        {
            return OperationResult<int>.Fail("源日期没有可复制的事项。");
        }

        var targets = new List<DateOnly>();
        var start = source.AddDays(1);
        if (start < today)
        {
            start = today;
        }

        for (var date = start; date <= HorizonEnd; date = date.AddDays(1))
        {
            if (date == source || !CanEdit(date) || (!overwriteExisting && HasItems(date)))
            {
                continue;
            }

            targets.Add(date);
        }

        if (targets.Count == 0)
        {
            return OperationResult<int>.Fail("本月剩余日期里没有可复制的空白天（需未安排、未结算）。");
        }

        foreach (var target in targets)
        {
            var copies = new List<PlanItem>(sourceDay.Items.Count);
            foreach (var item in sourceDay.Items)
            {
                if (item is not null)
                {
                    copies.Add(PlannerRules.CloneItemForCopy(item));
                }
            }

            Data.Days[DateKey(target)] = new DayPlan { Items = copies };
            FinalizeDue(now, target);
        }

        Repository.Save();
        return OperationResult<int>.Ok(targets.Count);
    }

    /// <summary>
    /// Clears every task on one editable, unsettled date. Used by the empty-day workflow:
    /// when the source has no tasks, "复制为下一天" becomes an explicit, confirmed clear
    /// of the next day. Future event reminders are global and are never touched.
    /// Returns the number of tasks removed (0 when the date was already empty).
    /// </summary>
    public OperationResult<int> ClearDay(DateOnly date)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var today = DateOnly.FromDateTime(now);
        var targetError = GetEditError(date, today);
        if (targetError is not null)
        {
            return OperationResult<int>.Fail(targetError);
        }

        var day = GetDay(date);
        if (day is null)
        {
            return OperationResult<int>.Ok(0);
        }

        var removed = day.Items?.Count(item => item is not null) ?? 0;
        Data.Days.Remove(DateKey(date));
        if (removed > 0)
        {
            Repository.Save();
        }

        return OperationResult<int>.Ok(removed);
    }

    /// <summary>
    /// Clears every editable, unsettled date after the source through the end of the current
    /// remaining-month window. Earlier dates, finalized/past dates, reviews and future event
    /// reminders are never changed. Used when an empty day's "复制到剩余天…" is confirmed as
    /// a clear operation. Returns the number of dates that actually had tasks removed.
    /// </summary>
    public OperationResult<int> ClearRemainingDaysAfter(DateOnly source)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var today = DateOnly.FromDateTime(now);
        var start = source.AddDays(1);
        if (start < today)
        {
            start = today;
        }

        var clearedDays = 0;
        for (var date = start; date <= HorizonEnd; date = date.AddDays(1))
        {
            if (!CanEdit(date))
            {
                continue;
            }

            var day = GetDay(date);
            var itemCount = day?.Items?.Count(item => item is not null) ?? 0;
            if (itemCount == 0)
            {
                continue;
            }

            Data.Days.Remove(DateKey(date));
            clearedDays++;
        }

        if (clearedDays > 0)
        {
            Repository.Save();
        }

        return OperationResult<int>.Ok(clearedDays);
    }

    public OperationResult UpdateReminder(bool enabled, TimeOnly remindAt)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);

        Data.Settings.ReminderEnabled = enabled;
        Data.Settings.ReminderTime = PlannerRules.FormatClockTime(remindAt);
        Repository.Save();
        return OperationResult.Ok();
    }

    /// <summary>
    /// Changes the global daily settlement clock time. Due days under the old setting are settled
    /// first (so moving the clock later can never unlock them), then every date is rechecked against
    /// the new setting. Bringing settlement forward can therefore lock today or older days in
    /// this same operation; the setting and all snapshots created by the recheck are saved together.
    /// </summary>
    public OperationResult UpdateSettlementTime(TimeOnly settlementAt)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);

        Data.Settings.SettlementTime = PlannerRules.FormatClockTime(settlementAt);
        FinalizeAllDue(now);
        Repository.Save();
        return OperationResult.Ok();
    }

    public OperationResult UpdateUiStyle(string? style)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        Data.Settings.UiStyle = UiStyleIds.Normalize(style);
        Repository.Save();
        return OperationResult.Ok();
    }

    public OperationResult UpdateWidgetTimes(bool enabled)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        Data.Settings.ShowWidgetTimes = enabled;
        Repository.Save();
        return OperationResult.Ok();
    }

    public OperationResult UpdateBackupFolder(string? folder)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        Data.Settings.BackupFolder = (folder ?? string.Empty).Trim();
        Repository.Save();
        return OperationResult.Ok();
    }

    public OperationResult UpdateAutoBackupFolder(string? folder)
    {
        Data.Settings.AutoBackupFolder = (folder ?? string.Empty).Trim();
        Repository.Save();
        return OperationResult.Ok();
    }

    private List<DayReview> SettleDueReviewsAndCleanup(DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var cutoff = today.AddDays(-(PlannerRules.HistoryRetentionDays - 1));
        var changed = SyncCurrentHorizonDays(now);
        var created = new List<DayReview>();

        // Drop empty/malformed/expired plans first. In particular, a stale unreviewed plan older
        // than the retention window must be discarded rather than turned into an already-expired
        // review that this same call would have to delete before returning.
        foreach (var key in Data.Days.Keys.ToList())
        {
            if (!PlannerRules.TryParseDateKey(key, out var date) || date < cutoff ||
                !Data.Days.TryGetValue(key, out var day) || day is null ||
                day.Items is null || day.Items.Count == 0)
            {
                changed |= Data.Days.Remove(key);
            }
        }

        foreach (var key in Data.Reviews.Keys.ToList())
        {
            if (!PlannerRules.TryParseDateKey(key, out var date) || date < cutoff ||
                !Data.Reviews.TryGetValue(key, out var review) || review is null)
            {
                changed |= Data.Reviews.Remove(key);
            }
        }

        var dueDates = new List<DateOnly>();
        foreach (var pair in Data.Days)
        {
            if (pair.Value?.Items is not { Count: > 0 } ||
                !PlannerRules.TryParseDateKey(pair.Key, out var date) ||
                Data.Reviews.ContainsKey(pair.Key) ||
                now < GetSettlementTime(date))
            {
                continue;
            }

            dueDates.Add(date);
        }

        dueDates.Sort();
        foreach (var date in dueDates)
        {
            var key = DateKey(date);
            var day = Data.Days[key];
            var snapshot = CreateReviewSnapshot(date, day, now);

            Data.Reviews[key] = snapshot;
            created.Add(PlannerRules.CloneReview(snapshot));
            changed = true;
        }

        if (changed)
        {
            Repository.Save();
        }

        return created;
    }

    /// <summary>
    /// Rechecks one date against the current global settlement setting and finalizes it
    /// immediately when due. Used after a successful write so adding the first item to an
    /// already-past-settlement empty day cannot leave it editable until the next service call.
    /// This method only updates in-memory state; the caller saves the write and snapshot together.
    /// </summary>
    private bool FinalizeDue(DateTime now, DateOnly date)
    {
        var key = DateKey(date);
        if (Data.Reviews.ContainsKey(key) ||
            !Data.Days.TryGetValue(key, out var day) ||
            day?.Items is not { Count: > 0 } ||
            now < GetSettlementTime(date))
        {
            return false;
        }

        Data.Reviews[key] = CreateReviewSnapshot(date, day, now);
        return true;
    }

    private void FinalizeAllDue(DateTime now)
    {
        foreach (var key in Data.Days.Keys.ToList())
        {
            if (PlannerRules.TryParseDateKey(key, out var date))
            {
                FinalizeDue(now, date);
            }
        }
    }

    private static DayReview CreateReviewSnapshot(DateOnly date, DayPlan day, DateTime now)
    {
        return new DayReview
        {
            Date = DateKey(date),
            FinalizedAt = new DateTimeOffset(now),
            Trigger = PlannerRules.SettlementTrigger,
            Items = day.Items
                .Where(item => item is not null)
                .Select(ToReviewItem)
                .ToList()
        };
    }

    private string? GetEditError(DateOnly date, DateOnly today)
    {
        if (date < today)
        {
            return "过去日期不可编辑。";
        }

        var end = today.AddDays(CurrentHorizonDays - 1);
        if (date > end)
        {
            return $"日期 {DateKey(date)} 不在可安排范围内（{DateKey(today)} 至 {DateKey(end)}）。";
        }

        if (IsFinalized(date))
        {
            return $"日期 {DateKey(date)} 已结算，不能再修改。";
        }

        return null;
    }

    private static string? ValidateItemFields(
        string? title,
        TimeOnly? start,
        TimeOnly? end,
        IReadOnlyList<TimeOnly>? deadlines,
        out string normalizedTitle,
        out List<TimeOnly> normalizedDeadlines)
    {
        normalizedTitle = string.Empty;
        normalizedDeadlines = new List<TimeOnly>();
        if (string.IsNullOrWhiteSpace(title))
        {
            return "事项标题不能为空。";
        }

        var trimmedTitle = title.Trim();
        // Count user-visible text elements (a CJK character or an emoji counts once).
        if (new StringInfo(trimmedTitle).LengthInTextElements > PlannerRules.MaxTitleLength)
        {
            return "事项标题不能超过 80 个字。";
        }

        if (start.HasValue && end.HasValue && start.Value > end.Value)
        {
            return "开始时间不能晚于结束时间。";
        }

        if (deadlines is null || deadlines.Count == 0)
        {
            normalizedTitle = trimmedTitle;
            return null;
        }

        if (deadlines.Count > PlannerRules.MaxDeadlinesPerItem)
        {
            return "每个事项最多只能设置 10 个完成期限。";
        }

        var sortedDeadlines = new List<TimeOnly>(deadlines);
        sortedDeadlines.Sort();
        for (var i = 1; i < sortedDeadlines.Count; i++)
        {
            if (sortedDeadlines[i] == sortedDeadlines[i - 1])
            {
                return "完成期限不能重复。";
            }
        }

        if (start.HasValue && sortedDeadlines[0] < start.Value)
        {
            return "完成期限不能早于开始时间。";
        }

        normalizedTitle = trimmedTitle;
        normalizedDeadlines = sortedDeadlines;
        return null;
    }

    private static PlanItem? FindItem(DayPlan? day, string? id)
    {
        if (day?.Items is null || id is null)
        {
            return null;
        }

        foreach (var item in day.Items)
        {
            if (item is not null && string.Equals(item.Id, id, StringComparison.Ordinal))
            {
                return item;
            }
        }

        return null;
    }

    private static ReviewItem ToReviewItem(PlanItem item) => new()
    {
        Title = item.Title,
        Start = item.Start,
        End = item.End,
        Deadlines = item.Deadlines is null ? new List<TimeOnly>() : new List<TimeOnly>(item.Deadlines),
        IsCompleted = item.IsCompleted
    };
}
