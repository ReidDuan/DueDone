// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// Android 次日安排提醒与通知能力：建立高重要性通知渠道「日程与期限提醒」，安排/取消每日检查闹钟，
// 按本地设置判定明天是否未安排并发送通知，提供 POST_NOTIFICATIONS 权限查询/请求、测试通知、
// 应用内提醒同步 ApplyFromSettings；与 PlanAlertScheduler 的时间/结算提醒独立。
// 维护要点：本地时区/重启恢复/权限拒绝需保留降级；精确闹钟是用户可授予的特殊权限，
// 未授权时必须自动回退为非精确闹钟（不能因缺少权限导致提醒崩溃或完全消失）。
// ============================================================================
using System.Globalization;
using Android.App;
using Android.Content;
using Android.Media;
using Android.OS;
using Android.Util;
using AndroidX.Core.App;
using Microsoft.Maui.ApplicationModel;
using Rixu.Core;

namespace Rixu;

/// <summary>
/// 本地“次日安排”提醒的调度与通知。
/// 数据只从应用私有目录读取；次日检查使用不精确重复闹钟，事项/未来提醒由 PlanAlertScheduler 调度；
/// 精确闹钟仅在用户授予“闹钟和提醒”特殊权限后使用，未授权时回退为非精确；不进行任何网络访问。
/// </summary>
public static class ReminderScheduler
{
    internal const string LogTag = "Rixu.Reminders";

    /// <summary>每日提醒显式 Intent 的 action（调度端与接收端共用）。</summary>
    internal const string DailyReminderAction = "Rixu.action.DAILY_REMINDER";

    internal const string NotificationChannelId = "rixu_alerts_v2";
    internal const string NotificationChannelName = "日程与期限提醒";
    private const string NotificationChannelDescription = "完成期限、每日结算与次日安排提醒，带提示音。";

    /// <summary>每日提醒使用固定通知 ID，重复提醒会更新同一条通知而不是堆叠。</summary>
    internal const int ReminderNotificationId = 4101;

    /// <summary>测试通知使用独立但固定的通知 ID，不会覆盖真正的每日提醒。</summary>
    internal const int TestNotificationId = 4102;

    private const int AlarmRequestCode = 3101;
    private const int ContentIntentRequestCode = 3102;
    private const string DataFileName = "rixu-data.json";
    private static readonly TimeSpan DefaultReminderTimeOfDay = new(20, 0, 0);

    /// <summary>
    /// 根据本地存储的设置安排或取消每日提醒。
    /// 开启时用不精确的重复闹钟（RTC_WAKEUP，下一次本地提醒时刻，24 小时间隔）触发
    /// <see cref="DailyReminderReceiver"/>；关闭时取消同一个 PendingIntent。
    /// 重复调用是幂等且安全的：同一 PendingIntent 的旧闹钟会被替换；出现任何异常只记录日志。
    /// </summary>
    public static void ApplyFromSettings(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            var dataFilePath = GetDataFilePath(context);
            if (dataFilePath is null)
            {
                Log.Warn(LogTag, "应用私有数据目录不可用，跳过提醒调度。");
                return;
            }

            var repository = new PlanRepository(dataFilePath);
            repository.Load();

            var alarmManager = context.GetSystemService(Context.AlarmService) as AlarmManager;
            if (alarmManager is null)
            {
                Log.Warn(LogTag, "系统 AlarmManager 不可用，跳过提醒调度。");
                return;
            }

            var pendingIntent = CreateAlarmPendingIntent(context);
            if (pendingIntent is null)
            {
                Log.Warn(LogTag, "无法创建提醒 PendingIntent，跳过提醒调度。");
                return;
            }

            if (repository.Data.Settings.ReminderEnabled)
            {
                var nextTrigger = GetNextReminderTime(DateTime.Now, repository.Data.Settings.ReminderTime);
                alarmManager.SetInexactRepeating(
                    AlarmType.RtcWakeup,
                    nextTrigger.ToUnixTimeMilliseconds(),
                    AlarmManager.IntervalDay,
                    pendingIntent);
                Log.Info(
                    LogTag,
                    "已安排每日提醒，下一次本地触发时间："
                    + nextTrigger.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture));
            }
            else
            {
                alarmManager.Cancel(pendingIntent);
                pendingIntent.Cancel();
                Log.Info(LogTag, "提醒设置已关闭，已取消每日提醒。");
            }
        }
        catch (Exception ex)
        {
            // 这里可能在 Activity 启动或开机广播中执行，绝不能因为存储/系统服务异常而崩溃。
            Log.Error(LogTag, "安排或取消每日提醒失败：" + ex);
        }

        try
        {
            PlanAlertScheduler.ApplyFromSettings(context);
        }
        catch (Exception ex)
        {
            Log.Error(LogTag, "安排完成期限/每日结算提醒失败：" + ex);
        }
    }

    /// <summary>
    /// Android 13（API 33）以下没有运行时通知权限，直接返回 true；
    /// API 33 及以上检查 POST_NOTIFICATIONS 是否已授予。
    /// </summary>
    public static bool HasNotificationPermission(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (Build.VERSION.SdkInt < BuildVersionCodes.Tiramisu)
        {
            return true;
        }

        // 与上面的 Build.VERSION.SdkInt 判断等价；单独写出是为了让平台兼容性分析器（CA1416）
        // 能识别出后续的 POST_NOTIFICATIONS 检查只会在 API 33+ 执行。
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            return true;
        }

        try
        {
            var applicationContext = context.ApplicationContext ?? context;
            return applicationContext.CheckSelfPermission(Android.Manifest.Permission.PostNotifications)
                   == Android.Content.PM.Permission.Granted;
        }
        catch (Exception ex)
        {
            Log.Error(LogTag, "检查通知权限失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Android 12（API 31）及以上检查“闹钟和提醒”特殊权限；更低版本精确闹钟无需该特殊授权。
    /// 未授权时调用方必须回退为非精确闹钟，不能抛出 SecurityException。
    /// </summary>
    internal static bool CanScheduleExactAlarms(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                return true;
            }

            var alarmManager = context.GetSystemService(Context.AlarmService) as AlarmManager;
            return alarmManager?.CanScheduleExactAlarms() == true;
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, "检查精确闹钟权限失败，将使用非精确闹钟：" + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// 请求通知权限并返回最终的授予结果。
    /// API 33 以下无需请求，直接返回 true；API 33 及以上通过 MAUI 权限 API 在主线程发起
    /// POST_NOTIFICATIONS 请求。已授予、被拒绝或请求过程出错都会得到确定的 bool 结果。
    /// </summary>
    public static async Task<bool> RequestNotificationPermissionAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            return true;
        }

        try
        {
            if (HasNotificationPermission(Android.App.Application.Context))
            {
                return true;
            }

            // MAUI 的权限请求必须在主线程发起，并依赖清单里声明的 POST_NOTIFICATIONS。
            var status = await MainThread
                .InvokeOnMainThreadAsync(() => Permissions.RequestAsync<Permissions.PostNotifications>())
                .ConfigureAwait(false);
            return status == PermissionStatus.Granted;
        }
        catch (Exception ex)
        {
            Log.Error(LogTag, "请求通知权限失败：" + ex);
            // 请求过程抛异常时以系统当前的真实授权状态为准（例如异常发生在授权之后）。
            try
            {
                return HasNotificationPermission(Android.App.Application.Context);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 立即发送一条测试通知（使用与每日提醒相同的渠道，但使用独立且固定的通知 ID）。
    /// 没有通知权限时不发送也不抛出异常，只记录日志。
    /// </summary>
    public static void SendTestNotification(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            if (!HasNotificationPermission(context))
            {
                Log.Info(LogTag, "未获得通知权限，跳过测试通知。");
                return;
            }

            SendNotification(
                context,
                TestNotificationId,
                "DueDone · 测试提醒",
                "通知已开启并带提示音：完成期限、每日结算和次日提醒会在这里通知你。",
                "通知已开启并带提示音。到达完成期限、每日结算时间，或设定时间发现明天还没有安排时，DueDone会在通知栏提醒你。");
            Log.Info(LogTag, "已发送测试通知。");
        }
        catch (Exception ex)
        {
            Log.Error(LogTag, "发送测试通知失败：" + ex);
        }
    }

    /// <summary>
    /// 读取本地数据：仅当 ReminderEnabled 为 true 且“明天”（本地日期 + 1 天）没有任何事项时
    /// 才发送次日安排提醒。任何权限不足或系统异常都只记录日志，不向外抛出。
    /// </summary>
    public static void ShowTomorrowReminderIfNeeded(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            var dataFilePath = GetDataFilePath(context);
            if (dataFilePath is null)
            {
                Log.Warn(LogTag, "应用私有数据目录不可用，跳过提醒检查。");
                return;
            }

            var now = DateTime.Now;
            var today = DateOnly.FromDateTime(now);
            var tomorrow = today.AddDays(1);

            var repository = new PlanRepository(dataFilePath);
            repository.Load();
            var planner = new PlanService(repository, () => now);

            if (!planner.Data.Settings.ReminderEnabled)
            {
                Log.Info(LogTag, "提醒设置已关闭，不发送通知。");
                return;
            }

            if (planner.HasItems(tomorrow))
            {
                Log.Info(LogTag, "明天已有事项，不发送提醒。明天：" + PlanService.DateKey(tomorrow));
                return;
            }

            if (!HasNotificationPermission(context))
            {
                Log.Info(LogTag, "未获得通知权限，跳过本次次日安排提醒。");
                return;
            }

            var bigText = $"明天（{tomorrow.Month}月{tomorrow.Day}日）还没有任何安排。现在花一分钟，为明天定个小计划吧。";
            SendNotification(
                context,
                ReminderNotificationId,
                "明天还没有安排",
                "花一分钟，为明天定个小计划吧。",
                bigText);
            Log.Info(LogTag, "已发送次日安排提醒。明天：" + PlanService.DateKey(tomorrow));
        }
        catch (Exception ex)
        {
            Log.Error(LogTag, "检查或发送次日安排提醒失败：" + ex);
        }
    }

    /// <summary>
    /// 计算下一次提醒的本地时刻：取今天的“HH:mm”，若已过去（或正好等于现在）则顺延一天。
    /// 返回值带有真实的本地 UTC 偏移；夏令时跳过的钟面时间按标准偏移解释，不会抛异常。
    /// </summary>
    internal static DateTimeOffset GetNextReminderTime(DateTime now, string? reminderTime) =>
        GetNextReminderTime(now, reminderTime, TimeZoneInfo.Local);

    /// <summary>与上面相同，但使用指定的时区（便于按不同时区/夏令时规则验证）。</summary>
    internal static DateTimeOffset GetNextReminderTime(DateTime now, string? reminderTime, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);

        var timeOfDay = ParseReminderTimeOfDay(reminderTime);
        var candidate = DateTime.SpecifyKind(now.Date + timeOfDay, DateTimeKind.Unspecified);
        if (candidate <= now)
        {
            candidate = candidate.AddDays(1);
        }

        // 对“不存在的本地时间”（夏令时开始日）和“重复的本地时间”（夏令时结束日），
        // GetUtcOffset 都会给出一个确定的偏移而不抛异常，对不精确的每日提醒足够准确。
        return new DateTimeOffset(candidate, timeZone.GetUtcOffset(candidate));
    }

    private static TimeSpan ParseReminderTimeOfDay(string? reminderTime)
    {
        if (!string.IsNullOrWhiteSpace(reminderTime)
            && TimeOnly.TryParseExact(reminderTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return parsed.ToTimeSpan();
        }

        // 正常路径下 Core 已把非法值规范为默认的 20:00；这里再做一次防御。
        return DefaultReminderTimeOfDay;
    }

    private static string? GetDataFilePath(Context context)
    {
        var filesDirectory = context.FilesDir?.AbsolutePath;
        return string.IsNullOrEmpty(filesDirectory) ? null : Path.Combine(filesDirectory, DataFileName);
    }

    private static PendingIntent? CreateAlarmPendingIntent(Context context)
    {
        // 显式 Intent 指向本应用的接收器；action 与 requestCode 固定，便于幂等地替换/取消。
        var intent = new Intent(context, typeof(DailyReminderReceiver));
        intent.SetAction(DailyReminderAction);
        return PendingIntent.GetBroadcast(
            context,
            AlarmRequestCode,
            intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
    }

    private static PendingIntent? CreateContentPendingIntent(Context context)
    {
        var intent = new Intent(context, typeof(MainActivity));
        intent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(
            context,
            ContentIntentRequestCode,
            intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
    }

    internal static void SendNotification(
        Context context,
        int notificationId,
        string title,
        string text,
        string bigText,
        NotificationCompat.Action?[]? actions = null)
    {
        EnsureNotificationChannel(context);

        var contentIntent = CreateContentPendingIntent(context);
        if (contentIntent is null)
        {
            Log.Warn(LogTag, "无法创建通知点击 PendingIntent，跳过本次通知。");
            return;
        }

        var builder = new NotificationCompat.Builder(context, NotificationChannelId);
        builder.SetSmallIcon(Resource.Drawable.ic_notification);
        builder.SetContentTitle(title);
        builder.SetContentText(text);
        builder.SetContentIntent(contentIntent);
        builder.SetAutoCancel(true);
        builder.SetCategory(NotificationCompat.CategoryReminder);
        builder.SetVisibility(NotificationCompat.VisibilityPrivate);
        builder.SetPriority(NotificationCompat.PriorityHigh);
        builder.SetSound(RingtoneManager.GetDefaultUri(RingtoneType.Notification));
        builder.SetVibrate(new long[] { 0, 250, 150, 250 });

        var bigTextStyle = new NotificationCompat.BigTextStyle();
        bigTextStyle.BigText(bigText);
        builder.SetStyle(bigTextStyle);
        if (actions is not null)
        {
            foreach (var action in actions)
            {
                if (action is not null)
                {
                    builder.AddAction(action);
                }
            }
        }

        var notification = builder.Build();
        if (notification is null)
        {
            Log.Warn(LogTag, "通知构建失败，跳过本次通知。");
            return;
        }

        var notificationManager = NotificationManagerCompat.From(context);
        if (notificationManager is null)
        {
            Log.Warn(LogTag, "系统通知服务不可用，跳过本次通知。");
            return;
        }

        notificationManager.Notify(notificationId, notification);
    }

    internal static void EnsureNotificationChannel(Context context)
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O)
        {
            // Android 8.0 以下没有通知渠道，NotificationCompat.Builder 会使用通知优先级。
            return;
        }

        // 与上面的 Build.VERSION.SdkInt 判断等价；单独写出是为了让平台兼容性分析器（CA1416）
        // 能识别出后续通知渠道 API 只会在 API 26+ 执行。
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            return;
        }

        if (context.GetSystemService(Context.NotificationService) is not NotificationManager manager)
        {
            return;
        }

        // 渠道一旦创建，名称/重要性由用户掌管；已存在时绝不覆盖用户修改。
        if (manager.GetNotificationChannel(NotificationChannelId) is not null)
        {
            return;
        }

        var channel = new NotificationChannel(
            NotificationChannelId,
            NotificationChannelName,
            NotificationImportance.High)
        {
            Description = NotificationChannelDescription
        };
        var audioBuilder = new AudioAttributes.Builder();
        var withUsage = audioBuilder?.SetUsage(AudioUsageKind.Notification);
        var withContent = withUsage?.SetContentType(AudioContentType.Sonification);
        var audioAttributes = withContent?.Build();
        if (audioAttributes is not null)
        {
            channel.SetSound(RingtoneManager.GetDefaultUri(RingtoneType.Notification), audioAttributes);
        }
        channel.EnableVibration(true);
        channel.EnableLights(true);
        manager.CreateNotificationChannel(channel);
    }
}
