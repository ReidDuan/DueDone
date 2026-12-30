// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 领域模型与规范化工具：UiStyleIds 样式ID、PlannerSettings 全局设置、PlanItem 事项（含旧 End 兼容字段与
// Deadlines 结束时间列表）、DayPlan、DayReview、FutureReminder、PlannerData；PlannerRules 负责输入清洗、
// 时间/标题/ID/数量上限/排序去重、旧字段修复等不变量。纯数据类，不含 UI/平台依赖。
// 维护要点：所有来自 JSON 或 UI 的字段先经 Normalize/校验；Horizon 合法范围现为 1..62。
// ============================================================================
using System.Globalization;
using System.Text.Json.Serialization;

namespace Rixu.Core;

public static class UiStyleIds
{
    public const string Warm = "warm";
    public const string Cool = "cool";
    public const string Night = "night";

    public static string Normalize(string? value)
    {
        if (string.Equals(value, Cool, StringComparison.OrdinalIgnoreCase))
        {
            return Cool;
        }

        return string.Equals(value, Night, StringComparison.OrdinalIgnoreCase) ? Night : Warm;
    }

    public static string DisplayName(string? value) => Normalize(value) switch
    {
        Cool => "晴空",
        Night => "夜幕",
        _ => "暖阳"
    };
}

public sealed class PlannerSettings
{
    public int PlanningHorizonDays { get; set; } = 31;
    public int HistoryRetentionDays { get; set; } = 30;
    public bool ReminderEnabled { get; set; } = true;
    public string ReminderTime { get; set; } = "20:00";
    public string SettlementTime { get; set; } = "00:00";
    public string UiStyle { get; set; } = UiStyleIds.Warm;
    public string BackupFolder { get; set; } = string.Empty;
    public string AutoBackupFolder { get; set; } = string.Empty;
    public bool ShowWidgetTimes { get; set; }
}

public sealed class PlanItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public TimeOnly? Start { get; set; }
    public TimeOnly? End { get; set; }
    public List<TimeOnly> Deadlines { get; set; } = new();
    public bool IsCompleted { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    [JsonIgnore]
    public bool HasTime => Start.HasValue || End.HasValue || Deadlines is { Count: > 0 };

    /// <summary>
    /// Latest configured end time. New data stores end times in <see cref="Deadlines"/>;
    /// the legacy single <see cref="End"/> is included as a compatibility fallback.
    /// </summary>
    [JsonIgnore]
    public TimeOnly? LatestEnd
    {
        get
        {
            TimeOnly? latest = null;
            if (Deadlines is { Count: > 0 })
            {
                foreach (var deadline in Deadlines)
                {
                    if (latest is null || deadline > latest.Value)
                    {
                        latest = deadline;
                    }
                }
            }

            if (End is TimeOnly legacyEnd && (latest is null || legacyEnd > latest.Value))
            {
                latest = legacyEnd;
            }

            return latest;
        }
    }
}

public sealed class DayPlan
{
    public List<PlanItem> Items { get; set; } = new();
}

/// <summary>A standalone future event reminder with optional minute-interval repetitions.</summary>
public sealed class FutureReminder
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "未来事件提醒";
    public DateTime RemindAt { get; set; }
    public int IntervalMinutes { get; set; }
    public int RepeatCount { get; set; } = 1;
}

/// <summary>One concrete occurrence produced by a future-event reminder (expanded from its repeat rule).</summary>
public sealed record FutureReminderOccurrence(
    string ReminderId,
    string Title,
    DateTime At,
    int Index,
    int RepeatCount,
    int IntervalMinutes);

public sealed class ReviewItem
{
    public string Title { get; set; } = "";
    public TimeOnly? Start { get; set; }
    public TimeOnly? End { get; set; }
    public List<TimeOnly> Deadlines { get; set; } = new();
    public bool IsCompleted { get; set; }
}

public sealed class DayReview
{
    public string Date { get; set; } = "";
    public DateTimeOffset FinalizedAt { get; set; }
    public string Trigger { get; set; } = "";
    public List<ReviewItem> Items { get; set; } = new();

    [JsonIgnore]
    public int TotalCount => Items?.Count ?? 0;

    [JsonIgnore]
    public int CompletedCount => Items?.Count(item => item is not null && item.IsCompleted) ?? 0;

    [JsonIgnore]
    public int UnfinishedCount => TotalCount - CompletedCount;

    [JsonIgnore]
    public IReadOnlyList<ReviewItem> UnfinishedItems =>
        Items is null
            ? Array.Empty<ReviewItem>()
            : Items.Where(item => item is not null && !item.IsCompleted).ToList().AsReadOnly();
}

public sealed class PlannerData
{
    public int SchemaVersion { get; set; } = 1;
    public PlannerSettings Settings { get; set; } = new();
    public Dictionary<string, DayPlan> Days { get; set; } = new();
    public Dictionary<string, DayReview> Reviews { get; set; } = new();
    public List<FutureReminder> FutureReminders { get; set; } = new();
}

public class OperationResult
{
    public bool Success { get; init; }
    public string? Error { get; init; }

    public static OperationResult Ok() => new() { Success = true };

    public static OperationResult Fail(string error) => new() { Success = false, Error = error };
}

public sealed class OperationResult<T> : OperationResult
{
    public T? Value { get; init; }

    public static OperationResult<T> Ok(T value) => new() { Success = true, Value = value };

    public static new OperationResult<T> Fail(string error) => new() { Success = false, Error = error };
}

/// <summary>
/// Shared constants and defensive-copy helpers. This type is an implementation detail and is not
/// part of the UI-facing API.
/// </summary>
internal static class PlannerRules
{
    internal const int MinPlanningHorizonDays = 1;
    internal const int MaxPlanningHorizonDays = 62;
    internal const int HistoryRetentionDays = 30;
    internal const string DefaultReminderTime = "20:00";
    internal const string DefaultSettlementTime = "00:00";
    internal const string SettlementTrigger = "settlement";
    internal const string LastSegmentTrigger = "last_segment";
    internal const string EndOfDayTrigger = "end_of_day";
    internal const int MaxDeadlinesPerItem = 10;
    internal const int MaxTitleLength = 80;
    internal const int MaxFutureIntervalMinutes = 10080;
    internal const int MaxFutureRepeatCount = 100;

    internal static int ClampHorizonDays(int days) =>
        Math.Clamp(days, MinPlanningHorizonDays, MaxPlanningHorizonDays);

    internal static bool TryParseClockTime(string? value, out TimeOnly time)
    {
        time = default;
        if (value is null || value.Length != 5 || value[2] != ':' ||
            !char.IsAsciiDigit(value[0]) || !char.IsAsciiDigit(value[1]) ||
            !char.IsAsciiDigit(value[3]) || !char.IsAsciiDigit(value[4]))
        {
            return false;
        }

        return TimeOnly.TryParseExact(
            value,
            "HH:mm",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out time);
    }

    internal static string FormatClockTime(TimeOnly time) =>
        time.ToString("HH:mm", CultureInfo.InvariantCulture);

    internal static bool TryParseDateKey(string? key, out DateOnly date)
    {
        date = default;
        if (key is null || key.Length != 10 || key[4] != '-' || key[7] != '-' ||
            !char.IsAsciiDigit(key[0]) || !char.IsAsciiDigit(key[1]) ||
            !char.IsAsciiDigit(key[2]) || !char.IsAsciiDigit(key[3]) ||
            !char.IsAsciiDigit(key[5]) || !char.IsAsciiDigit(key[6]) ||
            !char.IsAsciiDigit(key[8]) || !char.IsAsciiDigit(key[9]))
        {
            return false;
        }

        return DateOnly.TryParseExact(
            key,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }

    /// <summary>
    /// Repairs fields that can safely be defaulted and drops structurally unusable entries.
    /// Syntax errors are handled by PlanRepository before this method is called.
    /// </summary>
    internal static void Normalize(PlannerData data)
    {
        data.SchemaVersion = 1;

        var settings = data.Settings ?? new PlannerSettings();
        settings.PlanningHorizonDays = ClampHorizonDays(settings.PlanningHorizonDays);
        settings.HistoryRetentionDays = HistoryRetentionDays;
        settings.UiStyle = UiStyleIds.Normalize(settings.UiStyle);
        settings.BackupFolder = settings.BackupFolder?.Trim() ?? string.Empty;
        settings.AutoBackupFolder = settings.AutoBackupFolder?.Trim() ?? string.Empty;
        if (TryParseClockTime(settings.ReminderTime, out var reminderAt))
        {
            settings.ReminderTime = FormatClockTime(reminderAt);
        }
        else
        {
            settings.ReminderTime = DefaultReminderTime;
        }

        settings.SettlementTime = TryParseClockTime(settings.SettlementTime, out var settlementAt)
            ? FormatClockTime(settlementAt)
            : DefaultSettlementTime;

        data.Settings = settings;
        data.Days = NormalizeDays(data.Days);
        data.Reviews = NormalizeReviews(data.Reviews);
        data.FutureReminders = NormalizeFutureReminders(data.FutureReminders);
    }

    private static Dictionary<string, DayPlan> NormalizeDays(Dictionary<string, DayPlan>? source)
    {
        var result = new Dictionary<string, DayPlan>(StringComparer.Ordinal);
        if (source is null)
        {
            return result;
        }

        foreach (var pair in source)
        {
            if (pair.Value is null || !TryParseDateKey(pair.Key, out _))
            {
                continue;
            }

            var day = pair.Value;
            var sourceItems = day.Items ?? new List<PlanItem>();
            var items = new List<PlanItem>(sourceItems.Count);
            var seenIds = new HashSet<string>(StringComparer.Ordinal);

            foreach (var item in sourceItems)
            {
                if (item is null)
                {
                    continue;
                }

                item.Title ??= string.Empty;
                if (string.IsNullOrWhiteSpace(item.Id) || !seenIds.Add(item.Id))
                {
                    do
                    {
                        item.Id = NewId();
                    }
                    while (!seenIds.Add(item.Id));
                }

                item.Deadlines = NormalizeDeadlines(item.Deadlines);
                if (!item.IsCompleted)
                {
                    item.CompletedAt = null;
                }

                items.Add(item);
            }

            if (items.Count == 0)
            {
                continue;
            }

            day.Items = items;
            result.Add(pair.Key, day);
        }

        return result;
    }

    internal static Dictionary<string, DayReview> NormalizeReviews(Dictionary<string, DayReview>? source)
    {
        var result = new Dictionary<string, DayReview>(StringComparer.Ordinal);
        if (source is null)
        {
            return result;
        }

        foreach (var pair in source)
        {
            if (pair.Value is null || !TryParseDateKey(pair.Key, out _))
            {
                continue;
            }

            var review = pair.Value;
            var sourceItems = review.Items ?? new List<ReviewItem>();
            var items = new List<ReviewItem>(sourceItems.Count);
            foreach (var item in sourceItems)
            {
                if (item is null)
                {
                    continue;
                }

                item.Title ??= string.Empty;
                item.Deadlines = NormalizeDeadlines(item.Deadlines);
                items.Add(item);
            }

            review.Date = pair.Key;
            review.Items = items;
            if (review.Trigger is not (SettlementTrigger or LastSegmentTrigger or EndOfDayTrigger))
            {
                review.Trigger = SettlementTrigger;
            }

            result.Add(pair.Key, review);
        }

        return result;
    }

    private static List<FutureReminder> NormalizeFutureReminders(List<FutureReminder>? source)
    {
        var result = new List<FutureReminder>();
        if (source is null)
        {
            return result;
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reminder in source)
        {
            if (reminder is null)
            {
                continue;
            }

            reminder.Title = string.IsNullOrWhiteSpace(reminder.Title) ? "未来事件提醒" : reminder.Title.Trim();
            if (string.IsNullOrWhiteSpace(reminder.Id) || !seenIds.Add(reminder.Id))
            {
                do
                {
                    reminder.Id = NewId();
                }
                while (!seenIds.Add(reminder.Id));
            }

            reminder.IntervalMinutes = Math.Clamp(reminder.IntervalMinutes, 0, MaxFutureIntervalMinutes);
            reminder.RepeatCount = Math.Clamp(reminder.RepeatCount, 1, MaxFutureRepeatCount);
            if (reminder.RepeatCount > 1 && reminder.IntervalMinutes < 1)
            {
                reminder.IntervalMinutes = 1;
            }

            result.Add(reminder);
        }

        return result;
    }

    private static List<TimeOnly> NormalizeDeadlines(List<TimeOnly>? deadlines)
    {
        return deadlines is null || deadlines.Count == 0
            ? new List<TimeOnly>()
            : deadlines.Distinct().OrderBy(time => time).Take(MaxDeadlinesPerItem).ToList();
    }

    internal static string NewId() => Guid.NewGuid().ToString("N");

    internal static PlanItem CloneItem(PlanItem item) => new()
    {
        Id = item.Id,
        Title = item.Title,
        Start = item.Start,
        End = item.End,
        Deadlines = item.Deadlines is null ? new List<TimeOnly>() : new List<TimeOnly>(item.Deadlines),
        IsCompleted = item.IsCompleted,
        CompletedAt = item.CompletedAt
    };

    internal static PlanItem CloneItemForCopy(PlanItem item) => new()
    {
        Id = NewId(),
        Title = item.Title,
        Start = item.Start,
        End = item.End,
        Deadlines = item.Deadlines is null ? new List<TimeOnly>() : new List<TimeOnly>(item.Deadlines),
        IsCompleted = false,
        CompletedAt = null
    };

    internal static ReviewItem CloneReviewItem(ReviewItem item) => new()
    {
        Title = item.Title,
        Start = item.Start,
        End = item.End,
        Deadlines = item.Deadlines is null ? new List<TimeOnly>() : new List<TimeOnly>(item.Deadlines),
        IsCompleted = item.IsCompleted
    };

    internal static DayReview CloneReview(DayReview review) => new()
    {
        Date = review.Date,
        FinalizedAt = review.FinalizedAt,
        Trigger = review.Trigger,
        Items = review.Items is null
            ? new List<ReviewItem>()
            : review.Items.Where(item => item is not null).Select(CloneReviewItem).ToList()
    };
}
