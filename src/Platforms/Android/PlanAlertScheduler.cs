// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// Android 后台计划调度核心：独立加载私有 rixu-data.json，按当前时间补处理结算/未来提醒/到期通知，
// 用 rixu-alert-state.json 去重，发出带「完成/未完成」动作的通知；FindNextAlert 选最近的开始/结束/未来提醒/结算事件
// （并包含 AutoBackupService 的下次自动备份时间），用单个 PendingIntent 调度：
// 用户允许“闹钟和提醒”时使用 SetExactAndAllowWhileIdle，否则回退为 SetAndAllowWhileIdle；
// 常驻期间也幂等调用。前台进程被杀不影响系统闹钟，但用户强行停止/部分厂商划掉任务会取消闹钟。
// 维护要点：与 AppServices.Planner 内存数据通过文件/重载协作；通知 action、去重状态、时间计算任何改动都要配回归测试。
// ============================================================================
using System.Globalization;
using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Util;
using AndroidX.Core.App;
using Rixu.Core;
using Rixu.Services;

namespace Rixu;

/// <summary>
/// Sends actionable sound notifications when a task's start time, end time, or completion
/// deadline arrives, and for daily settlement. Each task-time notification carries "完成" and
/// "未完成" action buttons. One wake-up alarm is scheduled for the next upcoming event.
/// </summary>
internal static class PlanAlertScheduler
{
    internal const string PlanAlertAction = "Rixu.action.PLAN_ALERT";
    internal const string ActionMarkComplete = "Rixu.action.MARK_COMPLETE";
    internal const string ActionMarkIncomplete = "Rixu.action.MARK_INCOMPLETE";
    internal const string ExtraDateKey = "rixu.alert.date";
    internal const string ExtraItemId = "rixu.alert.item_id";

    internal const int SettlementNotificationId = 4104;
    private const int LegacyDeadlineNotificationId = 4103;
    private const int ItemNotificationIdBase = 5100;
    private const int PlanAlarmRequestCode = 3201;
    private const string DataFileName = "rixu-data.json";
    private const string StateFileName = "rixu-alert-state.json";
    private const string LogTag = "Rixu.PlanAlerts";
    private static readonly object Gate = new();

    /// <summary>
    /// Processes any due alerts (also when the app is in the foreground), persists de-duplication
    /// state, and schedules or cancels the single next-event alarm.
    /// </summary>
    public static void ApplyFromSettings(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);

        lock (Gate)
        {
            try
            {
                var dataPath = GetDataFilePath(context);
                if (dataPath is null)
                {
                    Log.Warn(LogTag, "应用私有数据目录不可用，跳过提醒处理与调度。");
                    return;
                }

                var repository = new PlanRepository(dataPath);
                repository.Load();
                var now = DateTime.Now;
                var planner = new PlanService(repository, () => now);
                var todayKey = PlanService.DateKey(planner.Today);
                var statePath = Path.Combine(Path.GetDirectoryName(dataPath)!, StateFileName);
                var state = LoadState(statePath);
                PruneState(state, planner.Today);

                // Catch up settlement and send alerts for due start/end-time/future events even if
                // the in-app timer or a manual action ran before the background alarm.
                planner.ProcessDueReviews();
                CancelObsoleteItemNotifications(context, planner);
                ProcessDueAlerts(context, planner, state, now, planner.Today);
                SaveState(statePath, state);
                AutoBackupService.TryRunIfDue(planner, now, context);

                var next = FindNextAlert(planner, now);
                var alarmManager = context.GetSystemService(Context.AlarmService) as AlarmManager;
                if (alarmManager is null)
                {
                    Log.Warn(LogTag, "系统 AlarmManager 不可用，跳过完成期限/结算提醒调度。");
                    return;
                }

                var pendingIntent = CreatePlanAlertPendingIntent(context);
                if (pendingIntent is null)
                {
                    Log.Warn(LogTag, "无法创建提醒 PendingIntent。");
                    return;
                }

                if (next is null)
                {
                    alarmManager.Cancel(pendingIntent);
                    pendingIntent.Cancel();
                    Log.Info(LogTag, "当前没有待触发的时间提醒或每日结算提醒。");
                    return;
                }

                var triggerAtMillis = new DateTimeOffset(next.Value).ToUnixTimeMilliseconds();
                var exactAllowed = ReminderScheduler.CanScheduleExactAlarms(context);
                if (exactAllowed)
                {
                    alarmManager.SetExactAndAllowWhileIdle(AlarmType.RtcWakeup, triggerAtMillis, pendingIntent);
                }
                else
                {
                    // Android 12+ 未授予“闹钟和提醒”时只能使用非精确闹钟；系统可能在窗口内延迟
                    // 唤醒，但闹钟仍会触发，不能在缺少特殊权限时直接抛异常导致提醒丢失。
                    alarmManager.SetAndAllowWhileIdle(AlarmType.RtcWakeup, triggerAtMillis, pendingIntent);
                }

                Log.Info(LogTag, (exactAllowed ? "已安排下一次精确时间/每日结算提醒：" : "精确提醒未允许，已安排下一次非精确时间/每日结算提醒：")
                                 + next.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                Log.Error(LogTag, "处理或安排时间/每日结算提醒失败：" + ex);
            }
            finally
            {
                // Keep any placed home-screen "today" widgets in sync after settlement,
                // alarm passes, notification completion actions and app writes (all callers).
                TodayTaskWidget.RefreshAll(context);
            }
        }
    }

    internal static void HandleAlarm(Context context)
    {
        ApplyFromSettings(context);
    }

    /// <summary>Handles the notification's "完成" or "未完成" action button.</summary>
    internal static void HandleCompletionAction(Context context, string? dateKey, string? itemId, bool completed)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(dateKey) || string.IsNullOrWhiteSpace(itemId))
        {
            return;
        }

        lock (Gate)
        {
            try
            {
                if (!DateOnly.TryParseExact(dateKey, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    return;
                }

                var dataPath = GetDataFilePath(context);
                if (dataPath is null)
                {
                    return;
                }

                var repository = new PlanRepository(dataPath);
                repository.Load();
                var now = DateTime.Now;
                var planner = new PlanService(repository, () => now);
                var notificationId = GetNotificationId(date, itemId);
                NotificationManagerCompat.From(context)?.Cancel(notificationId);

                var item = planner.GetItemsForDisplay(date).FirstOrDefault(candidate => candidate.Id == itemId);
                if (item is null)
                {
                    return;
                }

                if (!planner.CanEdit(date))
                {
                    ReminderScheduler.SendNotification(
                        context,
                        notificationId,
                        "无法修改",
                        $"“{item.Title}”所在日期已经结算或不可再修改。",
                        "这一天已经结算，未完成事项已写入记录，不能再修改。");
                    return;
                }

                if (item.IsCompleted != completed)
                {
                    var result = planner.ToggleItem(date, itemId);
                    if (!result.Success)
                    {
                        ReminderScheduler.SendNotification(
                            context,
                            notificationId,
                            "标记失败",
                            result.Error ?? "未能修改完成状态。",
                            result.Error ?? "请打开DueDone后重试。");
                        return;
                    }
                }

                // Rebuild the schedule for the new completion state before posting the confirmation.
                ApplyFromSettings(context);
                AppServices.ReloadFromStorage();
                AppServices.NotifyExternalDataChanged();

                var title = completed ? "已标记完成" : "已标记未完成";
                var text = completed
                    ? $"“{item.Title}”已完成。"
                    : $"“{item.Title}”仍是未完成。";
                var bigText = completed
                    ? "已记录为完成；到每日结算时间时不会计入未完成事项。"
                    : "已记录为未完成；在每日结算时间之前仍可打开DueDone完成它。";
                ReminderScheduler.SendNotification(context, notificationId, title, text, bigText);
                Log.Info(LogTag, $"通知栏操作：{item.Title} -> {(completed ? "已完成" : "未完成")}，日期 {dateKey}");
            }
            catch (Exception ex)
            {
                Log.Error(LogTag, "处理通知栏完成/未完成操作失败：" + ex);
            }
        }
    }

    internal static void CancelItemNotification(Context context, DateOnly date, string itemId)
    {
        try
        {
            NotificationManagerCompat.From(context)?.Cancel(GetNotificationId(date, itemId));
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, "取消事项通知失败：" + ex.Message);
        }
    }

    private static void CancelObsoleteItemNotifications(Context context, PlanService planner)
    {
        try
        {
            var manager = NotificationManagerCompat.From(context);
            if (manager is null)
            {
                return;
            }

            // Remove the old single summary deadline notification used before v1.3.
            manager.Cancel(LegacyDeadlineNotificationId);
            var today = planner.Today;
            if (planner.IsFinalized(today))
            {
                foreach (var item in planner.GetItemsForDisplay(today))
                {
                    manager.Cancel(GetNotificationId(today, item.Id));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, "清理过期事项通知失败：" + ex.Message);
        }
    }

    private static void ProcessDueAlerts(
        Context context,
        PlanService planner,
        HashSet<string> state,
        DateTime now,
        DateOnly today)
    {
        var pendingReviews = new List<DayReview>();
        var pendingReviewKeys = new List<string>();
        var silentReviewKeys = new List<string>();

        // Scan reviews rather than only newly created ones: the foreground timer may have
        // settled a day a moment before this method runs.
        foreach (var review in planner.GetRecentReviews())
        {
            var date = PlanService.ParseDate(review.Date);
            var dueAt = planner.GetSettlementTime(date);
            if (dueAt > now)
            {
                continue;
            }

            var key = $"s|{review.Date}";
            if (state.Contains(key))
            {
                continue;
            }

            // Avoid a historical notification flood after an upgrade, while keeping a short
            // window across midnight for alarms delayed by Doze.
            if (date == today || now - dueAt <= TimeSpan.FromHours(6))
            {
                pendingReviews.Add(review);
                pendingReviewKeys.Add(key);
            }
            else
            {
                silentReviewKeys.Add(key);
            }
        }

        var pendingItems = new List<PendingItemAlert>();
        var pendingEventKeys = new List<string>();
        if (!planner.IsFinalized(today))
        {
            var todayKey = PlanService.DateKey(today);
            var nowTime = TimeOnly.FromDateTime(now);
            foreach (var item in planner.GetItemsForDisplay(today))
            {
                if (item.IsCompleted)
                {
                    continue;
                }

                var events = new List<PendingTimeEvent>();
                if (item.Start is TimeOnly start && start <= nowTime)
                {
                    var key = $"start|{todayKey}|{item.Id}|{start:HH:mm}";
                    if (!state.Contains(key))
                    {
                        events.Add(new PendingTimeEvent(TimeEventKind.Start, start));
                        pendingEventKeys.Add(key);
                    }
                }

                foreach (var endTime in item.Deadlines)
                {
                    if (endTime > nowTime)
                    {
                        continue;
                    }

                    var key = $"end|{todayKey}|{item.Id}|{endTime:HH:mm}";
                    if (!state.Contains(key))
                    {
                        events.Add(new PendingTimeEvent(TimeEventKind.EndTime, endTime));
                        pendingEventKeys.Add(key);
                    }
                }

                if (events.Count > 0)
                {
                    pendingItems.Add(new PendingItemAlert(item.Id, item.Title, events));
                }
            }
        }

        var pendingFuture = new List<PendingFutureAlert>();
        var pendingFutureKeys = new List<string>();
        var silentFutureKeys = new List<string>();
        foreach (var reminder in planner.Data.FutureReminders)
        {
            if (reminder is null)
            {
                continue;
            }

            for (var index = 0; index < reminder.RepeatCount; index++)
            {
                var occurrence = reminder.RemindAt.AddMinutes((long)reminder.IntervalMinutes * index);
                if (occurrence > now)
                {
                    break;
                }

                var occurrenceDate = DateOnly.FromDateTime(occurrence);
                var key = $"f|{PlanService.DateKey(occurrenceDate)}|{reminder.Id}|{index}|{occurrence:HH:mm}";
                if (state.Contains(key))
                {
                    continue;
                }

                // Catch up occurrences missed in the last day; silently mark older history.
                if (now - occurrence <= TimeSpan.FromHours(24))
                {
                    pendingFuture.Add(new PendingFutureAlert(reminder, index, occurrence));
                    pendingFutureKeys.Add(key);
                }
                else
                {
                    silentFutureKeys.Add(key);
                }
            }
        }

        var hasPermission = ReminderScheduler.HasNotificationPermission(context);
        if (hasPermission)
        {
            // Future events take priority when their reminder time overlaps a regular task:
            // post their notification first, then task-time alerts and settlement notices.
            foreach (var pending in pendingFuture)
            {
                SendFutureReminderNotification(context, pending);
            }
            foreach (var pending in pendingItems)
            {
                SendItemAlertNotification(context, today, pending);
            }

            SendSettlementNotifications(context, pendingReviews, today);
            foreach (var key in pendingReviewKeys.Concat(pendingEventKeys).Concat(pendingFutureKeys))
            {
                state.Add(key);
            }
        }
        else
        {
            // Keep due alerts pending until permission is granted; they are picked up on the
            // next application resume or settings change. Only history suppressions are saved.
            Log.Info(LogTag, "未获得通知权限，待权限开启后再发送已到期的通知。");
        }

        foreach (var key in silentReviewKeys)
        {
            state.Add(key);
        }
        foreach (var key in silentFutureKeys)
        {
            state.Add(key);
        }
    }

    internal static DateTime? FindNextAlert(PlanService planner, DateTime now)
    {
        DateTime? next = null;
        for (var date = planner.Today; date <= planner.HorizonEnd; date = date.AddDays(1))
        {
            var items = planner.GetItemsForDisplay(date);
            if (items.Count == 0 || planner.IsFinalized(date))
            {
                continue;
            }

            var settlement = planner.GetSettlementTime(date);
            if (settlement > now)
            {
                next = Earlier(next, settlement);
            }

            foreach (var item in items)
            {
                if (item.IsCompleted)
                {
                    continue;
                }

                if (item.Start is TimeOnly start)
                {
                    var at = date.ToDateTime(start);
                    if (at > now)
                    {
                        next = Earlier(next, at);
                    }
                }

                foreach (var endTime in item.Deadlines)
                {
                    var at = date.ToDateTime(endTime);
                    if (at > now)
                    {
                        next = Earlier(next, at);
                    }
                }
            }
        }

        foreach (var reminder in planner.Data.FutureReminders)
        {
            if (reminder is null)
            {
                continue;
            }

            for (var index = 0; index < reminder.RepeatCount; index++)
            {
                var at = reminder.RemindAt.AddMinutes((long)reminder.IntervalMinutes * index);
                if (at > now)
                {
                    next = Earlier(next, at);
                    break;
                }
            }
        }

        var autoBackupAt = AutoBackupService.GetNextAutoBackupAt(now);
        if (autoBackupAt.HasValue)
        {
            next = Earlier(next, autoBackupAt.Value);
        }

        return next;
    }

    private static DateTime Earlier(DateTime? current, DateTime candidate)
    {
        return current is null || candidate < current.Value ? candidate : current.Value;
    }

    private static void SendItemAlertNotification(Context context, DateOnly date, PendingItemAlert pending)
    {
        var notificationId = GetNotificationId(date, pending.ItemId);
        var hasEndTime = pending.Events.Any(item => item.Kind == TimeEventKind.EndTime);
        var title = hasEndTime ? "结束时间到了" : "开始时间到了";

        string text;
        if (pending.Events.Count == 1)
        {
            var only = pending.Events[0];
            text = only.Kind switch
            {
                TimeEventKind.Start => $"“{pending.Title}”的开始时间到了，现在开始了吗？",
                _ => $"“{pending.Title}”的结束时间到了，现在完成了吗？"
            };
        }
        else
        {
            var times = string.Join("、", pending.Events.Select(item => $"{item.At:HH:mm}"));
            text = $"“{pending.Title}”的 {times} 时间已到，现在完成了吗？";
        }

        var lines = pending.Events.Select(item => "• " + item.Kind switch
        {
            TimeEventKind.Start => $"开始时间到了：{item.At:HH:mm}",
            _ => $"结束时间到了：{item.At:HH:mm}"
        });
        var bigText = $"“{pending.Title}”\n{string.Join("\n", lines)}"
                      + "\n请选择“完成”或“未完成”。到每日结算时间后，未完成事项会写入记录。";

        var dateKey = PlanService.DateKey(date);
        var completeAction = new NotificationCompat.Action.Builder(
                Resource.Drawable.ic_notification,
                "完成",
                CreateActionPendingIntent(context, notificationId, dateKey, pending.ItemId, completed: true))
            .Build();
        var incompleteAction = new NotificationCompat.Action.Builder(
                Resource.Drawable.ic_notification,
                "未完成",
                CreateActionPendingIntent(context, notificationId, dateKey, pending.ItemId, completed: false))
            .Build();

        ReminderScheduler.SendNotification(
            context,
            notificationId,
            title,
            text,
            bigText,
            new[] { completeAction, incompleteAction });
        Log.Info(LogTag, $"发送事项时间通知：{pending.Title}，日期 {dateKey}，事件 {string.Join(",", pending.Events.Select(item => item.Kind + "@" + item.At.ToString("HH:mm")))}");
    }

    private static PendingIntent CreateActionPendingIntent(
        Context context,
        int notificationId,
        string dateKey,
        string itemId,
        bool completed)
    {
        var intent = new Intent(context, typeof(PlanActionReceiver));
        intent.SetAction(completed ? ActionMarkComplete : ActionMarkIncomplete);
        intent.PutExtra(ExtraDateKey, dateKey);
        intent.PutExtra(ExtraItemId, itemId);
        var requestCode = (notificationId * 2) + (completed ? 0 : 1);
        return PendingIntent.GetBroadcast(
            context,
            requestCode,
            intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
    }

    private static void SendSettlementNotifications(Context context, List<DayReview> reviews, DateOnly today)
    {
        if (reviews.Count == 0)
        {
            return;
        }

        var lines = new List<string>();
        foreach (var review in reviews)
        {
            var date = PlanService.ParseDate(review.Date);
            var dayLabel = date == today ? "今天" : $"{date.Month}月{date.Day}日";
            lines.Add(review.UnfinishedCount == 0
                ? $"{dayLabel}：已完成 {review.CompletedCount} / {review.TotalCount} 项，全部完成。"
                : $"{dayLabel}：已完成 {review.CompletedCount} / {review.TotalCount} 项，还有 {review.UnfinishedCount} 项未完成，已写入记录。");
        }

        var title = reviews.Count == 1 && reviews[0].Date == PlanService.DateKey(today)
            ? "今日安排已结算"
            : "每日结算提醒";
        var text = reviews.Count == 1
            ? lines[0]
            : $"{reviews.Count} 天的安排已结算，点击查看记录。";
        var bigText = string.Join("\n", lines)
                      + "\n到每日结算时间后当天安排会锁定，未完成事项保留在“记录”中 30 天。";
        ReminderScheduler.SendNotification(context, SettlementNotificationId, title, text, bigText);
        Log.Info(LogTag, "发送每日结算通知：" + string.Join("；", lines));
    }

    private static void SendFutureReminderNotification(Context context, PendingFutureAlert pending)
    {
        var reminder = pending.Reminder;
        var notificationId = GetFutureReminderNotificationId(reminder.Id);
        var sequence = reminder.RepeatCount > 1 ? $"（第 {pending.Index + 1} / {reminder.RepeatCount} 次）" : string.Empty;
        var title = "未来事件提醒";
        var text = $"“{reminder.Title}”到时间了{sequence}";
        var repeat = reminder.RepeatCount > 1
            ? $"每隔 {reminder.IntervalMinutes} 分钟提醒一次，共 {reminder.RepeatCount} 次。"
            : "只提醒这一次。";
        var bigText = $"“{reminder.Title}”的提醒时间到了。\n本次：{pending.Occurrence:yyyy-MM-dd HH:mm}{sequence}\n{repeat}\n可以在DueDone的“未来事件提醒”里修改或删除它。";
        ReminderScheduler.SendNotification(context, notificationId, title, text, bigText);
        Log.Info(LogTag, $"发送未来事件提醒：{reminder.Title}，第 {pending.Index + 1}/{reminder.RepeatCount} 次，{pending.Occurrence:yyyy-MM-dd HH:mm}");
    }

    internal static int GetNotificationId(DateOnly date, string itemId)
    {
        // Stable FNV-1a hash so the same item maps to the same notification across processes.
        var input = PlanService.DateKey(date) + "|" + itemId;
        uint hash = 2166136261;
        foreach (var ch in input)
        {
            hash ^= ch;
            hash *= 16777619;
        }

        return ItemNotificationIdBase + (int)(hash % 900000);
    }

    private static int GetFutureReminderNotificationId(string reminderId)
    {
        uint hash = 2166136261;
        foreach (var ch in "future|" + reminderId)
        {
            hash ^= ch;
            hash *= 16777619;
        }

        return 1_000_000 + (int)(hash % 100_000_000);
    }

    private static void PruneState(HashSet<string> state, DateOnly today)
    {
        var todayKey = PlanService.DateKey(today);
        var yesterday = today.AddDays(-1);
        state.RemoveWhere(key =>
        {
            if (!key.StartsWith("f|", StringComparison.Ordinal))
            {
                return !BelongsToDate(key, todayKey);
            }

            var parts = key.Split('|');
            return parts.Length < 2
                   || !DateOnly.TryParseExact(parts[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                   || date < yesterday;
        });
    }

    private static bool BelongsToDate(string key, string dateKey)
    {
        var parts = key.Split('|');
        return parts.Length >= 2 && string.Equals(parts[1], dateKey, StringComparison.Ordinal);
    }

    private static HashSet<string> LoadState(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new HashSet<string>(StringComparer.Ordinal);
            }

            var items = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path));
            return items is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(items, StringComparer.Ordinal);
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, "读取提醒去重状态失败，将按空状态继续：" + ex.Message);
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    private static void SaveState(string path, HashSet<string> state)
    {
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(state.ToList()));
            File.Move(tempPath, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, "保存提醒去重状态失败：" + ex.Message);
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore cleanup failures.
            }
        }
    }

    private static PendingIntent? CreatePlanAlertPendingIntent(Context context)
    {
        var intent = new Intent(context, typeof(PlanAlertReceiver));
        intent.SetAction(PlanAlertAction);
        return PendingIntent.GetBroadcast(
            context,
            PlanAlarmRequestCode,
            intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
    }

    private static string? GetDataFilePath(Context context)
    {
        var filesDirectory = context.FilesDir?.AbsolutePath;
        return string.IsNullOrEmpty(filesDirectory) ? null : Path.Combine(filesDirectory, DataFileName);
    }

    private enum TimeEventKind
    {
        Start,
        EndTime
    }

    private sealed record PendingTimeEvent(TimeEventKind Kind, TimeOnly At);

    private sealed record PendingItemAlert(string ItemId, string Title, List<PendingTimeEvent> Events);

    private sealed record PendingFutureAlert(FutureReminder Reminder, int Index, DateTime Occurrence);
}
