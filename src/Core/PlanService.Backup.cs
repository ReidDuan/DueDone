// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 备份领域扩展（partial）：CreateMonthlyBackup 生成手动窗口 [Today, HorizonEnd] 快照；
// CreateAutomaticMonthlyBackup 生成某自然月的月度归档（含该月保留期内已过/已结算日）；
// InspectMonthlyBackup 预览，ImportMonthlyBackup 按绝对 yyyy-MM-dd 恢复备份范围内可编辑日并清空范围内缺失日；
// 旧备份无 Range 时仍按整个 Month 处理；范围外/过去/已结算/全局设置永不改；非法输入不改数据。
// 维护要点：备份格式兼容与导入清理边界是高风险区，修改必须跑备份/提醒/设置回归。
// ============================================================================
using System.Globalization;

namespace Rixu.Core;

public sealed partial class PlanService
{
    /// <summary>
    /// Creates a snapshot of every scheduled day in the current remaining-month planning
    /// window [today, HorizonEnd]. HorizonEnd is always the last day of the current month.
    /// </summary>
    public OperationResult<MonthlyBackupDocument> CreateMonthlyBackup()
    {
        try
        {
            var now = Now;
            SettleDueReviewsAndCleanup(now);
            var month = now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var today = DateOnly.FromDateTime(now);
            var rangeStart = today;
            var rangeEnd = HorizonEnd;
            var days = new Dictionary<string, DayPlan>(StringComparer.Ordinal);

            foreach (var pair in Data.Days.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (!PlannerRules.TryParseDateKey(pair.Key, out var date) ||
                    date < rangeStart || date > rangeEnd ||
                    pair.Value?.Items is not { Count: > 0 })
                {
                    continue;
                }

                var items = pair.Value.Items
                    .Where(item => item is not null)
                    .Select(PlannerRules.CloneItem)
                    .ToList();
                if (items.Count > 0)
                {
                    days[pair.Key] = new DayPlan { Items = items };
                }
            }

            return OperationResult<MonthlyBackupDocument>.Ok(new MonthlyBackupDocument
            {
                Month = month,
                RangeStart = DateKey(rangeStart),
                RangeEnd = DateKey(rangeEnd),
                ExportedAt = new DateTimeOffset(now),
                Days = days,
                Reviews = CloneReviewsForBackup(),
                HistoryReviews = CloneHistoryForBackup(),
                FutureEventHistory = CloneFutureEventHistoryForBackup(),
                FutureReminders = Data.FutureReminders
                    .Where(reminder => reminder is not null)
                    .Select(CloneFutureReminder)
                    .ToList()
            });
        }
        catch (Exception ex)
        {
            return OperationResult<MonthlyBackupDocument>.Fail("生成备份失败：" + ex.Message);
        }
    }

    /// <summary>
    /// Creates the automatic month-end archive for one full calendar month. Unlike the
    /// manual remaining-window backup, this includes every stored day of that month
    /// (including already passed/settled days that are still retained).
    /// </summary>
    public OperationResult<MonthlyBackupDocument> CreateAutomaticMonthlyBackup(DateOnly month)
    {
        try
        {
            var now = Now;
            SettleDueReviewsAndCleanup(now);
            var monthStart = new DateOnly(month.Year, month.Month, 1);
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);
            var monthKey = monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var days = new Dictionary<string, DayPlan>(StringComparer.Ordinal);
            foreach (var pair in Data.Days.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (!PlannerRules.TryParseDateKey(pair.Key, out var date) ||
                    date < monthStart || date > monthEnd ||
                    pair.Value?.Items is not { Count: > 0 })
                {
                    continue;
                }

                var items = pair.Value.Items.Where(item => item is not null).Select(PlannerRules.CloneItem).ToList();
                if (items.Count > 0)
                {
                    days[pair.Key] = new DayPlan { Items = items };
                }
            }

            return OperationResult<MonthlyBackupDocument>.Ok(new MonthlyBackupDocument
            {
                Month = monthKey,
                RangeStart = DateKey(monthStart),
                RangeEnd = DateKey(monthEnd),
                ExportedAt = new DateTimeOffset(now),
                Days = days,
                Reviews = CloneReviewsForBackup(),
                HistoryReviews = CloneHistoryForBackup(monthStart),
                FutureEventHistory = CloneFutureEventHistoryForBackup(),
                FutureReminders = Data.FutureReminders
                    .Where(reminder => reminder is not null)
                    .Select(CloneFutureReminder)
                    .ToList()
            });
        }
        catch (Exception ex)
        {
            return OperationResult<MonthlyBackupDocument>.Fail("生成自动月度备份失败：" + ex.Message);
        }
    }

    /// <summary>
    /// Validates a parsed backup and describes what an import would change without modifying data.
    /// </summary>
    public OperationResult<MonthlyBackupPreview> InspectMonthlyBackup(MonthlyBackupDocument? backup)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var today = DateOnly.FromDateTime(now);
        var error = TryBuildBackupDays(backup, out var rangeStart, out var rangeEnd, out var normalizedDays);
        if (error is not null)
        {
            return OperationResult<MonthlyBackupPreview>.Fail(error);
        }
        var reminderError = TryBuildBackupFutureReminders(backup, out _, out var backupReminderCount);
        if (reminderError is not null)
        {
            return OperationResult<MonthlyBackupPreview>.Fail(reminderError);
        }
        var reviewError = TryBuildBackupReviews(backup, out var normalizedReviews, out _);
        if (reviewError is not null)
        {
            return OperationResult<MonthlyBackupPreview>.Fail(reviewError);
        }
        var historyReviews = backup?.HistoryReviews is null
            ? new Dictionary<string, DayReview>(StringComparer.Ordinal)
            : PlannerRules.NormalizeReviews(backup.HistoryReviews);
        var futureHistoryCount = 0;
        if (backup?.FutureEventHistory is not null)
        {
            foreach (var source in backup.FutureEventHistory)
            {
                if (HistoryArchiveStore.NormalizeFutureEvent(source, DateTimeOffset.UtcNow) is not null)
                {
                    futureHistoryCount++;
                }
            }
        }

        var backupDayCount = normalizedDays.Count;
        var backupItemCount = normalizedDays.Values.Sum(day => day.Items.Count);
        var completedCount = normalizedDays.Values.Sum(day => day.Items.Count(item => item.IsCompleted));
        var importableDays = normalizedDays.Where(pair =>
        {
            var date = ParseDate(pair.Key);
            return date >= today && !IsFinalized(date);
        }).ToList();

        return OperationResult<MonthlyBackupPreview>.Ok(new MonthlyBackupPreview
        {
            Month = backup!.Month,
            RangeStart = DateKey(rangeStart),
            RangeEnd = DateKey(rangeEnd),
            BackupDayCount = backupDayCount,
            BackupItemCount = backupItemCount,
            CompletedItemCount = completedCount,
            ImportableDayCount = importableDays.Count,
            ImportableItemCount = importableDays.Sum(pair => pair.Value.Items.Count),
            LockedOrPastDayCount = backupDayCount - importableDays.Count,
            FutureReminderCount = backupReminderCount,
            ReplacesFutureReminders = backup!.FutureReminders is not null,
            ReviewCount = normalizedReviews.Count,
            ReplacesReviews = backup.Reviews is not null,
            HistoryReviewCount = historyReviews.Count,
            HasHistoryArchive = backup.HistoryReviews is not null,
            FutureEventHistoryCount = futureHistoryCount,
            HasFutureEventHistory = backup.FutureEventHistory is not null
        });
    }

    /// <summary>
    /// Replaces the backup month's editable (not finalized, today-or-future) schedule days with
    /// the backup content. Other months, settled/past days and global settings are never changed.
    /// Validation errors return without mutating anything.
    /// </summary>
    public OperationResult<MonthlyImportResult> ImportMonthlyBackup(MonthlyBackupDocument? backup)
    {
        try
        {
            var now = Now;
            SettleDueReviewsAndCleanup(now);
            var today = DateOnly.FromDateTime(now);
            var error = TryBuildBackupDays(backup, out var rangeStart, out var rangeEnd, out var normalizedDays);
            if (error is not null)
            {
                return OperationResult<MonthlyImportResult>.Fail(error);
            }
            var reminderError = TryBuildBackupFutureReminders(backup, out var backupReminders, out _);
            if (reminderError is not null)
            {
                return OperationResult<MonthlyImportResult>.Fail(reminderError);
            }
            var reviewError = TryBuildBackupReviews(backup, out var backupReviews, out _);
            if (reviewError is not null)
            {
                return OperationResult<MonthlyImportResult>.Fail(reviewError);
            }
            var backupHistoryReviews = backup!.HistoryReviews is null
                ? new Dictionary<string, DayReview>(StringComparer.Ordinal)
                : PlannerRules.NormalizeReviews(backup.HistoryReviews);
            var backupFutureHistory = new List<FutureEventRecord>();
            if (backup.FutureEventHistory is not null)
            {
                var seenHistoryIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var source in backup.FutureEventHistory)
                {
                    var normalized = HistoryArchiveStore.NormalizeFutureEvent(source, DateTimeOffset.UtcNow);
                    if (normalized is not null && seenHistoryIds.Add(normalized.Id))
                    {
                        backupFutureHistory.Add(normalized);
                    }
                }
            }

            var skipped = 0;
            var cleared = 0;
            var importedDays = 0;
            var importedItems = 0;

            // Clear only editable days inside the backup's recorded date range. Finalized
            // days, past days, other dates and global settings stay untouched.
            foreach (var key in Data.Days.Keys.ToList())
            {
                if (!PlannerRules.TryParseDateKey(key, out var date) ||
                    date < rangeStart || date > rangeEnd || date < today ||
                    Data.Reviews.ContainsKey(key))
                {
                    continue;
                }

                Data.Days.Remove(key);
                cleared++;
            }

            // Match by the full absolute date key; never by day number, weekday or offset.
            foreach (var pair in normalizedDays)
            {
                var date = ParseDate(pair.Key);
                if (date < today || Data.Reviews.ContainsKey(pair.Key))
                {
                    skipped++;
                    continue;
                }

                Data.Days[pair.Key] = pair.Value;
                importedDays++;
                importedItems += pair.Value.Items.Count;
            }

            // Old backups without the field keep the current reminders untouched. New backups
            // always carry the full reminder list (empty list means none) and replace it.
            if (backup!.FutureReminders is not null)
            {
                Data.FutureReminders = backupReminders;
            }
            // New snapshots also restore the recent record history. Replacing Reviews is
            // what makes the "记录" page's “已保存/有未完成/共未完成” summary update to the
            // backup's state. Old backups without this field leave current records untouched.
            if (backup.Reviews is not null)
            {
                Data.Reviews = backupReviews;
            }

            // Permanent history is merged by date (never deleting newer local records).
            // Automatic monthly backups contain only that month's archive; manual backups
            // contain all history. Older backups without these fields leave the archive intact.
            if (backup.HistoryReviews is not null)
            {
                Repository.HistoryArchive.MergeReviews(backupHistoryReviews.Values);
            }

            if (backup.FutureEventHistory is not null)
            {
                Repository.HistoryArchive.MergeFutureEvents(backupFutureHistory);
            }

            Repository.Save();
            return OperationResult<MonthlyImportResult>.Ok(new MonthlyImportResult
            {
                ImportedDayCount = importedDays,
                ImportedItemCount = importedItems,
                SkippedLockedDayCount = skipped,
                ClearedEditableDayCount = cleared
            });
        }
        catch (Exception ex)
        {
            return OperationResult<MonthlyImportResult>.Fail("导入备份失败：" + ex.Message);
        }
    }

    private static string? TryBuildBackupFutureReminders(
        MonthlyBackupDocument? backup,
        out List<FutureReminder> reminders,
        out int count)
    {
        reminders = new List<FutureReminder>();
        count = backup?.FutureReminders?.Count ?? 0;
        if (backup?.FutureReminders is null)
        {
            return null;
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in backup.FutureReminders)
        {
            if (source is null)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(source.Title))
            {
                return "备份中有未来事件提醒缺少名称。";
            }

            var title = source.Title.Trim();
            if (new StringInfo(title).LengthInTextElements > PlannerRules.MaxTitleLength)
            {
                return $"备份中的未来事件提醒“{title}”名称超过 80 个字。";
            }

            if (source.IntervalMinutes < 0 || source.IntervalMinutes > PlannerRules.MaxFutureIntervalMinutes)
            {
                return $"备份中的未来事件提醒“{title}”间隔分钟无效（应为 0–10080）。";
            }

            if (source.RepeatCount < 1 || source.RepeatCount > PlannerRules.MaxFutureRepeatCount)
            {
                return $"备份中的未来事件提醒“{title}”次数无效（应为 1–100）。";
            }

            if (source.RepeatCount > 1 && source.IntervalMinutes < 1)
            {
                return $"备份中的未来事件提醒“{title}”次数大于 1 但间隔分钟为 0。";
            }

            var id = source.Id?.Trim();
            if (string.IsNullOrEmpty(id) || !seenIds.Add(id))
            {
                do
                {
                    id = PlannerRules.NewId();
                }
                while (!seenIds.Add(id));
            }

            reminders.Add(new FutureReminder
            {
                Id = id,
                Title = title,
                RemindAt = new DateTime(source.RemindAt.Year, source.RemindAt.Month, source.RemindAt.Day, source.RemindAt.Hour, source.RemindAt.Minute, 0, DateTimeKind.Unspecified),
                IntervalMinutes = source.IntervalMinutes,
                RepeatCount = source.RepeatCount
            });
        }

        count = reminders.Count;
        return null;
    }

    private Dictionary<string, DayReview> CloneHistoryForBackup(DateOnly? monthStart = null)
    {
        var result = new Dictionary<string, DayReview>(StringComparer.Ordinal);
        foreach (var review in GetHistoryReviews().OrderBy(review => review.Date, StringComparer.Ordinal))
        {
            if (!PlannerRules.TryParseDateKey(review.Date, out var date))
            {
                continue;
            }

            if (monthStart is DateOnly first && (date.Year != first.Year || date.Month != first.Month))
            {
                continue;
            }

            result[review.Date] = PlannerRules.CloneReview(review);
        }

        return result;
    }

    private List<FutureEventRecord> CloneFutureEventHistoryForBackup() =>
        GetFutureEventHistory().Select(HistoryArchiveStore.CloneFutureEvent).ToList();

    private Dictionary<string, DayReview> CloneReviewsForBackup()
    {
        var result = new Dictionary<string, DayReview>(StringComparer.Ordinal);
        foreach (var pair in Data.Reviews.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (pair.Value is not null)
            {
                result[pair.Key] = PlannerRules.CloneReview(pair.Value);
            }
        }

        return result;
    }

    private string? TryBuildBackupReviews(
        MonthlyBackupDocument? backup,
        out Dictionary<string, DayReview> reviews,
        out int count)
    {
        reviews = new Dictionary<string, DayReview>(StringComparer.Ordinal);
        count = backup?.Reviews?.Count ?? 0;
        if (backup?.Reviews is null)
        {
            return null;
        }

        var cutoff = Today.AddDays(-(PlannerRules.HistoryRetentionDays - 1));
        var normalized = PlannerRules.NormalizeReviews(backup.Reviews);
        foreach (var pair in normalized.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!PlannerRules.TryParseDateKey(pair.Key, out var date) || date < cutoff)
            {
                continue;
            }

            reviews[pair.Key] = PlannerRules.CloneReview(pair.Value);
        }

        count = reviews.Count;
        return null;
    }

    private string? TryBuildBackupDays(
        MonthlyBackupDocument? backup,
        out DateOnly rangeStart,
        out DateOnly rangeEnd,
        out Dictionary<string, DayPlan> normalizedDays)
    {
        rangeStart = default;
        rangeEnd = default;
        normalizedDays = new Dictionary<string, DayPlan>(StringComparer.Ordinal);
        if (backup is null)
        {
            return "没有可导入的备份内容。";
        }

        if (!string.Equals(backup.Format, MonthlyBackupCodec.FormatId, StringComparison.Ordinal))
        {
            return "这不是DueDone的备份文件。";
        }

        if (backup.Version != MonthlyBackupCodec.CurrentVersion)
        {
            return $"不支持这个备份版本（{backup.Version}）。";
        }

        if (!MonthlyBackupCodec.IsValidMonth(backup.Month))
        {
            return "备份文件的月份格式无效。";
        }

        // New backups carry an explicit absolute date range which may cross the month
        // boundary (e.g. a 31-day planning window starting late in a month). Older
        // backups without a range keep the original meaning: that whole calendar month.
        var hasRangeStart = !string.IsNullOrWhiteSpace(backup.RangeStart);
        var hasRangeEnd = !string.IsNullOrWhiteSpace(backup.RangeEnd);
        if (hasRangeStart || hasRangeEnd)
        {
            if (!hasRangeStart || !hasRangeEnd ||
                !DateOnly.TryParseExact(backup.RangeStart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out rangeStart) ||
                !DateOnly.TryParseExact(backup.RangeEnd, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out rangeEnd))
            {
                return "备份文件的日期范围格式无效，应为完整的 yyyy-MM-dd。";
            }

            if (rangeEnd < rangeStart)
            {
                return "备份文件的日期范围无效：结束日期早于开始日期。";
            }

            if (rangeEnd.DayNumber - rangeStart.DayNumber + 1 > 62)
            {
                return "备份文件的日期范围过大（最多62天）。";
            }
        }
        else
        {
            rangeStart = ParseDate(backup.Month + "-01");
            rangeEnd = rangeStart.AddMonths(1).AddDays(-1);
        }

        var sourceDays = backup.Days ?? new Dictionary<string, DayPlan>();
        foreach (var pair in sourceDays)
        {
            if (!PlannerRules.TryParseDateKey(pair.Key, out var date) ||
                date < rangeStart || date > rangeEnd)
            {
                return $"备份中包含不在备份日期范围内的日期：{pair.Key}（范围 {DateKey(rangeStart)} 至 {DateKey(rangeEnd)}）";
            }

            if (pair.Value?.Items is null || pair.Value.Items.Count == 0)
            {
                continue;
            }

            var items = new List<PlanItem>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sourceItem in pair.Value.Items)
            {
                if (sourceItem is null)
                {
                    continue;
                }

                var fieldError = ValidateItemFields(
                    sourceItem.Title,
                    sourceItem.Start,
                    sourceItem.End,
                    sourceItem.Deadlines,
                    out var title,
                    out var deadlines);
                if (fieldError is not null)
                {
                    return $"备份中 {pair.Key} 的事项“{sourceItem.Title}”无效：{fieldError}";
                }

                var id = sourceItem.Id?.Trim();
                if (string.IsNullOrEmpty(id) || !seenIds.Add(id))
                {
                    do
                    {
                        id = PlannerRules.NewId();
                    }
                    while (!seenIds.Add(id));
                }

                items.Add(new PlanItem
                {
                    Id = id,
                    Title = title,
                    Start = sourceItem.Start,
                    End = sourceItem.End,
                    Deadlines = deadlines,
                    IsCompleted = sourceItem.IsCompleted,
                    CompletedAt = sourceItem.IsCompleted ? sourceItem.CompletedAt : null
                });
            }

            if (items.Count > 0)
            {
                normalizedDays[DateKey(date)] = new DayPlan { Items = items };
            }
        }

        return null;
    }
}
